using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Small direct-drive rig for the combat round-two repros (Plans/sweep/COMBAT2_FINDINGS.md):
// a real two-player Simulation on SweepCombatSpecHarness.Arena (floor top y = 132,
// symmetric about x = 0), with the state-reactive stepping the frame-scripted SweepRun
// cannot do. P0 = sim.Player (left, faces right), P1 = the secondary (right, faces left).
internal sealed class C2Rig
{
    public static readonly float Y = SweepCombatSpecHarness.SpawnY;
    public Simulation Sim;
    public PlayerCharacter P0, P1;
    public int F;   // frames stepped since construction (settle included)

    public static C2Rig Make(float x0 = -15f, float x1 = 15f, Func<ChunkMap> terrain = null, int settle = 30)
    {
        var sim = new Simulation((terrain ?? (() => SweepCombatSpecHarness.Arena()))(), new Vector2(x0, Y));
        var (p1, _) = sim.AddSecondaryPlayer(new Vector2(x1, Y));
        var r = new C2Rig { Sim = sim, P0 = sim.Player, P1 = p1 };
        for (int i = 0; i < settle; i++)
        {
            var a = new PlayerInput { MouseWorldPosition = r.P1.Body.Position };
            var b = new PlayerInput { MouseWorldPosition = r.P0.Body.Position };
            if (i == 15) { a.Right = x0 < x1; a.Left = x0 >= x1; b.Left = x0 < x1; b.Right = x0 >= x1; }
            r.Step(a, b);
        }
        return r;
    }

    public void Step(PlayerInput a, PlayerInput b) { Sim.Step(a, b); F++; }
    public void Idle(int n) { for (int i = 0; i < n; i++) Step(Aim(P1), Aim(P0)); }
    public static PlayerInput Aim(PlayerCharacter at) => new() { MouseWorldPosition = at.Body.Position };

    public static void SetVoidY(Simulation sim, float y)
        => typeof(Simulation).GetProperty("VoidY")!.SetValue(sim, y);

    public static string Flags(PlayerCharacter p)
    {
        var c = p.Combat;
        return $"{p.CurrentActionName}/{p.CurrentStateName} hp={p.Health:F3} dmg={c.DamageTaken:F3} pos=({p.Body.Position.X:F1},{p.Body.Position.Y:F1}) " +
               $"v=({p.Body.Velocity.X:F0},{p.Body.Velocity.Y:F0}) hs={(c.HitstunActive ? $"{c.HitstunExpireFrame - p.Frame}" : "-")}#{c.HitstunChain} " +
               $"st={(c.StunActive ? $"{c.StunExpireFrame - p.Frame}" : "-")} stop={(c.HitstopActive ? $"{c.HitstopExpireFrame - p.Frame}" : "-")} " +
               $"la={(c.Launched ? 1 : 0)} gr={(c.GrabbedActive ? 1 : 0)} gd={(c.GuardActive ? 1 : 0)}{(c.GuardCharged ? "C" : "")}{(c.GuardBroken ? "B" : "")} " +
               $"rec={(p.Abilities.Condition.RecoveryActive ? $"{p.Abilities.Condition.RecoveryExpireFrame - p.Frame}" : "-")} hid={p.CurrentActionVars.HitId}";
    }

    // Body-reaching hitboxes currently published by `p`.
    public List<Hitbox> BoxesOf(PlayerCharacter p)
        => Sim.Hitboxes.All.Where(h => h.Source == p.Id && h.Targets != HitTargets.TilesOnly).ToList();

    public static string Ascii(ChunkMap c, int x0, int x1, int y0, int y1)
    {
        var sb = new StringBuilder();
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                var s = c.GetCellState(x, y);
                sb.Append(s == TileState.Solid ? '#' : s == TileState.Spike ? '^' : '.');
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
