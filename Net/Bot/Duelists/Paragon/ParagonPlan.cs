using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// What the fight needs right now, decided from the things both players can read off the HUD
// and the map: the two health bars (the pale part is a heal in progress), the distance,
// and who is standing where. ParagonBot's maneuvers still do the fighting; the plan says how
// close to stand, which kinds of move to favour, and which to leave alone.
//
// Healing is a crouched wind-up that any damage breaks off (AbsorbAction), so theirs is a clock:
// one touch before it runs out and they get nothing (Goal.Deny). Paragon does not absorb blocks
// itself yet, so MyLeft is always infinite and Goal.Heal never comes up.
internal sealed class ParagonPlan(ApexSense sense)
{
    public enum Goal { Fight, Heal, Deny, Siege }

    // Ablation switches (ParagonBot.Set).
    public bool HealOn = true, DenyOn = true, SiegeOn = true, FinishOn = true;

    // Tuning.
    public float Margin = 0.5f;      // HP more hurt than them before I break off to heal
    public float ClearGap = 85f;     // px between us before I can turn away
    public float RoomFrac = 0.7f;    // share of the ground behind me I count on using
    public float KeepGap = 62f;      // closer than this the getaway has failed
    public float DenyLead = 1.4f;    // s in hand before their heal lands at which I drop everything and go
    public float HealPocket = 230f;  // px to back off to

    public Goal Now { get; private set; }
    public float MyLack, FoeLack;       // HP a finished heal would give each side
    public float MyLeft, FoeLeft;       // seconds until it does (infinite when unhurt)
    public bool  Urgent;                // Deny: this heal finishes unless we go now
    public int[] Frames = new int[4];   // frames spent on each goal

    private const float T = Chunk.TileSize;
    private int _since, _above;

    // Seconds for either of us to close `gap` to slash range at a run.
    private static float Closing(float gap) => MathF.Max(0f, gap - 50f) / MovementConfig.Current.MaxWalkSpeed;

    public void Update(BotView v, float gap)
    {
        // Health bars are read live, like HP everywhere else in the roster: they are on the HUD.
        MyLack  = v.Self.MaxHealth - v.MyHealth;
        FoeLack = v.Target.MaxHealth - v.TargetHealth;
        MyLeft  = v.Self.HealSecondsLeft;
        FoeLeft = v.Target.HealSecondsLeft;

        bool above = v.Dy < -5.5f * T && sense.TargetGrounded && !sense.TargetOffStage;
        _above = above ? _above + 1 : 0;

        var goal = Pick(v, gap);
        _since = goal == Now ? _since + 1 : 0;
        Now = goal;
        Frames[(int)goal]++;
    }

    private Goal Pick(BotView v, float gap)
    {
        float reach = Closing(gap);
        Urgent = DenyOn && FoeLack > 0.15f && FoeLeft < reach + DenyLead;

        if (SiegeOn && _above > 25) return Goal.Siege;

        // Getting away is worth it when a pause gives me more than it gives them, and there is
        // somewhere to go: distance already, or ground behind me.
        if (HealOn && MyLack > 0.2f)
        {
            float room = MathF.Min(sense.MyBack, 400f) / MovementConfig.Current.MaxWalkSpeed;
            bool behind  = MyLack > FoeLack + (Now == Goal.Heal ? Margin - 0.4f : Margin);
            bool canMake = MyLeft < reach + room * (Now == Goal.Heal ? 1f : RoomFrac);
            bool clear   = gap > (Now == Goal.Heal ? KeepGap : ClearGap) || sense.TargetOffStage || sense.TargetHelpless;
            if (behind && canMake && clear) return Goal.Heal;
        }
        if (DenyOn && FoeLack > 0.15f && (Urgent || FoeLack > MyLack)) return Goal.Deny;
        return Goal.Fight;
    }
}
