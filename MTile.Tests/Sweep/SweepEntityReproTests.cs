using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Minimal stand-alone repros for Plans/sweep/ENTITY_FINDINGS.md. Each asserts the CORRECT
// behaviour, so a red test here is an open finding.
public class SweepEntityReproTests(ITestOutputHelper output)
{
    // EN-3. Hardened is the "unbreakable" wall material: TileTypes.IsUnbreakableWall
    // (World/Tile.cs:179-180, "The bedrock-grade wall materials"), TUTORIAL_PLAN §1/§5
    // ("The bulk of the level is unbreakable: Hardened ... Root: unbreakable"),
    // material_strengths.json ("lance-proof, never eaten"), PLANT_SEEDS_PLAN §8a (the garden's
    // "steep cliffs of indestructible rock ... so nobody can walk away"). Yet ChunkMap.DamageCell
    // exempts nothing: Hardened is an ordinary 120-HP cell, and a Bastion's rail bolts (2.6 tile
    // damage a frame of contact, RailBoltProjectile.DamagePerFrame) tunnel through a two-cell
    // Hardened wall. This test fires stock rail bolts at a Hardened wall, one every 1.5 s.
    // `shipped`: run on configs/material_strengths.json (Hardened 120 HP) instead of the
    // code defaults (Hardened 20 HP, MaterialStrengths.Defaults); 300 bolts = 7.5 min of fire.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RailBolts_DoNotBreakHardenedWalls(bool shipped)
    {
        if (shipped) MTile.Tests.Sim.ZzzRosterEval.LoadShippedConfigs();
        try { RailBoltsAtHardened(shipped ? 300 * 90 : 60 * 60); }
        finally { if (shipped) MTile.Tests.Sim.ZzzRosterEval.RestoreDefaultConfigs(); }
    }

    private void RailBoltsAtHardened(int frames)
    {
        output.WriteLine($"Hardened MaxHP {TileDamage.MaxHPFor(TileType.Hardened)}");
        var a = SweepEntityArena.Make(null);
        var chunks = a.Sim.Chunks;
        int row = SweepEntityArena.FloorRow - 3;   // a wall row clear of the floor
        int fired = 0;
        for (int f = 0; f < frames; f++)
        {
            if (f % 90 == 0)
            {
                a.Sim.SpawnEntity(new RailBoltProjectile(new Vector2(20 * Chunk.TileSize, (row + 0.5f) * Chunk.TileSize),
                                                         new Vector2(-1f, 0f), a.Sim.HitIds.Next(), Faction.Enemy));
                fired++;
            }
            a.Step(default, default);
            if (chunks.GetCellState(1, row) != TileState.Solid || chunks.GetCellState(0, row) != TileState.Solid)
            {
                output.WriteLine($"after {fired} bolts (f{f}): wall cells (0,{row})={chunks.GetCellState(0, row)} (1,{row})={chunks.GetCellState(1, row)} type {chunks.GetCellType(0, row)}");
                break;
            }
        }
        output.WriteLine($"cells (0..2,{row}): {chunks.GetCellState(0, row)}/{chunks.GetCellType(0, row)}, {chunks.GetCellState(1, row)}/{chunks.GetCellType(1, row)}, {chunks.GetCellState(2, row)}");
        Assert.Equal(TileState.Solid, chunks.GetCellState(1, row));
        Assert.Equal(TileState.Solid, chunks.GetCellState(0, row));
    }

    // The same rule at the lowest level: any single DamageCell of more than 120 breaks it.
    [Fact]
    public void DamageCell_DoesNotBreakAnUnbreakableWall()
    {
        var a = SweepEntityArena.Make(null);
        Assert.True(TileTypes.IsUnbreakableWall(a.Sim.Chunks.GetCellType(0, 20)));
        a.Sim.Chunks.DamageCell(0, 20, 200f, Vector2.UnitX);
        output.WriteLine($"Hardened (0,20) after DamageCell(200): {a.Sim.Chunks.GetCellState(0, 20)}");
        Assert.Equal(TileState.Solid, a.Sim.Chunks.GetCellState(0, 20));
    }

    // EN-6. Left/right mirror symmetry of the collision solver at a tile seam: a convex body
    // whose lowest vertex lands exactly on the seam between two floor tiles is pushed
    // sideways, the same world direction whichever side of the mirror it is on. Found as
    // the Quillback (an octagon, bottom vertex on its centre line) drifting on landing in one
    // run and not in the mirrored one. Physics/, not Entities/, but met here.
    [Theory]
    [InlineData(8)]
    public void SeamLanding_IsMirrorSymmetric(int sides)
    {
        Entity Make(float x)
        {
            var v = new Vector2[sides];
            for (int i = 0; i < sides; i++) { float t = i * MathHelper.TwoPi / sides; v[i] = new Vector2(MathF.Cos(t) * 12.6f, MathF.Sin(t) * 9f); }
            return new Entity(new PhysicsBody(new Polygon(v), new Vector2(x, SweepEntityArena.FloorTop - 40f)), 5f);
        }
        float xa = 54 * Chunk.TileSize;                       // exactly on a seam
        float xb = SweepEntityArena.Mx(xa);                   // its mirror, also a seam
        Entity ea = null, eb = null;
        var a = SweepEntityArena.Make(s => s.SpawnEntity(ea = Make(xa)), twoPlayers: false);
        var b = SweepEntityArena.Make(s => s.SpawnEntity(eb = Make(xb)), twoPlayers: false);
        for (int f = 0; f < 60; f++) { a.Step(default, default); b.Step(default, default); }
        float da = ea.Body.Position.X - xa, db = eb.Body.Position.X - xb;
        output.WriteLine($"{sides}-gon dropped on a seam: A drifted {da:F4} px, mirrored B drifted {db:F4} px (mirror symmetry wants db = -da)");
        Assert.True(MathF.Abs(da + db) < 1e-3f, $"A {da} B {db}");
    }

    // EN-7. A Generic entity (ball, balloon) recreated by a rollback restore (EntityFactory
    // .Rehydrate's Generic case) comes back without its Sprite: the factory builds a bare
    // Entity from the Polygon and Impact, and RestoreState carries no Sprite. Render-only:
    // the ball is drawn as its polygon outline after any rollback that had to recreate it.
    [Fact]
    public void RehydratedBall_KeepsItsSprite()
    {
        Entity ball = null;
        var a = SweepEntityArena.Make(s => s.SpawnEntity(ball = EntityFactory.Ball(new Vector2(SweepEntityArena.MidX, 300f))));
        var id = ball.Id;
        var snap = a.Sim.Snapshot();
        ball.Health = 0f;                          // dies -> swept at the end of the step
        a.Step(default, default);
        Assert.Null(a.Sim.Resolve(id));
        a.Sim.Restore(snap);                       // -> EntityFactory.Rehydrate(Generic)
        var back = a.Sim.Resolve(id);
        output.WriteLine($"original sprite {ball.Sprite?.GetType().Name ?? "null"}; rehydrated sprite {back?.Sprite?.GetType().Name ?? "null"}");
        Assert.NotNull(back.Sprite);
    }
}
