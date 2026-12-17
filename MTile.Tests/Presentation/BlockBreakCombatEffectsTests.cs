using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Presentation;

// Directional tile-break impulse propagation and big-hit shockwave VFX tests.
// Named with both "Block" and "Combat" so `scripts/test-group.py combat` and `terrain`
// both exercise this suite automatically.
public class BlockBreakCombatEffectsTests
{
    private static Vector2 CellCenter(int gtx, int gty) => new(
        gtx * Chunk.TileSize + Chunk.TileSize * 0.5f,
        gty * Chunk.TileSize + Chunk.TileSize * 0.5f);

    private static ChunkMap MakeWall(int width, int height, TileType type = TileType.Dirt)
    {
        var rows = new List<string>();
        for (int y = 0; y < height; y++) rows.Add(new string('X', width));
        var chunks = MTile.Tests.Sim.SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        foreach (var chunk in chunks)
            for (int x = 0; x < Chunk.Size; x++)
                for (int y = 0; y < Chunk.Size; y++)
                    if (chunk.Tiles[x, y].IsSolid) chunk.Tiles[x, y].Type = type;
        return chunks;
    }

    [Fact]
    public void PlainBreakAndDamageCell_KeepZeroDirectionAndFireBothEvents()
    {
        var chunks = MakeWall(8, 8, TileType.Sand);
        int legacyCount = 0;
        var impacts = new List<(Vector2 pos, TileType type, Vector2 dir, float intensity)>();
        chunks.OnTileBroken += (_, _) => legacyCount++;
        chunks.OnTileBrokenImpact += (p, t, d, s, _) => impacts.Add((p, t, d, s));

        Assert.True(chunks.BreakCell(2, 2));
        Assert.True(chunks.DamageCell(3, 2, 100f));

        Assert.Equal(2, legacyCount);
        Assert.Equal(2, impacts.Count);
        foreach (var imp in impacts)
        {
            Assert.Equal(TileType.Sand, imp.type);
            Assert.Equal(Vector2.Zero, imp.dir);
            Assert.Equal(0f, imp.intensity);
        }
    }

    [Fact]
    public void CombatSystem_LightVsBigHit_PropagatesDirectionAndHigherIntensity()
    {
        var chunks = MakeWall(16, 12, TileType.Sand);
        var combat = new CombatSystem();
        var hitboxes = new HitboxWorld();
        var hurtboxes = new HurtboxWorld();

        var impacts = new List<(Vector2 pos, TileType type, Vector2 dir, float intensity)>();
        chunks.OnTileBrokenImpact += (p, t, d, s, _) => impacts.Add((p, t, d, s));

        // 1. Light directional slash to the right (+X) on cell (2, 4).
        var c1 = CellCenter(2, 4);
        var lightDir = Vector2.Normalize(new Vector2(1f, -0.25f));
        hitboxes.Publish(new Hitbox(
            new BoundingBox(c1.X - 3f, c1.Y - 3f, c1.X + 3f, c1.Y + 3f),
            hitId: 1, damage: 0.5f, knockbackImpulse: lightDir * 100f,
            owner: Faction.Player1, source: EntityId.None, debugColor: Color.White,
            bodyDamage: 0.25f, mode: KnockbackMode.Collision,
            strikeDir: lightDir, strikeVelocity: lightDir * 200f));
        // Repeated frames so sand (1.5 HP) breaks from 0.5/frame light slash.
        for (int i = 0; i < 4 && impacts.Count == 0; i++)
            combat.Apply(chunks, hitboxes, hurtboxes, _ => null);

        Assert.Single(impacts);
        var light = impacts[0];
        Assert.True(Vector2.Dot(light.dir, lightDir) > 0.99f,
            $"Light hit dir {light.dir} should align with {lightDir}");
        Assert.True(light.intensity > 0.15f && light.intensity < Effects.BigHitThreshold,
            $"Light hit intensity {light.intensity} should be positive but below BigHitThreshold");

        // 2. Heavy sweet-spot smash downward-right on cell (10, 4).
        impacts.Clear();
        hitboxes.Clear();
        var c2 = CellCenter(10, 4);
        var heavyDir = Vector2.Normalize(new Vector2(0.4f, 1f));
        hitboxes.Publish(new Hitbox(
            new BoundingBox(c2.X - 3f, c2.Y - 3f, c2.X + 3f, c2.Y + 3f),
            hitId: 2, damage: 2.0f, knockbackImpulse: heavyDir * 900f,
            owner: Faction.Player1, source: EntityId.None, debugColor: Color.OrangeRed,
            bodyDamage: 1.6f, mode: KnockbackMode.Collision,
            strikeDir: heavyDir, strikeVelocity: heavyDir * 700f,
            launchDecay: 500f, sweetSpot: true));
        combat.Apply(chunks, hitboxes, hurtboxes, _ => null);

        Assert.Single(impacts);
        var heavy = impacts[0];
        Assert.True(Vector2.Dot(heavy.dir, heavyDir) > 0.99f,
            $"Heavy hit dir {heavy.dir} should align with {heavyDir}");
        Assert.True(heavy.intensity >= Effects.BigHitThreshold,
            $"Heavy hit intensity {heavy.intensity} should meet/exceed BigHitThreshold ({Effects.BigHitThreshold})");
        Assert.True(heavy.intensity > light.intensity * 1.5f,
            $"Heavy hit intensity {heavy.intensity} should clearly exceed light {light.intensity}");
    }

    [Fact]
    public void CombatSystem_TilesOnlyOccludedBurst_UsesOutwardOriginDirectionAndBigHitIntensity()
    {
        // Open space on the left (x=0..4), solid sand wall starting at x=5.
        var rows = new List<string>();
        for (int y = 0; y < 10; y++) rows.Add(".....XXXXX");
        var chunks = MTile.Tests.Sim.SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        foreach (var chunk in chunks)
            for (int x = 0; x < Chunk.Size; x++)
                for (int y = 0; y < Chunk.Size; y++)
                    if (chunk.Tiles[x, y].IsSolid) chunk.Tiles[x, y].Type = TileType.Sand;

        var impacts = new List<(Vector2 pos, TileType type, Vector2 dir, float intensity)>();
        chunks.OnTileBrokenImpact += (p, t, d, s, _) => impacts.Add((p, t, d, s));

        var combat = new CombatSystem();
        var hitboxes = new HitboxWorld();
        var hurtboxes = new HurtboxWorld();

        var origin = CellCenter(3, 5);
        var target = CellCenter(5, 5);
        // BurstAction's TilesOnly pattern: Knockback=Zero, StrikeDir=Zero, Origin=caster, Damage=TileMaxHP.
        hitboxes.Publish(new Hitbox(
            new BoundingBox(target.X - 4f, target.Y - 4f, target.X + 4f, target.Y + 4f),
            hitId: 10, damage: TileDamage.TileMaxHP, knockbackImpulse: Vector2.Zero,
            owner: Faction.Player1, source: EntityId.None, debugColor: Color.Orange,
            targets: HitTargets.TilesOnly, origin: origin));

        for (int i = 0; i < 3 && impacts.Count == 0; i++)
            combat.Apply(chunks, hitboxes, hurtboxes, _ => null);

        Assert.NotEmpty(impacts);
        foreach (var imp in impacts)
        {
            var expected = Vector2.Normalize(imp.pos - origin);
            Assert.True(Vector2.Dot(imp.dir, expected) > 0.98f,
                $"Burst TilesOnly break dir {imp.dir} should point away from origin ({expected})");
            Assert.True(imp.intensity >= Effects.BigHitThreshold,
                $"Burst TilesOnly intensity {imp.intensity} should trigger big-hit shockwave");
        }
    }

    [Fact]
    public void ImpactSpringField_BigCrater_EmitsDirectionalHighIntensityBreaks()
    {
        var chunks = MakeWall(16, 16, TileType.Dirt);
        var impacts = new List<(Vector2 pos, TileType type, Vector2 dir, float intensity)>();
        chunks.OnTileBrokenImpact += (p, t, d, s, _) => impacts.Add((p, t, d, s));

        var strikeDir = Vector2.UnitY; // straight down into floor
        var seeds = new List<(int gtx, int gty)> { (8, 8) };
        ImpactSpringField.Apply(chunks, 8, 8, strikeDir, RecoveryAction.PerfectTileImpact, seeds);

        Assert.True(impacts.Count >= 3, $"Expected crater to break multiple tiles, broke {impacts.Count}");

        Vector2 sumDir = Vector2.Zero;
        float maxIntensity = 0f;
        foreach (var imp in impacts)
        {
            Assert.True(imp.dir.Length() > 0.99f, "ImpactSpringField break dir should be normalized");
            sumDir += imp.dir;
            if (imp.intensity > maxIntensity) maxIntensity = imp.intensity;
        }
        var avgDir = Vector2.Normalize(sumDir);
        Assert.True(Vector2.Dot(avgDir, strikeDir) > 0.80f,
            $"Crater average break dir {avgDir} should align strongly with impact dir {strikeDir}");
        Assert.True(maxIntensity >= Effects.BigHitThreshold,
            $"Crater max intensity {maxIntensity} should exceed BigHitThreshold");
    }

    [Fact]
    public void ChargedBlast_EmitsRadialOutwardHighIntensityBreaks()
    {
        var rows = new List<string>();
        for (int y = 0; y < 3; y++) rows.Add(new string('O', 24));
        for (int y = 3; y < 12; y++) rows.Add(new string('X', 24));
        var chunks = MTile.Tests.Sim.SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        var sim = new Simulation(chunks, CellCenter(2, 2));
        for (int f = 0; f < 5; f++) sim.Step(new PlayerInput());

        var blastCenter = CellCenter(14, 6);
        chunks.Charge.Set(14, 6);
        chunks.BreakCell(14, 6);

        var impacts = new List<(Vector2 pos, TileType type, Vector2 dir, float intensity)>();
        chunks.OnTileBrokenImpact += (p, t, d, s, _) => impacts.Add((p, t, d, s));

        for (int f = 0; f < 20; f++) sim.Step(new PlayerInput());

        Assert.True(impacts.Count >= 6, $"Expected ChargedBlast to break multiple cells, got {impacts.Count}");
        foreach (var imp in impacts)
        {
            var outward = imp.pos - blastCenter;
            if (outward.LengthSquared() < 1e-2f) continue;
            outward.Normalize();
            Assert.True(Vector2.Dot(imp.dir, outward) > 0.98f,
                $"ChargedBlast tile dir {imp.dir} should point radially outward ({outward})");
            Assert.True(imp.intensity >= Effects.BigHitThreshold,
                $"ChargedBlast tile intensity {imp.intensity} should be big-hit");
        }
    }

    [Fact]
    public void SiegeBlast_EmitsRadialDiscAndAimedLanceBigHitBreaks()
    {
        // Open space at x=0..3, dirt wall from x=4..20.
        var rows = new List<string>();
        for (int y = 0; y < 14; y++) rows.Add("....XXXXXXXXXXXXXXXXX");
        var chunks = MTile.Tests.Sim.SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        foreach (var chunk in chunks)
            for (int x = 0; x < Chunk.Size; x++)
                for (int y = 0; y < Chunk.Size; y++)
                    if (chunk.Tiles[x, y].IsSolid) chunk.Tiles[x, y].Type = TileType.Dirt;

        var impacts = new List<(Vector2 pos, TileType type, Vector2 dir, float intensity)>();
        chunks.OnTileBrokenImpact += (p, t, d, s, _) => impacts.Add((p, t, d, s));

        var muzzle = CellCenter(2, 7);
        var aim = Vector2.UnitX;
        var reach = SiegeBlast.Fire(chunks, null, null, muzzle, aim, EntityId.None);

        Assert.True(reach.BlastCellsBroken > 0);
        Assert.True(impacts.Count > reach.BlastCellsBroken, "Lance should break cells beyond the blast disc");

        // All blast disc breaks point radially away from muzzle; all lance breaks point along +X.
        int lanceChecked = 0;
        foreach (var imp in impacts)
        {
            Assert.True(imp.intensity >= Effects.BigHitThreshold,
                $"SiegeBlast break intensity {imp.intensity} should exceed BigHitThreshold");
            if (Vector2.Distance(imp.pos, muzzle) > SiegeBlast.BlastRadius + Chunk.TileSize)
            {
                Assert.True(Vector2.Dot(imp.dir, aim) > 0.99f,
                    $"Siege lance break dir {imp.dir} should align with aim {aim}");
                lanceChecked++;
            }
            else
            {
                var radial = Vector2.Normalize(imp.pos - muzzle);
                Assert.True(Vector2.Dot(imp.dir, radial) > 0.95f,
                    $"Siege blast break dir {imp.dir} should point away from muzzle {radial}");
            }
        }
        Assert.True(lanceChecked >= 4, $"Expected at least 4 lance breaks past blast radius, saw {lanceChecked}");
    }

    [Fact]
    public void EffectsTileBreak_BiasesDebrisVelocityAlongAttackDir_AndSpawnsShockwaveOnlyForBigHits()
    {
        var dir = Vector2.Normalize(new Vector2(1f, -0.5f));

        // 1. Legacy 4-arg default call: no rings, classic 8 squares.
        var legacyPs = new ParticleSystem(256);
        Effects.TileBreak(legacyPs, Vector2.Zero, Color.Gray);
        Assert.Equal(8, legacyPs.Count);
        foreach (var p in legacyPs.Active)
            Assert.Equal(ParticleKind.Square, p.Kind);

        // 2. Light directional hit: chunks bias strongly along `dir`, zero Ring shockwaves.
        var lightPs = new ParticleSystem(256);
        Effects.TileBreak(lightPs, Vector2.Zero, Color.Tan, dir, intensity: 0.30f);
        Vector2 lightVelSum = Vector2.Zero;
        int lightSquares = 0;
        int lightRings = 0;
        foreach (var p in lightPs.Active)
        {
            if (p.Kind == ParticleKind.Square)
            {
                lightSquares++;
                lightVelSum += p.Velocity;
                Assert.True(Vector2.Dot(p.Velocity, dir) > 0f,
                    $"Directional chunk velocity {p.Velocity} should move forward along {dir}");
            }
            else if (p.Kind == ParticleKind.Ring) lightRings++;
        }
        Assert.Equal(8, lightSquares);
        Assert.Equal(0, lightRings);
        var lightAvgDir = Vector2.Normalize(lightVelSum);
        Assert.True(Vector2.Dot(lightAvgDir, dir) > 0.85f,
            $"Light hit avg chunk dir {lightAvgDir} should align closely with {dir}");

        // 3. Big hit: faster directional debris + shockwave Ring(s) + Line streaks + Glow flash/dust.
        var bigPs = new ParticleSystem(256);
        Effects.TileBreak(bigPs, Vector2.Zero, Color.SlateGray, dir, intensity: 1.05f);
        Vector2 bigVelSum = Vector2.Zero;
        int bigSquares = 0, bigRings = 0, bigLines = 0, bigGlows = 0;
        foreach (var p in bigPs.Active)
        {
            switch (p.Kind)
            {
                case ParticleKind.Square:
                    bigSquares++;
                    bigVelSum += p.Velocity;
                    Assert.True(Vector2.Dot(p.Velocity, dir) > 0f);
                    break;
                case ParticleKind.Ring: bigRings++; break;
                case ParticleKind.Line: bigLines++; break;
                case ParticleKind.Glow: bigGlows++; break;
            }
        }
        Assert.True(bigSquares >= 8);
        Assert.True(bigRings >= 1, "Big hit should spawn at least one shockwave Ring");
        Assert.True(bigLines >= 6, "Big hit should spawn directional shockwave Line streaks");
        Assert.True(bigGlows >= 4, "Big hit should spawn flash + dust Glow particles");

        float lightAvgSpeed = (lightVelSum / lightSquares).Length();
        float bigAvgSpeed   = (bigVelSum / bigSquares).Length();
        Assert.True(bigAvgSpeed > lightAvgSpeed * 1.4f,
            $"Big hit chunk speed ({bigAvgSpeed:F1}) should be notably faster than light ({lightAvgSpeed:F1})");
        Assert.True(Vector2.Dot(Vector2.Normalize(bigVelSum), dir) > 0.85f,
            "Big hit chunks should stay tightly aligned with attack direction");
    }

    [Fact]
    public void PresentTileBreaks_ClustersLargeRadialBlastWithoutRingSpam()
    {
        // Simulate a 20-tile radial explosion breaking on a single frame.
        var center = new Vector2(200f, 150f);
        var events = new List<PresentationEvent>();
        int idx = 0;
        for (int gx = -2; gx <= 2; gx++)
        for (int gy = -2; gy <= 2; gy++)
        {
            if (gx == 0 && gy == 0) continue;
            if (gx * gx + gy * gy > 5) continue;
            var pos = center + new Vector2(gx * Chunk.TileSize, gy * Chunk.TileSize);
            var dir = Vector2.Normalize(pos - center);
            events.Add(new PresentationEvent(
                simFrame: 42,
                id: new PresentationId(PresentationKind.TileBreak, 10 + gx, 10 + gy),
                pos: pos,
                payload: (int)TileType.Stone,
                direction: dir,
                intensity: 1.1f));
            idx++;
        }
        Assert.True(idx >= 16);

        var ps = new ParticleSystem(1024);
        Effects.PresentTileBreaks(ps, events);

        int rings = 0;
        foreach (var p in ps.Active)
        {
            if (p.Kind == ParticleKind.Ring)
            {
                rings++;
                // Radial explosion rings stay centered at the epicenter (zero drift).
                Assert.True(p.Velocity.LengthSquared() < 1e-4f,
                    $"Radial explosion ring should expand in place, had velocity {p.Velocity}");
                Assert.True(Vector2.Distance(p.Position, center) < Chunk.TileSize,
                    $"Radial ring should center near blast epicenter {center}, got {p.Position}");
            }
        }
        Assert.InRange(rings, 1, 2); // Aggregated shockwave, NOT 20 overlapping rings!
        Assert.True(ps.Count < 260, $"Particle budget should stay bounded on multi-tile blast (was {ps.Count})");
    }

    [Fact]
    public void PresentTileBreaks_DirectionalCluster_EmitsForwardSurgingShockwave()
    {
        var dir = Vector2.UnitX;
        var events = new List<PresentationEvent>();
        for (int i = 0; i < 4; i++)
        {
            events.Add(new PresentationEvent(
                simFrame: 15,
                id: new PresentationId(PresentationKind.TileBreak, 5 + i, 5),
                pos: CellCenter(5 + i, 5),
                payload: (int)TileType.Dirt,
                direction: dir,
                intensity: 0.95f));
        }

        var ps = new ParticleSystem(512);
        Effects.PresentTileBreaks(ps, events);

        int rings = 0;
        foreach (var p in ps.Active)
        {
            if (p.Kind == ParticleKind.Ring)
            {
                rings++;
                Assert.True(Vector2.Dot(p.Velocity, dir) > 10f,
                    $"Directional smash ring should surge forward along {dir}, got {p.Velocity}");
            }
        }
        Assert.InRange(rings, 1, 2);
    }

    [Fact]
    public void PresentationEventLog_PreservesBreakDirectionAndDedupesAcrossRollback()
    {
        var log = new PresentationEventLog();
        var id = new PresentationId(PresentationKind.TileBreak, 7, 9);
        var dir = Vector2.Normalize(new Vector2(-1f, 0.5f));

        log.Emit(30, id, CellCenter(7, 9), (int)TileType.Stone, dir, 0.92f);
        Assert.Single(log.Pending);
        var ev = log.Pending[0];
        Assert.Equal((int)TileType.Stone, ev.Payload);
        Assert.Equal(dir, ev.Direction);
        Assert.Equal(0.92f, ev.Intensity);

        log.Clear();
        // Rollback replay of the same frame & cell must still dedupe.
        log.Emit(30, id, CellCenter(7, 9), (int)TileType.Stone, dir, 0.92f);
        Assert.Empty(log.Pending);
    }

    [Fact]
    public void StackedMultiLayerBreakAndPlace_EmitDistinctLayerEventsAndPresentationIds()
    {
        var chunks = new ChunkMap();
        chunks.EditorSetCell(4, 4, TileState.Solid, TileType.Wood);
        chunks.EditorSetCell(4, 4, TileState.Solid, TileType.Dirt);
        chunks.EditorSetCell(4, 4, TileState.Solid, TileType.Leaves);

        var log = new PresentationEventLog();
        var brokenLayers = new List<(TileZLayer layer, TileType type)>();
        int frame = 10;
        chunks.OnTileBrokenImpact += (pos, type, dir, intensity, layer) =>
        {
            brokenLayers.Add((layer, type));
            log.Emit(frame,
                     new PresentationId(PresentationKind.TileBreak,
                                        (int)MathF.Floor(pos.X / Chunk.TileSize),
                                        (int)MathF.Floor(pos.Y / Chunk.TileSize),
                                        (int)layer),
                     pos, (int)type, dir, intensity);
        };
        chunks.OnTilePlacedLayer += (pos, type, layer) =>
            log.Emit(frame,
                     new PresentationId(PresentationKind.TilePlace,
                                        (int)MathF.Floor(pos.X / Chunk.TileSize),
                                        (int)MathF.Floor(pos.Y / Chunk.TileSize),
                                        (int)layer),
                     pos, (int)type);

        // One strong hit breaks +1 Leaves, 0 Dirt, and -1 Wood in the same cell on the same frame.
        Assert.True(chunks.DamageCellStack(4, 4, 1000f, out var sum, Vector2.UnitX, 1.0f));
        Assert.True(sum.Broke(TileZLayer.Foreground));
        Assert.True(sum.Broke(TileZLayer.Mid));
        Assert.True(sum.Broke(TileZLayer.Background));

        Assert.Equal(3, brokenLayers.Count);
        Assert.Equal((TileZLayer.Foreground, TileType.Leaves), brokenLayers[0]);
        Assert.Equal((TileZLayer.Mid,        TileType.Dirt),   brokenLayers[1]);
        Assert.Equal((TileZLayer.Background, TileType.Wood),   brokenLayers[2]);

        // All 3 layers must survive PresentationEventLog deduplication as distinct PresentationIds.
        Assert.Equal(3, log.Pending.Count);
        Assert.Equal((int)TileZLayer.Foreground, log.Pending[0].Id.C);
        Assert.Equal((int)TileType.Leaves,       log.Pending[0].Payload);
        Assert.Equal((int)TileZLayer.Mid,        log.Pending[1].Id.C);
        Assert.Equal((int)TileType.Dirt,         log.Pending[1].Payload);
        Assert.Equal((int)TileZLayer.Background, log.Pending[2].Id.C);
        Assert.Equal((int)TileType.Wood,         log.Pending[2].Payload);

        // Rollback replay of the same frame & cell+layer still dedupes every layer.
        log.Clear();
        foreach (var (layer, type) in brokenLayers)
            log.Emit(frame, new PresentationId(PresentationKind.TileBreak, 4, 4, (int)layer),
                     CellCenter(4, 4), (int)type, Vector2.UnitX, 1.0f);
        Assert.Empty(log.Pending);

        // Same-frame multi-layer placement on one cell also produces distinct PresentationIds.
        frame = 20;
        chunks.EditorSetCell(6, 6, TileState.Solid, TileType.Stone);
        Assert.NotNull(chunks.TryRequestTile(6, 6, TileType.Leaves));
        Assert.NotNull(chunks.TryRequestTile(6, 6, TileType.Stone, layer: TileZLayer.Background));
        Assert.Equal(2, log.Pending.Count);
        Assert.Equal(PresentationKind.TilePlace, log.Pending[0].Id.Kind);
        Assert.Equal((int)TileZLayer.Foreground, log.Pending[0].Id.C);
        Assert.Equal(PresentationKind.TilePlace, log.Pending[1].Id.Kind);
        Assert.Equal((int)TileZLayer.Background, log.Pending[1].Id.C);

        log.Clear();
        log.Emit(frame, new PresentationId(PresentationKind.TilePlace, 6, 6, (int)TileZLayer.Foreground),
                 CellCenter(6, 6), (int)TileType.Leaves);
        log.Emit(frame, new PresentationId(PresentationKind.TilePlace, 6, 6, (int)TileZLayer.Background),
                 CellCenter(6, 6), (int)TileType.Stone);
        Assert.Empty(log.Pending);
    }
}
