using System;
using MTile.Net.Tactical;

namespace MTile.Net;

// Flagship modular tactical duelist built on TacticalBrain:
//   * Strict 6-frame delayed opponent perception (ApexSense) + 14-button human rate cap
//   * LocalGrid + TacticalNav + SpaceField (Dual-Dijkstra + Bellman DP + Edge-Sweep Cut Index) + OpponentHabits
//   * 2-Ply Intent Matrix over 8 composable IEvalTerms & 4 OpponentReply archetypes
//   * Proven defense/micro-combat + synchronized dual-track aerials + proactive block-constraint & 2-step plans
public sealed class TacticianBot : TacticalBrain
{
    public static readonly DuelBot Create = (self, seed) => new TacticianBot(seed, self);

    private bool _intentMatrix = true;

    public TacticianBot(int seed = 1, int selfIndex = 0)
        : base(seed, selfIndex, addDefaultGuards: true)
    {
        // Tactician does not plant seeds; match ApexSense.Planting to actual capabilities so
        // ClodThrow / BlockCharge / setup scoring isn't skewed waiting on a garden.
        Sense.Planting = false;

        // 1. Sensors (ordered by blackboard dependency: LocalGrid -> TacticalNav -> SpaceField -> OpponentHabits -> EngagementModel).
        AddSensor(new LocalGridSensor());
        AddSensor(new TacticalNavSensor());
        AddSensor(new SpaceFieldSensor());
        AddSensor(new OpponentHabitsSensor());
        AddSensor(new EngagementModelSensor());

        // 2. Composable evaluation terms.
        DefaultEvalTerms.AddAll(this);

        // 3. Tactical proposers.
        AddProposer(new DefenseProposer(Sense));
        AddProposer(new CombatProposer(Sense));
        AddProposer(new CoordinatedAerialProposer());
        AddProposer(new BlockConstrainProposer());
        AddProposer(new PositionalProposer());

        // 4. Adaptive 2-ply reply weights from OpponentHabits (falls back to uniform if ablated).
        ReplyWeightProvider = ComputeReplyWeights;

        // 5. Continuous tactical advantage in [-1, +1] combining HP, meter, mobility, and rim danger.
        AdvantageProvider = ComputeAdvantage;
    }

    public override void Set(string knob, bool on)
    {
        if (string.IsNullOrWhiteSpace(knob)) return;
        switch (knob.ToLowerInvariant())
        {
            case "spacefield":
                base.Set("SpaceField", on);
                break;
            case "blockconstrain":
            case "blocks":
                base.Set("BlockConstrain", on);
                break;
            case "aerials":
                base.Set("CoordinatedAerial", on);
                break;
            case "habits":
                base.Set("OpponentHabits", on);
                break;
            case "engagement":
                base.Set("EngagementModel", on);
                break;
            case "clod":
                base.Set("ClodThrow", on);
                break;
            case "avalanche":
                base.Set("AvalancheEdgePush", on);
                break;
            case "thornbreach":
                base.Set("ThornRotBreach", on);
                break;
            case "intentmatrix":
                _intentMatrix = on;
                RiskAversion  = on ? 0.35f : 0f;
                break;
            default:
                base.Set(knob, on);
                break;
        }
    }

    private (float Rush, float Guard, float Jump, float Backoff) ComputeReplyWeights(BotContext ctx)
    {
        if (!_intentMatrix || Disabled.Contains("OpponentHabits"))
            return (0.25f, 0.25f, 0.25f, 0.25f);

        var habits = ctx.Get<OpponentHabitsData>();
        if (habits == null)
            return (0.25f, 0.25f, 0.25f, 0.25f);

        habits.GetReplyWeights(habits.CurrentSituation, out float r, out float g, out float j, out float b);
        return (r, g, j, b);
    }

    private static float ComputeAdvantage(BotContext ctx)
    {
        var v     = ctx.View;
        var grid  = ctx.Get<LocalGridData>();
        var space = ctx.Get<SpaceFieldData>();

        float hpTerm = Math.Clamp((v.MyHealth - v.TargetHealth) / 5f, -1f, 1f) * 0.48f;

        var m = v.Self.Abilities.Meters;
        float meterNorm = Math.Clamp((m.BuildMove + m.EruptMove) / 20f, 0f, 1f);
        float meterTerm = (meterNorm - 0.5f) * 0.16f;

        float mobTerm = space != null
            ? Math.Clamp(space.SelfMobility - space.OppMobility, -1f, 1f) * 0.22f
            : 0f;

        float rimTerm = grid != null
            ? Math.Clamp(grid.OppVoidLaunchDanger - grid.SelfVoidLaunchDanger, -1f, 1f) * 0.34f
            : 0f;

        return Math.Clamp(hpTerm + meterTerm + mobTerm + rimTerm, -1f, 1f);
    }
}
