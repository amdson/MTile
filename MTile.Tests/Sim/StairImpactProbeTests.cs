using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Diagnostic probe suite: sweep hard impacts on stair-like surfaces across sub-tile
// offsets, approach angles, speeds, and materials to surface odd/inconsistent physics.
public class StairImpactProbeTests
{
    private readonly ITestOutputHelper _out;
    public StairImpactProbeTests(ITestOutputHelper o) => _out = o;

    private const float Dt = Simulation.FixedDt; // 1/60
    private static readonly Vector2 Gravity = new(0f, 600f);

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            if (File.Exists(Path.Combine(d.FullName, "MTile.Core.csproj"))) return d.FullName;
            d = d.Parent;
        }
        return null;
    }

    private static ImpactDamage ShippedPlayerImpact()
    {
        var root = RepoRoot();
        using var stream = File.OpenRead(Path.Combine(root, "configs", "impact_profiles.json"));
        var raw = JsonSerializer.Deserialize<Dictionary<string, ImpactProfile>>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        return raw[ImpactProfiles.Player].ToImpactDamage();
    }

    // Build an ascending staircase (going up-right: column x has solid for y >= baseRow - step(x))
    // stepW = tread width in tiles, stepH = riser height in tiles.
    private static ChunkMap BuildStairs(TileType type, int stepW = 1, int stepH = 1, bool descendingRight = false)
    {
        const int W = 50, H = 50;
        var rows = new char[H][];
        for (int y = 0; y < H; y++)
        {
            rows[y] = new char[W];
            for (int x = 0; x < W; x++)
            {
                int stepIdx = descendingRight ? (x - 10) / stepW : (40 - x) / stepW;
                int surfaceRow = descendingRight
                    ? 15 + Math.Clamp(stepIdx, 0, 25) * stepH
                    : 15 + Math.Clamp(stepIdx, 0, 25) * stepH;
                rows[y][x] = (y >= surfaceRow) ? 'X' : '.';
            }
        }
        var ascii = string.Join("\n", rows.Select(r => new string(r)));
        var chunks = SimTerrain.FromAscii(ascii, 0, 0);
        foreach (var chunk in chunks)
            for (int x = 0; x < Chunk.Size; x++)
                for (int y = 0; y < Chunk.Size; y++)
                    if (chunk.Tiles[x, y].IsSolid) chunk.Tiles[x, y].Type = type;
        return chunks;
    }

    private static int CountSolid(ChunkMap chunks)
    {
        int n = 0;
        foreach (var chunk in chunks)
            for (int x = 0; x < Chunk.Size; x++)
                for (int y = 0; y < Chunk.Size; y++)
                    if (chunk.Tiles[x, y].IsSolid) n++;
        return n;
    }

    private static string FormatEvents(List<ContactEvent> evs)
    {
        if (evs.Count == 0) return "-";
        return string.Join(" | ", evs.Select(e =>
            $"{e.Outcome}(n=({e.Normal.X:F2},{e.Normal.Y:F2}) vn={e.VnBefore:F0})"));
    }

    [Fact]
    public void Probe1_VerticalDropOnto1x1Stairs_SubTileSweep()
    {
        var poly = PlayerCharacter.CreateBodyPolygon();
        float T = Chunk.TileSize; // 11
        var sb = new StringBuilder();

        foreach (var (mat, speed) in new[] {
            (TileType.Hardened, 400f),
            (TileType.Hardened, 600f),
            (TileType.Dirt,     600f),
            (TileType.Dirt,    1000f),
            (TileType.Stone,    800f),
        })
        {
            sb.AppendLine($"\n=== VERTICAL DROP onto 1x1 ascending stairs | {mat} | vy={speed:F0} ===");
            sb.AppendLine("dx  | hitF | postVel (vx, vy)     | angDeg | crush | broken | events(hitF) || events(hitF+1)");
            for (int dx = 0; dx < (int)T; dx++)
            {
                var chunks = BuildStairs(mat, stepW: 1, stepH: 1, descendingRight: false);
                int solid0 = CountSolid(chunks);
                // Column 25 has surfaceRow = 15 + (40-25) = 30. Start well above it.
                float startX = 25 * T + dx;
                float startY = 26 * T;
                var body = new PhysicsBody(poly, new Vector2(startX, startY))
                {
                    Impact = ShippedPlayerImpact(),
                    Velocity = new Vector2(0f, speed),
                };
                var bodies = new List<PhysicsBody> { body };
                int hitF = -1;
                string ev0 = "", ev1 = "";
                float crush = 0f;
                Vector2 postV = Vector2.Zero;
                for (int f = 0; f < 15; f++)
                {
                    PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                    if (hitF < 0 && body.ContactEvents.Count > 0)
                    {
                        hitF = f;
                        ev0 = FormatEvents(body.ContactEvents);
                        crush = body.LastCrushImpulse;
                        postV = body.Velocity;
                    }
                    else if (hitF >= 0 && f == hitF + 1)
                    {
                        ev1 = FormatEvents(body.ContactEvents);
                        postV = body.Velocity;
                        crush = MathF.Max(crush, body.LastCrushImpulse);
                        break;
                    }
                }
                int broken = solid0 - CountSolid(chunks);
                float ang = MathF.Atan2(postV.Y, postV.X) * 180f / MathF.PI;
                sb.AppendLine($"{dx,2}  | {hitF,4} | ({postV.X,7:F1}, {postV.Y,7:F1}) | {ang,6:F1} | {crush,5:F0} | {broken,6} | {ev0} || {ev1}");
            }
        }
        _out.WriteLine(sb.ToString());
    }

    [Fact]
    public void Probe2_Perpendicular45DegImpactOnto1x1Stairs_SubTileSweep()
    {
        var poly = PlayerCharacter.CreateBodyPolygon();
        float T = Chunk.TileSize;
        var sb = new StringBuilder();

        // Ascending-right stairs have average slope -45° (normal points (-0.707, -0.707)).
        // So velocity (+s, +s) hits the staircase dead-on perpendicular to its macro slope!
        foreach (var (mat, totalSpeed) in new[] {
            (TileType.Hardened, 380f), // just above BounceImpulseThreshold=300!
            (TileType.Hardened, 500f),
            (TileType.Hardened, 800f),
            (TileType.Dirt,     600f),
            (TileType.Dirt,    1000f),
            (TileType.Stone,   1000f),
        })
        {
            float comp = totalSpeed / MathF.Sqrt(2f);
            sb.AppendLine($"\n=== 45-DEG HEAD-ON into 1x1 ascending stairs | {mat} | speed={totalSpeed:F0} (vx={comp:F0}, vy={comp:F0}) ===");
            sb.AppendLine("off | hitF | vAfter1 (vx, vy)     | vAfter2 (vx, vy)     | crush1/2  | brk | events(hitF) || events(hitF+1)");
            for (int off = 0; off < (int)T; off++)
            {
                var chunks = BuildStairs(mat, stepW: 1, stepH: 1, descendingRight: false);
                int solid0 = CountSolid(chunks);
                // Shift along the stair direction (+1, -1) by off/11 of a step to sample every sub-tile phase.
                float startX = 22 * T + off;
                float startY = 26 * T;
                var body = new PhysicsBody(poly, new Vector2(startX, startY))
                {
                    Impact = ShippedPlayerImpact(),
                    Velocity = new Vector2(comp, comp),
                };
                var bodies = new List<PhysicsBody> { body };
                int hitF = -1;
                string ev0 = "", ev1 = "";
                float crush1 = 0f, crush2 = 0f;
                Vector2 v1 = Vector2.Zero, v2 = Vector2.Zero;
                for (int f = 0; f < 20; f++)
                {
                    PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                    if (hitF < 0 && body.ContactEvents.Count > 0)
                    {
                        hitF = f;
                        ev0 = FormatEvents(body.ContactEvents);
                        crush1 = body.LastCrushImpulse;
                        v1 = body.Velocity;
                    }
                    else if (hitF >= 0 && f == hitF + 1)
                    {
                        ev1 = FormatEvents(body.ContactEvents);
                        crush2 = body.LastCrushImpulse;
                        v2 = body.Velocity;
                        break;
                    }
                }
                int broken = solid0 - CountSolid(chunks);
                sb.AppendLine($"{off,2}  | {hitF,4} | ({v1.X,7:F1}, {v1.Y,7:F1}) | ({v2.X,7:F1}, {v2.Y,7:F1}) | {crush1,4:F0}/{crush2,4:F0} | {broken,3} | {ev0} || {ev1}");
            }
        }
        _out.WriteLine(sb.ToString());
    }

    [Fact]
    public void Probe3_HorizontalSlamInto1x1Stairs_SubTileSweep()
    {
        var poly = PlayerCharacter.CreateBodyPolygon();
        float T = Chunk.TileSize;
        var sb = new StringBuilder();

        foreach (var (mat, speed) in new[] {
            (TileType.Hardened, 450f),
            (TileType.Hardened, 800f),
            (TileType.Dirt,     800f),
            (TileType.Stone,   1000f),
        })
        {
            sb.AppendLine($"\n=== HORIZONTAL SLAM (+vx) into 1x1 ascending stairs | {mat} | vx={speed:F0} ===");
            sb.AppendLine("dy  | hitF | vAfter1 (vx, vy)     | vAfter2 (vx, vy)     | crush1/2  | brk | events(hitF) || events(hitF+1)");
            for (int dy = 0; dy < (int)T; dy++)
            {
                var chunks = BuildStairs(mat, stepW: 1, stepH: 1, descendingRight: false);
                int solid0 = CountSolid(chunks);
                // Column 25 has surfaceRow = 30. Place left of column 25 at row 29 + dy.
                float startX = 22 * T;
                float startY = 29 * T + dy;
                var body = new PhysicsBody(poly, new Vector2(startX, startY))
                {
                    Impact = ShippedPlayerImpact(),
                    Velocity = new Vector2(speed, 0f),
                };
                var bodies = new List<PhysicsBody> { body };
                int hitF = -1;
                string ev0 = "", ev1 = "";
                float crush1 = 0f, crush2 = 0f;
                Vector2 v1 = Vector2.Zero, v2 = Vector2.Zero;
                for (int f = 0; f < 20; f++)
                {
                    PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                    if (hitF < 0 && body.ContactEvents.Count > 0)
                    {
                        hitF = f;
                        ev0 = FormatEvents(body.ContactEvents);
                        crush1 = body.LastCrushImpulse;
                        v1 = body.Velocity;
                    }
                    else if (hitF >= 0 && f == hitF + 1)
                    {
                        ev1 = FormatEvents(body.ContactEvents);
                        crush2 = body.LastCrushImpulse;
                        v2 = body.Velocity;
                        break;
                    }
                }
                int broken = solid0 - CountSolid(chunks);
                sb.AppendLine($"{dy,2}  | {hitF,4} | ({v1.X,7:F1}, {v1.Y,7:F1}) | ({v2.X,7:F1}, {v2.Y,7:F1}) | {crush1,4:F0}/{crush2,4:F0} | {broken,3} | {ev0} || {ev1}");
            }
        }
        _out.WriteLine(sb.ToString());
    }

    [Fact]
    public void Probe4_FullPlayerLaunchedOntoStairs_WithGravityAndFSM()
    {
        float T = Chunk.TileSize;
        var sb = new StringBuilder();

        foreach (var (mat, vx, vy) in new[] {
            (TileType.Hardened, 350f, 350f),
            (TileType.Hardened,   0f, 550f),
            (TileType.Dirt,     450f, 450f),
            (TileType.Hardened, 500f,  50f),
        })
        {
            sb.AppendLine($"\n=== FULL PLAYER (Launch+Tumble+Gravity) onto 1x1 stairs | {mat} | v=({vx:F0},{vy:F0}) ===");
            sb.AppendLine("off | maxCrush | dmgTaken | brk | posAfter15f        | velAfter3f         | stateSeq(first 6 post-hit)");
            for (int off = 0; off < (int)T; off += 2)
            {
                var chunks = BuildStairs(mat, stepW: 1, stepH: 1, descendingRight: false);
                int solid0 = CountSolid(chunks);
                var player = new PlayerCharacter(new Vector2(22 * T + off, 25 * T));
                player.Body.Impact = ShippedPlayerImpact();
                var launchVel = new Vector2(vx, vy);
                LaunchSystem.Hit(player.Body, ref player.Body.Velocity, launchVel, decay: 120f, impactMass: 1.5f, bounce: 0.6f);
                // Put player in stun/tumble like a real heavy hit
                player.Combat.OnHitRegistered(0, 400f, Dt);
                var bodies = new List<PhysicsBody> { player.Body };
                var ctrl = new Controller();

                float hp0 = player.Health;
                float maxCrush = 0f;
                int hitF = -1;
                Vector2 v3 = Vector2.Zero;
                var states = new List<string>();
                for (int f = 0; f < 25; f++)
                {
                    ctrl.InjectInput(new PlayerInput());
                    chunks.TickSprouts(Dt);
                    player.Update(ctrl, chunks, new HitboxWorld(), new HurtboxWorld(), Dt);
                    LaunchSystem.StepSwept(bodies, chunks, Dt, Gravity);

                    if (player.Body.LastCrushImpulse > maxCrush) maxCrush = player.Body.LastCrushImpulse;
                    if (hitF < 0 && player.Body.ContactEvents.Count > 0) hitF = f;
                    if (hitF >= 0 && f - hitF < 6) states.Add(player.CurrentStateName);
                    if (hitF >= 0 && f == hitF + 3) v3 = player.Body.Velocity;
                }
                int broken = solid0 - CountSolid(chunks);
                float dmg = hp0 - player.Health;
                sb.AppendLine($"{off,2}  | {maxCrush,8:F1} | {dmg,8:F2} | {broken,3} | ({player.Body.Position.X,6:F1},{player.Body.Position.Y,6:F1}) | ({v3.X,6:F1},{v3.Y,6:F1}) | {string.Join("->", states)}");
            }
        }
        _out.WriteLine(sb.ToString());
    }

    [Fact]
    public void Probe5_NormalFallOntoStairs_NoLaunch_And_Symmetry()
    {
        float T = Chunk.TileSize;
        var sb = new StringBuilder();

        // Normal fall (e.g. from double jump or tall drop) onto 1x1 stairs with full PlayerCharacter FSM
        foreach (var (mat, dropTiles) in new[] {
            (TileType.Hardened, 12), // ~360 px/s
            (TileType.Hardened, 22), // ~500 px/s
            (TileType.Dirt,     22),
            (TileType.Stone,    35),
        })
        {
            sb.AppendLine($"\n=== NORMAL FALL ({dropTiles} tiles) onto 1x1 stairs | {mat} ===");
            sb.AppendLine("dx  | peakVy | maxCrush | dmg  | brk | endPos (x,y)      | postHitVel (vx,vy) | states(hit..hit+5)");
            for (int dx = 0; dx < (int)T; dx += 2)
            {
                var chunks = BuildStairs(mat, stepW: 1, stepH: 1, descendingRight: false);
                int solid0 = CountSolid(chunks);
                // Column 25 has surfaceRow = 30.
                var player = new PlayerCharacter(new Vector2(25 * T + dx, (30 - dropTiles) * T));
                player.Body.Impact = ShippedPlayerImpact();
                var bodies = new List<PhysicsBody> { player.Body };
                var ctrl = new Controller();

                float hp0 = player.Health;
                float peakVy = 0f, maxCrush = 0f;
                int hitF = -1;
                Vector2 postV = Vector2.Zero;
                var states = new List<string>();
                for (int f = 0; f < 90; f++)
                {
                    ctrl.InjectInput(new PlayerInput());
                    chunks.TickSprouts(Dt);
                    player.Update(ctrl, chunks, new HitboxWorld(), new HurtboxWorld(), Dt);
                    LaunchSystem.StepSwept(bodies, chunks, Dt, Gravity);

                    if (player.Body.Velocity.Y > peakVy) peakVy = player.Body.Velocity.Y;
                    if (player.Body.LastCrushImpulse > maxCrush) maxCrush = player.Body.LastCrushImpulse;
                    if (hitF < 0 && player.Body.ContactEvents.Count > 0)
                    {
                        hitF = f;
                        postV = player.Body.Velocity;
                    }
                    if (hitF >= 0 && f - hitF < 6) states.Add(player.CurrentStateName);
                }
                int broken = solid0 - CountSolid(chunks);
                float dmg = hp0 - player.Health;
                sb.AppendLine($"{dx,2}  | {peakVy,6:F0} | {maxCrush,8:F1} | {dmg,4:F2} | {broken,3} | ({player.Body.Position.X,6:F1},{player.Body.Position.Y,6:F1}) | ({postV.X,7:F1},{postV.Y,7:F1}) | {string.Join("->", states)}");
            }
        }

        // Check 2x1 gentler stairs too (vertical drop vy=600)
        sb.AppendLine("\n=== VERTICAL DROP vy=600 onto 2x1 stairs | Dirt ===");
        sb.AppendLine("dx  | postVel (vx, vy)     | crush | brk | events");
        var poly = PlayerCharacter.CreateBodyPolygon();
        for (int dx = 0; dx < (int)(2 * T); dx += 2)
        {
            var chunks = BuildStairs(TileType.Dirt, stepW: 2, stepH: 1, descendingRight: false);
            int solid0 = CountSolid(chunks);
            var body = new PhysicsBody(poly, new Vector2(24 * T + dx, 18 * T))
            {
                Impact = ShippedPlayerImpact(),
                Velocity = new Vector2(0f, 600f),
            };
            var bodies = new List<PhysicsBody> { body };
            string ev = "";
            float crush = 0f;
            for (int f = 0; f < 25; f++)
            {
                PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                if (body.ContactEvents.Count > 0)
                {
                    ev = FormatEvents(body.ContactEvents);
                    crush = body.LastCrushImpulse;
                    break;
                }
            }
            int broken = solid0 - CountSolid(chunks);
            sb.AppendLine($"{dx,2}  | ({body.Velocity.X,7:F1}, {body.Velocity.Y,7:F1}) | {crush,5:F0} | {broken,3} | {ev}");
        }

        _out.WriteLine(sb.ToString());
    }

    // Permanent regression assertions pinning:
    //   1. ComputeImpactCells bevel coverage (no 0-tile blind spots across sub-tile offsets).
    //   2. Order-independent 45° corner rebound via end-of-step net-Jn + 1-frame PrevNormalDv
    //      (same-step tread→riser, riser→tread, 2-frame riser→tread, and bevel all agree).
    //   3. Delayed velocity-cutoff Coulomb friction tames vertical/horizontal bevel slingshots.
    //   4. Below ImpactFrictionMinSpeed (220 px/s), Coulomb friction stays off.
    //   5. BodyState round-trips PrevNormalDv cleanly for rollback determinism.
    [Fact]
    public void Regression_StairImpactConsistencyAndDelayedCoulombFriction()
    {
        var poly = PlayerCharacter.CreateBodyPolygon();
        float T = Chunk.TileSize;

        // 1. 45° Dirt slam at 1000 px/s: every sub-tile offset breaks tiles (no bevel blind spot).
        float c1000 = 1000f / MathF.Sqrt(2f);
        for (int off = 0; off < (int)T; off++)
        {
            var chunks = BuildStairs(TileType.Dirt, 1, 1);
            int solid0 = CountSolid(chunks);
            var body = new PhysicsBody(poly, new Vector2(22 * T + off, 26 * T))
            {
                Impact = ShippedPlayerImpact(),
                Velocity = new Vector2(c1000, c1000),
            };
            var bodies = new List<PhysicsBody> { body };
            for (int f = 0; f < 10; f++) PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
            int broken = solid0 - CountSolid(chunks);
            Assert.True(broken >= 6, $"45° Dirt 1000 off={off} broke only {broken} tiles (bevel blind spot)");
        }

        // 2. 45° Hardened slam at 500 px/s: all 11 offsets (same-frame L-pocket, 2-frame
        //    riser→tread, and bevel) rebound cleanly and symmetrically without post-bounce bleed.
        float c500 = 500f / MathF.Sqrt(2f);
        for (int off = 0; off < (int)T; off++)
        {
            var chunks = BuildStairs(TileType.Hardened, 1, 1);
            var body = new PhysicsBody(poly, new Vector2(22 * T + off, 26 * T))
            {
                Impact = ShippedPlayerImpact(),
                Velocity = new Vector2(c500, c500),
            };
            var bodies = new List<PhysicsBody> { body };
            int hitF = -1;
            Vector2 vAfter2 = Vector2.Zero, vAfter3 = Vector2.Zero;
            for (int f = 0; f < 15; f++)
            {
                PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                if (hitF < 0 && body.ContactEvents.Count > 0) hitF = f;
                if (hitF >= 0 && f == hitF + 1) vAfter2 = body.Velocity;
                if (hitF >= 0 && f == hitF + 2) { vAfter3 = body.Velocity; break; }
            }
            Assert.InRange(vAfter2.X, -135f, -110f);
            Assert.InRange(vAfter2.Y, -135f, -110f);
            // Zero stale post-bounce friction bleed on the following frame.
            Assert.Equal(vAfter2.X, vAfter3.X, 1);
            Assert.Equal(vAfter2.Y, vAfter3.Y, 1);
        }

        // 3a. Vertical drop (vy = 600) onto Hardened stairs: bevel hits pop up-left, not down-left.
        for (int dx = 0; dx < (int)T; dx++)
        {
            var chunks = BuildStairs(TileType.Hardened, 1, 1);
            var body = new PhysicsBody(poly, new Vector2(25 * T + dx, 26 * T))
            {
                Impact = ShippedPlayerImpact(),
                Velocity = new Vector2(0f, 600f),
            };
            var bodies = new List<PhysicsBody> { body };
            for (int f = 0; f < 10; f++)
            {
                PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                if (body.ContactEvents.Count > 0) break;
            }
            Assert.True(body.Velocity.Y < 0f, $"dx={dx}: vertical drop should rebound upward, got {body.Velocity}");
            Assert.True(MathF.Abs(body.Velocity.X) < 220f, $"dx={dx}: bevel sideways slingshot too large: {body.Velocity}");
        }

        // 3b. Horizontal slam (vx = 800) into Hardened stairs: no forward-upward sky-rocket.
        for (int dy = 0; dy < (int)T; dy++)
        {
            var chunks = BuildStairs(TileType.Hardened, 1, 1);
            var body = new PhysicsBody(poly, new Vector2(22 * T, 29 * T + dy))
            {
                Impact = ShippedPlayerImpact(),
                Velocity = new Vector2(800f, 0f),
            };
            var bodies = new List<PhysicsBody> { body };
            for (int f = 0; f < 10; f++)
            {
                PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                if (body.ContactEvents.Count > 0) break;
            }
            Assert.True(body.Velocity.X < 40f, $"dy={dy}: horizontal slam shouldn't keep forward speed: {body.Velocity}");
            Assert.True(body.Velocity.Y > -320f, $"dy={dy}: bevel upward slingshot too large: {body.Velocity}");
        }

        // 4. Below ImpactFrictionMinSpeed (220 px/s), Coulomb friction stays off on flat floor bounce.
        {
            var rows = new List<string>();
            for (int r = 0; r < 40; r++) rows.Add(r >= 30 ? new string('X', 50) : new string('.', 50));
            var chunks = SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
            foreach (var chunk in chunks)
                for (int x = 0; x < Chunk.Size; x++)
                    for (int y = 0; y < Chunk.Size; y++)
                        if (chunk.Tiles[x, y].IsSolid) chunk.Tiles[x, y].Type = TileType.Hardened;

            var body = new PhysicsBody(poly, new Vector2(25 * T + 5f, 28 * T))
            {
                Impact = new ImpactDamage { Mass = 1f, BounceRestitution = 0.5f, BounceImpulseThreshold = 100f },
                Velocity = new Vector2(120f, 120f),
            };
            var bodies = new List<PhysicsBody> { body };
            for (int f = 0; f < 10; f++)
            {
                PhysicsWorld.StepSwept(bodies, chunks, Dt, Vector2.Zero);
                if (body.ContactEvents.Count > 0) break;
            }
            // Normal impulse on bounce is 1.5 * 120 = 180 < 220 ⇒ tangential vx untouched at 120.
            Assert.Equal(120f, body.Velocity.X, 1);
            Assert.Equal(-60f, body.Velocity.Y, 1);
        }

        // 5. BodyState round-trips PrevNormalDv.
        {
            var body = new PhysicsBody(poly, Vector2.Zero) { PrevNormalDv = new Vector2(-478f, 0f) };
            var snap = BodyState.Capture(body);
            body.PrevNormalDv = Vector2.Zero;
            snap.RestoreInto(body);
            Assert.Equal(new Vector2(-478f, 0f), body.PrevNormalDv);
        }
    }
}
