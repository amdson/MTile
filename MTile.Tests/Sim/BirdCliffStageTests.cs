using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Tests for the "bird_cliff" survival minigame (Stages/BirdCliffStage.cs):
// narrow high stone pillar + thick dirt cap + simultaneous living root & rot overlays +
// escalating DiveBird flock + void knock-off run reset + deterministic rollback.
public class BirdCliffStageTests
{
    private static Simulation NewSim()
        => new(new GameConfig { SpawnSecondPlayer = false }, Stages.Get("bird_cliff"));

    [Fact]
    public void PillarGeometry_IsHighNarrowStoneWithThickDirtCap_AndBothOverlays()
    {
        var stage = Stages.Get("bird_cliff");
        Assert.Equal("bird_cliff", stage.Name);
        Assert.True(stage.Solo);

        var g = NewSim();
        // Player spawns centered above the narrow crown and lands cleanly.
        for (int i = 0; i < 30; i++) g.Step(default, default);
        Assert.True(g.Player.IsAlive);
        Assert.Equal(0, g.PlayerDeaths);
        Assert.True(g.Player.Body.Position.Y < g.VoidY);

        int midX = Stages.BirdCliffMidX;
        int surface = Stages.BirdCliffSurface;

        // Top deck is narrow (18 tiles: [63..80]) with open air outside both rims.
        int leftSolid = midX;
        while (g.Chunks.GetCellState(leftSolid - 1, surface) == TileState.Solid) leftSolid--;
        int rightSolid = midX;
        while (g.Chunks.GetCellState(rightSolid + 1, surface) == TileState.Solid) rightSolid++;
        int topWidth = rightSolid - leftSolid + 1;
        Assert.Equal(Stages.BirdCliffHalfTop * 2, topWidth);
        Assert.Equal(TileState.Empty, g.Chunks.GetCellState(leftSolid - 1, surface));
        Assert.Equal(TileState.Empty, g.Chunks.GetCellState(rightSolid + 1, surface));

        // Thick dirt cap (5..7 rows) transitioning into tall stone spire below.
        int dirtRows = 0;
        int stoneRows = 0;
        bool sawStone = false;
        for (int y = surface; y <= Stages.BirdCliffBottomRow; y++)
        {
            Assert.Equal(TileState.Solid, g.Chunks.GetCellState(midX, y));
            var t = g.Chunks.GetCellType(midX, y);
            if (t == TileType.Dirt)
            {
                Assert.False(sawStone, $"dirt below stone at row {y}");
                dirtRows++;
            }
            else
            {
                Assert.Equal(TileType.Stone, t);
                sawStone = true;
                stoneRows++;
            }

            // Every cliff cell carries BOTH LivingRoot and RotOverlay simultaneously.
            Assert.True(g.Chunks.LivingRoots.Has(midX, y), $"missing LivingRoot at ({midX},{y})");
            Assert.True(g.Chunks.RotOverlay.Has(midX, y), $"missing RotOverlay at ({midX},{y})");
        }

        Assert.InRange(dirtRows, Stages.BirdCliffMinDirt, Stages.BirdCliffMaxDirt);
        Assert.True(stoneRows >= 45, $"expected tall stone pillar, got {stoneRows} stone rows");

        // Column narrows monotonically with depth: left edge never widens left, right edge
        // never widens right, and every solid tile below the crown has solid directly above it
        // (zero standable ledges anywhere along the pillar).
        int prevLeft = leftSolid;
        int prevRight = rightSolid;
        for (int y = surface + 1; y <= Stages.BirdCliffBottomRow; y++)
        {
            int lx = midX;
            while (g.Chunks.GetCellState(lx - 1, y) == TileState.Solid) lx--;
            int rx = midX;
            while (g.Chunks.GetCellState(rx + 1, y) == TileState.Solid) rx++;

            Assert.True(lx >= prevLeft, $"Row {y} widened left ({lx} < {prevLeft}), creating a standable ledge.");
            Assert.True(rx <= prevRight, $"Row {y} widened right ({rx} > {prevRight}), creating a standable ledge.");
            for (int x = lx; x <= rx; x++)
                Assert.Equal(TileState.Solid, g.Chunks.GetCellState(x, y - 1));

            prevLeft = lx;
            prevRight = rx;
        }
        int bottomWidth = prevRight - prevLeft + 1;
        Assert.True(bottomWidth < topWidth, $"Spire should visibly taper with depth (top={topWidth}, bottom={bottomWidth}).");
    }

    [Fact]
    public void CliffOverlays_RegenerateBrokenDirtAndDecayBlocksPlacedOnTop()
    {
        var g = NewSim();
        int x = Stages.BirdCliffMidX + 4;
        int topY = Stages.BirdCliffSurface;

        // 1. Break a dirt cap cell: LivingRoot keeps the overlay and regenerates Dirt.
        g.Chunks.BreakCell(x, topY);
        Assert.Equal(TileState.Empty, g.Chunks.GetCellState(x, topY));
        Assert.True(g.Chunks.LivingRoots.Has(x, topY));
        Assert.True(g.Chunks.RotOverlay.Has(x, topY));

        int regenFrames = g.Chunks.LivingRoots.DefaultRegenFrames;
        for (int i = 0; i < regenFrames + 4; i++)
            g.Chunks.TickSprouts(Simulation.FixedDt);

        Assert.Equal(TileState.Solid, g.Chunks.GetCellState(x, topY));
        Assert.Equal(TileType.Dirt, g.Chunks.GetCellType(x, topY));

        // 2. Place a player block on top of the rot-infested cliff: it rapidly decays & breaks,
        //    while the underlying cliff dirt remains intact.
        int aboveY = topY - 1;
        Assert.NotNull(g.Chunks.TryRequestTile(x, aboveY, TileType.Stone, owner: 0));
        int decayFrames = g.Chunks.RotOverlay.DecayFrames;
        for (int i = 0; i < decayFrames + 25; i++)
            g.Chunks.TickSprouts(Simulation.FixedDt);

        Assert.Equal(TileState.Empty, g.Chunks.GetCellState(x, aboveY));
        Assert.Equal(TileState.Solid, g.Chunks.GetCellState(x, topY));
    }

    [Fact]
    public void FlockEscalatesOverTime_AndVoidKnockOffResetsRunWhileKeepingBest()
    {
        var g = NewSim();
        int initialBirds = g.Entities.Count(e => e.Kind == EntityKind.DiveBird && !e.IsDead);
        Assert.Equal(2, initialBirds);

        // Keep player safely dodging away from diving birds while time advances past the first
        // two escalation thresholds (~26s = 1560 frames).
        var safePos = g.Player.Body.Position;
        for (int i = 0; i < 1600; i++)
        {
            float dodgeX = safePos.X;
            foreach (var b in g.Entities.OfType<DiveBirdEnemy>())
            {
                if (!b.IsDead && b.Mode == DiveBirdMode.Dive && Vector2.Distance(b.Body.Position, new Vector2(dodgeX, safePos.Y)) < 48f)
                    dodgeX = b.Body.Position.X < safePos.X ? safePos.X + 70f : safePos.X - 70f;
            }
            g.Player.Body.Position = new Vector2(dodgeX, safePos.Y);
            g.Player.Body.Velocity = Vector2.Zero;
            g.Player.Health = g.Player.MaxHealth;
            g.Step(default, default);
        }

        int escalatedBirds = g.Entities.Count(e => e.Kind == EntityKind.DiveBird && !e.IsDead);
        Assert.True(escalatedBirds >= 4, $"expected flock to escalate over time, got {escalatedBirds}");
        Assert.True(g.StageVars[0] >= 1500);
        Assert.Equal(g.StageVars[0], g.StageVars[2]);

        // Kill one bird directly -> downed counter increments on next tick.
        var victim = g.Entities.First(e => e.Kind == EntityKind.DiveBird && !e.IsDead);
        victim.Health = 0f;
        g.Step(default, default);
        g.Step(default, default);
        Assert.True(g.StageVars[3] >= 1, $"expected downed count >= 1, got {g.StageVars[3]}");

        int bestBeforeFall = g.StageVars[2];

        // Drop player off the narrow cliff into the void.
        g.Player.Body.Position = new Vector2((Stages.BirdCliffMidX + 40) * Chunk.TileSize,
                                             (Stages.BirdCliffVoidRow + 2) * Chunk.TileSize);
        g.Player.Body.Velocity = new Vector2(0f, 200f);

        int guard = 0;
        while (g.PlayerDeaths == 0 && guard < 120) { g.Step(default, default); guard++; }
        Assert.Equal(1, g.PlayerDeaths);

        // Next tick detects the KO, resets run timer & downed count, preserves Best, and resets flock to 2.
        g.Step(default, default);
        Assert.True(g.StageVars[0] <= 2, $"run timer should reset, got {g.StageVars[0]}");
        Assert.Equal(0, g.StageVars[3]);
        Assert.True(g.StageVars[2] >= bestBeforeFall);

        g.Step(default, default);
        int resetBirds = g.Entities.Count(e => e.Kind == EntityKind.DiveBird && !e.IsDead);
        Assert.Equal(2, resetBirds);
    }

    [Fact]
    public void SnapshotRestore_ReproducesBirdCliffDeterministically()
    {
        var g = NewSim();
        var safePos = g.Player.Body.Position;
        for (int i = 0; i < 400; i++)
        {
            g.Player.Body.Position = safePos;
            g.Player.Body.Velocity = Vector2.Zero;
            g.Step(default, default);
        }

        var snap = g.Snapshot();
        for (int i = 0; i < 360; i++)
        {
            g.Player.Body.Position = safePos;
            g.Player.Body.Velocity = Vector2.Zero;
            g.Step(default, default);
        }
        ulong hashA = g.Checksum();
        int[] varsA = (int[])g.StageVars.Clone();

        g.Restore(snap);
        for (int i = 0; i < 360; i++)
        {
            g.Player.Body.Position = safePos;
            g.Player.Body.Velocity = Vector2.Zero;
            g.Step(default, default);
        }
        ulong hashB = g.Checksum();

        Assert.Equal(hashA, hashB);
        Assert.Equal(varsA, g.StageVars);
    }

    [Fact]
    public void BirdCliffBirds_AreOneHitFragile_AndExplodeWithInstantDeathAndImmediateFlockReset()
    {
        var g = NewSim();
        var initialBirds = g.Entities.OfType<DiveBirdEnemy>().ToList();
        Assert.Equal(2, initialBirds.Count);
        foreach (var b in initialBirds)
        {
            Assert.True(b.OneHitKill, "bird_cliff birds should be 1-hit fragile");
            Assert.True(b.ExplosiveDive, "bird_cliff birds should use explosive instant-death dives");
            Assert.True(b.Health <= 0.05f, $"expected near-zero HP, got {b.Health}");
        }

        // 1. A single minimal hit (e.g. a weak poke) fatally launches a cliff bird into its
        //    short death-bounce tumble, crediting the kill immediately and despawning cleanly.
        var target = initialBirds[0];
        var poke = new Hitbox(
            target.Body.Bounds, hitId: 9001, damage: 0.20f,
            knockbackImpulse: new Vector2(120f, -60f),
            owner: Faction.Player1, source: g.Player.Id,
            targets: HitTargets.EntitiesOnly, bodyDamage: 0.20f,
            clank: ClankKind.Blade);
        target.OnHit(poke, new Hurtbox(target.Body.Bounds, target.Faction, target.Id));
        Assert.Equal(DiveBirdMode.Dying, target.Mode);
        Assert.True(target.IsDying);
        Assert.False(target.IsDead, "cliff bird should bounce briefly in Dying mode before despawning");
        var hitPos = target.Body.Position;

        // Next tick immediately credits the kill and excludes the dying bird from the active flock.
        g.Step(default, default);
        Assert.Equal(1, g.StageVars[3]);
        Assert.Equal(1, g.StageVars[7]);

        for (int f = 0; f < 45 && !target.IsDead; f++) g.Step(default, default);
        Assert.True(target.IsDead, "cliff bird should despawn after its death-bounce tumble");
        Assert.True(Vector2.Distance(hitPos, target.Body.Position) > 20f,
            $"cliff bird should visibly bounce away before disappearing (moved {Vector2.Distance(hitPos, target.Body.Position):F1}px)");
        Assert.Equal(1, g.StageVars[3]); // no double-count when the dying bird finishes despawning

        // 2. Unblocked explosive dive on stationary player explodes, causes instant death,
        //    and immediately resets the flock on the very same respawn frame.
        var g2 = NewSim();
        // Wait for player to land & initial respawn i-frames to finish, keeping player healthy.
        for (int f = 0; f < 30; f++) g2.Step(default, default);

        // Escalate slightly by spawning an extra bird so reset back to 2 is unmistakable.
        var extra = new DiveBirdEnemy(g2.Player.Body.Position + new Vector2(-120f, -130f));
        extra.ConfigureCliffVariant();
        g2.SpawnEntity(extra);
        var oldIds = g2.Entities.OfType<DiveBirdEnemy>().Select(b => b.Id).ToHashSet();
        Assert.Equal(3, oldIds.Count);

        int blasts = 0;
        g2.OnChargedBlast += (_, _, _) => blasts++;

        // Stand still until a cliff bird completes its windup and dives into the player.
        int deathFrame = -1;
        for (int f = 0; f < 420; f++)
        {
            g2.Step(default, default);
            if (g2.PlayerDeaths > 0)
            {
                deathFrame = f;
                break;
            }
        }

        Assert.True(deathFrame >= 0, "expected explosive cliff bird dive to instant-kill stationary player");
        Assert.True(blasts >= 1, $"expected bird explosion blast event, got {blasts}");
        // On the exact death/respawn frame, old flock is already swept and replaced by 2 fresh birds!
        var newBirds = g2.Entities.OfType<DiveBirdEnemy>().ToList();
        Assert.Equal(2, newBirds.Count);
        foreach (var nb in newBirds)
            Assert.DoesNotContain(nb.Id, oldIds);
        Assert.Equal(0, g2.StageVars[0]);
        Assert.Equal(0, g2.StageVars[3]);
    }

    [Fact]
    public void PlayerRespawn_WhenSpawnBlockedByBlocks_LineSearchesUpToFirstEmptySpace()
    {
        var g = NewSim();
        for (int f = 0; f < 10; f++) g.Step(default, default);

        var spawn = g.RespawnPoint;
        int sx = (int)MathF.Floor(spawn.X / Chunk.TileSize);
        int sy = (int)MathF.Floor(spawn.Y / Chunk.TileSize);

        // Stack solid stone right across and above the default spawn point (6 rows high).
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -4; dy <= 2; dy++)
                g.Chunks.EditorSetCell(sx + dx, sy + dy, TileState.Solid, TileType.Stone);

        int highestPlacedRow = sy - 4;

        // Kill player -> respawn must search straight upward into empty air above the stack.
        g.Player.Health = 0f;
        g.Step(default, default);

        Assert.Equal(1, g.PlayerDeaths);
        Assert.True(g.Player.IsAlive);
        Assert.Equal(spawn.X, g.Player.Body.Position.X, precision: 2);
        Assert.True(g.Player.Body.Bounds.Bottom <= highestPlacedRow * Chunk.TileSize + 0.5f,
            $"expected respawn above row {highestPlacedRow} (y={highestPlacedRow * Chunk.TileSize}), got bottom={g.Player.Body.Bounds.Bottom:F1}");

        // Verify zero solid tiles overlap the respawned player's body AABB.
        var b = g.Player.Body.Bounds;
        int x0 = (int)MathF.Floor(b.Left / Chunk.TileSize);
        int x1 = (int)MathF.Floor(b.Right / Chunk.TileSize);
        int y0 = (int)MathF.Floor(b.Top / Chunk.TileSize);
        int y1 = (int)MathF.Floor(b.Bottom / Chunk.TileSize);
        for (int gx = x0; gx <= x1; gx++)
            for (int gy = y0; gy <= y1; gy++)
                Assert.NotEqual(TileState.Solid, g.Chunks.GetCellState(gx, gy));
    }
}
