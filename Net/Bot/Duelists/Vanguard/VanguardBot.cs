using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Vanguard: fort zoner + garden (README.md alongside).
public sealed class VanguardBot : FortBot
{
    public static readonly DuelBot Create = (self, seed) => new VanguardBot(seed, self);

    public readonly VanguardPlant Garden;

    // The spike moat waits (a) while the working pool is being saved for a spitter and
    // (b) at a spot the fort is about to leave: opponent out of reach and not coming.
    public int   MoatPriority   = 3;   // bit 1: save for the spitter; bit 2: no moat at a spot we are leaving
    public bool  ReturnToGarden = true;
    public bool  HoldForSpitter = true;
    public float SpitterCover   = 19f * Chunk.TileSize;   // a tile inside its 20-tile range

    // Plant seeds (VanguardPlant)? Default BotRoster.PlantsByDefault; off, Vanguard is
    // Rampart's brain at the league reaction time.
    public bool Plants
    {
        get => !Disabled.Contains(nameof(VanguardPlant));
        set { if (value) Disabled.Remove(nameof(VanguardPlant)); else Disabled.Add(nameof(VanguardPlant)); }
    }

    public VanguardBot(int seed = 1, int selfIndex = 0) : base(seed, selfIndex)
    {
        ReactionFrames = 6;   // the league minimum (Rampart runs 8)
        Garden = new VanguardPlant(Sense);
        Plants = BotRoster.PlantsByDefault;
        SetManeuvers(new List<BotManeuver>
        {
            new EscapeGrabManeuver(),
            new RampartGuard(),
            new PulseManeuver(),
            new SlashManeuver(),
            new StabManeuver(),
            new EncloseManeuver(),
            new RampartCrystalWave(),
            new AvalancheCrushManeuver(),
            MakeFortWallUp(),
            new RampartSpikeMoat(Sense),
            new BackoffManeuver(),
            new BreachManeuver(),
            Garden,
            new PlantStrikeManeuver(),
            new SiegeDodgeManeuver(),
        });
    }

    // Tuning knobs by name, for A/B harnesses (set before the first Poll).
    public void Set(string key, float val)
    {
        switch (key)
        {
            case "react":    ReactionFrames = (int)val; break;
            case "plants":   Plants = val != 0; break;
            case "spitter":  Garden.UseSpitter = val != 0; break;
            case "snapper":  Garden.UseSnapper = val != 0; break;
            case "thorns":   Garden.UseThorns = val != 0; break;
            case "spitters": Garden.Spitters = (int)val; break;
            case "hold":     HoldForSpitter = val != 0; break;
            case "soil":     Garden.LaySoil = val != 0; break;
            case "moatprio": MoatPriority = (int)val; break;
            case "regarden": ReturnToGarden = val != 0; break;
            case "quiet":    QuietFrames = (int)val; break;
            case "advgap":   AdvanceGap = val * Chunk.TileSize; break;
            case "advto":    AdvanceTo = val * Chunk.TileSize; break;
            case "off":      Disabled.Add(Maneuvers[(int)val].Name); break;
            default:         throw new ArgumentException(key);
        }
    }

    protected override bool ShouldSkip(BotManeuver m, BotView v)
        => m is RampartSpikeMoat && MoatYields(v);

    protected override bool SuspendsLocomotion(BotManeuver m)
        => m.OwnsLocomotion || m.Move.SuspendsStance;

    protected override void AfterStep(BotView v, ref PlayerInput input)
    {
        // Never leave the seed bar selected outside the gardener's own script (sticky sim
        // state: the spike moat and walls would plant seeds instead).
        if (v.Self.SeedBarActive && Garden.SteppedFrame != v.Frame)
        {
            input.RightClick = false;
            input.Num1 = input.Num2 = input.Num3 = input.Num4 = input.Num5 = false;
            input.F = !v.Previous.F;
        }
    }

    protected override bool PreUpdateHome(BotView v, ref int quiet)
    {
        // A spitter of ours near home that reaches the opponent is doing the fort's work:
        // hold the ground (no advance), and while it is still growing don't push either.
        // Once it is mature the ordinary quiet rule decides — if its shots stop landing for
        // QuietFrames (walled off, out of sight) the fort pushes like Rampart's.
        var cover = HoldForSpitter ? CoveringSpitter(v) : null;
        // Away from a garden whose spitter reaches the opponent (respawned, relocated,
        // knocked off): the fort goes back to it — two tiles in front of the plant.
        if (cover == null && ReturnToGarden && v.Grounded && MathF.Abs(v.Dx) > 5f * Chunk.TileSize)
        {
            var g = GardenInRange(v);
            if (g != null)
            {
                int side = v.TargetPos.X >= g.Body.Position.X ? 1 : -1;
                Sense.HomeX = g.Body.Position.X + side * 1.5f * Chunk.TileSize;
                cover = g;
            }
        }
        if (cover != null && cover.Growth < cover.GrowSeconds) quiet = 0;
        return cover != null;
    }

    private bool MoatYields(BotView v)
    {
        if (MoatPriority == 0) return false;
        bool gardenOn = !Disabled.Contains(Garden.Name);
        if ((MoatPriority & 1) != 0 && gardenOn && Garden.SavingForSpitter(v)) return true;
        float closing = -Sense.TargetVelSmooth.X * v.Toward;
        return (MoatPriority & 2) != 0 && MathF.Abs(v.Dx) > AdvanceGap && closing < 15f;
    }

    // Any live spitter of ours the opponent is in range of: the garden to fight from.
    private PlantEntity GardenInRange(BotView v)
    {
        PlantEntity best = null; float bestD = float.MaxValue;
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && p.Seed == SeedKind.Spitter && !p.IsDead && !p.Spent && !p.Dormant && p.Owner == v.Self.Id)
            {
                float d = Vector2.Distance(p.Body.Position, v.TargetPos);
                if (d <= SpitterCover && d < bestD) { best = p; bestD = d; }
            }
        return best;
    }

    private PlantEntity CoveringSpitter(BotView v)
    {
        int home = (int)MathF.Floor(Sense.HomeX / Chunk.TileSize);
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && p.Seed == SeedKind.Spitter && !p.IsDead && !p.Spent && !p.Dormant && p.Owner == v.Self.Id
                && Math.Abs(p.CellX - home) <= Garden.NearTiles
                && Vector2.Distance(p.Body.Position, v.TargetPos) <= SpitterCover) return p;
        return null;
    }
}
