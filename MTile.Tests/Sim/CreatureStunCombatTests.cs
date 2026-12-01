using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The creature half of the stun split (2026-11-24). PlayerCharacter.OnHit used to infer a
// stun for any Impulse-mode hit from a non-player that moved the player >= 210 px/s; that
// fallback is gone, and every creature / projectile hitbox now DECLARES its stun
// (Hitbox.StunSeconds) - a constant on the heavy fixed-impulse attacks, and
// CombatState.CreatureStunFor(impulse) on the ActionSpec pool actions whose knockback is
// fighter data. These pin that the heavy hits still stun and the light ones still don't,
// and that nothing infers a stun any more.
public class CreatureStunCombatTests(ITestOutputHelper output)
{
    private const float PulserFloorTopY = 12 * Chunk.TileSize;

    private static ChunkMap PulserCourse()
    {
        var rows = new string[16];
        for (int y = 0; y < 16; y++) rows[y] = new string(y >= 12 ? 'X' : 'O', 48);
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    // A heavy creature hit (the Pulser's 650 impulse, dv 260) still stuns, through its
    // declared StunSeconds.
    [Fact]
    public void HeavyCreatureHit_Pulser_StillStuns()
    {
        var sim = new Simulation(PulserCourse(), new Vector2(20 * Chunk.TileSize, PulserFloorTopY - 30f),
            g => g.SpawnEntity(new PulserEnemy(new Vector2(25 * Chunk.TileSize,
                                                           PulserFloorTopY - PulserEnemy.BodyRadius - 1f))));
        int f = 0;
        for (; f < 300 && sim.Player.Combat.DamageTaken == 0f; f++) sim.Step(default);
        output.WriteLine($"pulse landed on frame {f}, dmg {sim.Player.Combat.DamageTaken:F2}, stun {sim.Player.Combat.StunActive}");

        Assert.True(sim.Player.Combat.DamageTaken > 0f, "The pulse never landed.");
        Assert.True(sim.Player.Combat.StunActive, "The Pulser's pulse (dv 260) must still stun the player.");
    }

    // A light creature hit (the template swing, |(250,-110)| = 273, dv 109) still does not.
    [Fact]
    public void LightCreatureHit_TemplateSwing_DoesNotStun()
    {
        var floor = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: -4, originTileY: 0);
        const float floorTopY = 3 * Chunk.TileSize;
        var sim = new Simulation(floor, new Vector2(40f, floorTopY - 12f),
            g => g.SpawnEntity(EnemyFactory.Create(EntityKind.Template, new Vector2(300f, floorTopY - 11f))));

        bool stunned = false;
        int hitFrame = -1;
        for (int f = 0; f < 480; f++)
        {
            sim.Step(default);
            if (hitFrame < 0 && sim.Player.Combat.DamageTaken > 0f) hitFrame = f;
            if (sim.Player.Combat.StunActive) stunned = true;
        }
        output.WriteLine($"first hit frame {hitFrame}, dmg {sim.Player.Combat.DamageTaken:F2}, stunned {stunned}");

        Assert.True(hitFrame >= 0, "The template enemy never landed a hit.");
        Assert.False(stunned, "A light creature swing must not stun.");
    }

    // The spec pool actions read their stun off the impulse they publish, so every kit
    // stuns where it did under the old line: the stock shove (716) and an over-the-line
    // melee spec (Wardstep's 579) stun; the stock swing, contact, lunge, slam, lash,
    // pounce and mine do not.
    [Fact]
    public void SpecActions_StunWhereTheOldLineDid()
    {
        float Stun(ActionKind k) => CombatState.CreatureStunFor(ActionSpec.Default(k).Knockback);

        Assert.Equal(CombatState.DefaultStunSeconds, Stun(ActionKind.Shove));
        Assert.Equal(CombatState.DefaultStunSeconds, CombatState.CreatureStunFor(new Vector2(550f, -180f)));
        foreach (var k in new[] { ActionKind.Melee, ActionKind.Contact, ActionKind.Lunge, ActionKind.Slam,
                                  ActionKind.Lash, ActionKind.Mine })
            Assert.Equal(0f, Stun(k));
        // The line itself: impulse 525 on the player's 2.5 mass is dv 210.
        Assert.Equal(0f, CombatState.CreatureStunFor(new Vector2(524f, 0f)));
        Assert.Equal(CombatState.DefaultStunSeconds, CombatState.CreatureStunFor(new Vector2(525f, 0f)));
    }

    // Nothing infers a stun any more: a hard creature hit with no StunSeconds does not
    // stun, and the same hit declaring one does.
    [Fact]
    public void CreatureHit_StunsOnlyWhenDeclared()
    {
        Hitbox Hit(PlayerCharacter p, float stun) =>
            new(p.Body.Bounds, hitId: 1, damage: 0.4f, knockbackImpulse: new Vector2(900f, 0f),
                owner: Faction.Enemy, source: new EntityId(77), stunSeconds: stun);

        var bare = new PlayerCharacter(new Vector2(40f, 20f));
        bare.OnHit(Hit(bare, 0f), new Hurtbox(bare.Body.Bounds, Faction.Player1, bare.Id));
        Assert.True(bare.Combat.HitstunActive);
        Assert.False(bare.Combat.StunActive, "An undeclared creature hit must not stun, however hard.");

        var declared = new PlayerCharacter(new Vector2(40f, 20f));
        declared.OnHit(Hit(declared, CombatState.DefaultStunSeconds),
                       new Hurtbox(declared.Body.Bounds, Faction.Player1, declared.Id));
        Assert.True(declared.Combat.StunActive, "A declared creature stun must land.");
    }
}
