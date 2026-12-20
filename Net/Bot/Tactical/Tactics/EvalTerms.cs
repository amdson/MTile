using System;
using System.Collections.Generic;

namespace MTile.Net.Tactical;

// Composable evaluation terms scored across every (TacticProposal, OpponentReply) state
// in TacticalBrain's 2-ply Intent Matrix. Each term is stateless and independently ablatable
// by its Name via TacticalBrain.Set(name, false).

public sealed class HpTradeTerm : IEvalTerm
{
    public string Name   => "EvalHp";
    public float  Weight { get; set; } = 1.0f;

    public float Evaluate(in TacticalState s, BotContext ctx)
    {
        // Scale risk aversion on incoming damage up at disadvantage, slightly down when pressing a lead.
        float takenWeight = s.Advantage < 0f
            ? 1.15f + 0.55f * (-s.Advantage)
            : 1.15f - 0.25f * s.Advantage;
        return s.ExpectedDealt - takenWeight * s.ExpectedTaken;
    }
}

public sealed class SpaceControlTerm : IEvalTerm
{
    public string Name   => "EvalSpace";
    public float  Weight { get; set; } = 0.35f;

    public float Evaluate(in TacticalState s, BotContext ctx)
        => 0.5f * (s.SelfSpaceValue - 0.5f * s.OppSpaceValue) + 0.45f * s.CenterControl;
}

public sealed class MobilityCornerTerm : IEvalTerm
{
    public string Name   => "EvalMobility";
    public float  Weight { get; set; } = 0.40f;

    public float Evaluate(in TacticalState s, BotContext ctx)
        => 0.5f * (s.SelfMobility - s.OppMobility) + 0.85f * s.OppMobilityCut;
}

public sealed class RimSafetyTerm : IEvalTerm
{
    public string Name   => "EvalRim";
    public float  Weight { get; set; } = 0.90f;

    public float Evaluate(in TacticalState s, BotContext ctx)
    {
        float selfScale = s.Advantage < 0f ? 1.35f : 0.95f;
        return s.OppRimDanger * 0.75f - s.SelfRimDanger * selfScale;
    }
}

public sealed class WallSlamLaunchTerm : IEvalTerm
{
    public string Name   => "EvalLaunch";
    public float  Weight { get; set; } = 0.65f;

    public float Evaluate(in TacticalState s, BotContext ctx)
        => s.WallSlamPotential;
}

public sealed class HeightLosTerm : IEvalTerm
{
    public string Name   => "EvalHeight";
    public float  Weight { get; set; } = 0.18f;

    public float Evaluate(in TacticalState s, BotContext ctx)
        => s.HeightAdvantage;
}

public sealed class MeterExposureTerm : IEvalTerm
{
    public string Name   => "EvalCost";
    public float  Weight { get; set; } = 0.30f;

    public float Evaluate(in TacticalState s, BotContext ctx)
        => -0.35f * s.MeterSpent - 0.65f * s.ExposurePenalty;
}

public sealed class UrgencyTerm : IEvalTerm
{
    public string Name   => "EvalUrgency";
    public float  Weight { get; set; } = 1.0f;

    public float Evaluate(in TacticalState s, BotContext ctx)
        => s.UrgencyBonus;
}

public static class DefaultEvalTerms
{
    public static void AddAll(TacticalBrain brain)
    {
        brain.AddEvalTerm(new HpTradeTerm());
        brain.AddEvalTerm(new SpaceControlTerm());
        brain.AddEvalTerm(new MobilityCornerTerm());
        brain.AddEvalTerm(new RimSafetyTerm());
        brain.AddEvalTerm(new WallSlamLaunchTerm());
        brain.AddEvalTerm(new HeightLosTerm());
        brain.AddEvalTerm(new MeterExposureTerm());
        brain.AddEvalTerm(new UrgencyTerm());
    }
}
