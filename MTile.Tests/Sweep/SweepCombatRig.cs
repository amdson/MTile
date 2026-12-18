using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Shared harness for the combat sweep repros (Plans/sweep/COMBAT_CODE_FINDINGS.md).
// A real two-player Simulation on a flat, left/right-symmetric stone floor, so a
// scenario can be mirrored about the arena's centre line and P0/P1 compared.
internal sealed class SweepCombatRig
{
    public const float Ts = Chunk.TileSize;
    public const int   Width = 64;          // tiles; centre line at x = 32 * Ts
    public const int   FloorRow = 12;
    public static readonly float MidX = Width * 0.5f * Ts;

    public Simulation Sim;
    public PlayerCharacter P0, P1;

    public static ChunkMap Floor()
    {
        var rows = new List<string>();
        for (int y = 0; y < 16; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < Width; x++) sb.Append(y >= FloorRow ? 'X' : 'O');
            rows.Add(sb.ToString());
        }
        var chunks = SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        for (int x = 0; x < Width; x++)
            for (int y = FloorRow; y < 16; y++)
                chunks.EditorSetCell(x, y, TileState.Solid, TileType.Hardened);
        return chunks;
    }

    // Two players `gap` px apart, symmetric about MidX, settled on the floor and facing
    // each other.
    public static SweepCombatRig Make(float gap)
    {
        float y = FloorRow * Ts - 14f;
        var sim = new Simulation(Floor(), new Vector2(MidX - gap * 0.5f, y));
        var (p1, _) = sim.AddSecondaryPlayer(new Vector2(MidX + gap * 0.5f, y));
        var rig = new SweepCombatRig { Sim = sim, P0 = sim.Player, P1 = p1 };
        for (int i = 0; i < 30; i++) rig.Step(Idle(rig.P1.Body.Position), Idle(rig.P0.Body.Position));
        // Face each other (a ground tap toward the opponent), then pin the exact gap.
        rig.Step(new PlayerInput { Right = true, MouseWorldPosition = rig.P1.Body.Position },
                 new PlayerInput { Left  = true, MouseWorldPosition = rig.P0.Body.Position });
        rig.P0.Body.Position = new Vector2(MidX - gap * 0.5f, rig.P0.Body.Position.Y);
        rig.P1.Body.Position = new Vector2(MidX + gap * 0.5f, rig.P1.Body.Position.Y);
        rig.P0.Body.Velocity = Vector2.Zero;
        rig.P1.Body.Velocity = Vector2.Zero;
        for (int i = 0; i < 10; i++) rig.Step(Idle(rig.P1.Body.Position), Idle(rig.P0.Body.Position));
        return rig;
    }

    public static PlayerInput Idle(Vector2 aim) => new() { MouseWorldPosition = aim };

    public void Step(PlayerInput i0, PlayerInput i1) => Sim.Step(i0, i1);

    // Mirror an input authored for a right-facing P0 into P1's frame (x -> 2*MidX - x).
    public static PlayerInput Mirror(PlayerInput i)
    {
        var m = i;
        m.Left = i.Right; m.Right = i.Left;
        m.MouseWorldPosition = new Vector2(2f * MidX - i.MouseWorldPosition.X, i.MouseWorldPosition.Y);
        return m;
    }

    // One player's observable state, expressed in P0's (right-facing) frame when `mirror`.
    public static string Fingerprint(PlayerCharacter p, bool mirror, float posTol = 0.05f)
    {
        float x = mirror ? 2f * MidX - p.Body.Position.X : p.Body.Position.X;
        float vx = mirror ? -p.Body.Velocity.X : p.Body.Velocity.X;
        var c = p.Combat;
        return $"x={Q(x, posTol)} y={Q(p.Body.Position.Y, posTol)} vx={Q(vx, 0.5f)} vy={Q(p.Body.Velocity.Y, 0.5f)} " +
               $"hp={p.Health:F3} act={p.CurrentActionName} mv={p.CurrentStateName} " +
               $"hs={c.HitstunActive} st={c.StunActive} stop={c.HitstopActive} la={c.Launched} " +
               $"grab={c.GrabbedActive} guard={c.GuardActive}";
    }

    private static string Q(float v, float tol) { float r = MathF.Round(v / tol); return (r == 0f ? 0f : r).ToString("F0"); }
}

internal static class SweepDump
{
    // Every instance field (public and private) of an object, recursively one level for
    // reference members of the given types — the rollback fingerprint.
    public static string Fields(object o)
    {
        if (o == null) return "null";
        var sb = new StringBuilder();
        foreach (var f in o.GetType().GetFields(System.Reflection.BindingFlags.Instance
                     | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
        {
            var v = f.GetValue(o);
            if (v is ConditionState or CombatState or BuildMeters) sb.Append(f.Name).Append("={").Append(Fields(v)).Append("} ");
            else if (v is float fl) sb.Append(f.Name).Append('=').Append(BitConverter.SingleToInt32Bits(fl)).Append(' ');
            else if (v is Vector2 vv) sb.Append(f.Name).Append('=').Append(BitConverter.SingleToInt32Bits(vv.X)).Append(',').Append(BitConverter.SingleToInt32Bits(vv.Y)).Append(' ');
            else if (v is null || v.GetType().IsValueType || v is string) sb.Append(f.Name).Append('=').Append(v).Append(' ');
        }
        return sb.ToString();
    }

    public static string Player(PlayerCharacter p)
        => $"{p.CurrentActionName}/{p.CurrentStateName} pos={BitConverter.SingleToInt32Bits(p.Body.Position.X)},{BitConverter.SingleToInt32Bits(p.Body.Position.Y)} " +
           $"vel={BitConverter.SingleToInt32Bits(p.Body.Velocity.X)},{BitConverter.SingleToInt32Bits(p.Body.Velocity.Y)} hp={BitConverter.SingleToInt32Bits(p.Health)} " +
           $"AV[{Fields(p.CurrentActionVars)}] AB[{Fields(p.Abilities)}]";
}
