using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// What the fight needs right now, decided from the things both players can read off the HUD
// and the map: the two health bars (the pale part is a heal in progress), the distance,
// and who is standing where. ParagonBot's maneuvers still do the fighting; the plan says how
// close to stand, which kinds of move to favour, and which to leave alone.
//
// Healing (AbsorbAction) is two seconds crouched on the spot, and any HP lost starts it over.
//   theirs: a clock. If I can be there first, everything else waits (Goal.Deny). If I can not,
//           they are busy, which is my chance to heal too.
//   mine:   worth doing whenever they happen to be far enough off (ParagonHeal). Goal.Heal, backing
//           off and putting a wall up to get there, is switched off (GetawayOn).
internal sealed class ParagonPlan(ApexSense sense)
{
    public enum Goal { Fight, Heal, Deny, Siege }

    // Ablation switches (ParagonBot.Set).
    public bool HealOn = true, DenyOn = true, SiegeOn = true, FinishOn = true;
    // Off: breaking off to make room for a heal gave up more than the heals paid back. Against a
    // Paragon that never heals: 43% of the points with it, 56% without (60 bouts each, 2026-12-22).
    public bool GetawayOn = false;

    // Tuning.
    public float MinLack = 0.9f;     // HP missing before a heal is worth two seconds
    public float Margin = 0.5f;      // HP more hurt than them before I break off to heal
    public float ClearGap = 85f;     // px between us before I can turn away
    public float KeepGap = 62f;      // closer than this the getaway has failed
    public float HealPocket = 200f;  // px to back off to
    public int   GetawayFrames = 150;// a getaway they keep up with is given up after this long...
    public int   GetawayRest = 300;  // ...and not tried again for this long
    public float Lead = 1.2f;        // s before they can touch me that a heal needs to start; the shield covers the rest
    public float DesperateLead = 0.7f, DesperateHp = 1.2f;   // nearly dead: start on less

    public Goal Now { get; private set; }
    public float MyLack, FoeLack;       // HP missing on each side
    public float FoeLeft;               // seconds until their heal lands (infinite when none is on its way)
    public float FoeArrival;            // seconds until they could be on me
    public bool  Urgent;                // Deny: they are healing and I can be there first
    public int[] Frames = new int[4];   // frames spent on each goal

    private const float T = Chunk.TileSize;
    private const float RunSpeed = 100f;   // px/s over open ground, walking and dashing mixed
    private int _since, _above, _rest;

    public bool FoeHealing => FoeLeft < float.PositiveInfinity;
    public bool HealTime   => HealOn && MyLack >= MinLack && !Urgent;
    public bool Safe(BotView v) => FoeArrival >= (v.MyHealth <= DesperateHp ? DesperateLead : Lead);

    // Seconds for either of us to close `gap` to slash range.
    private static float Closing(float gap) => MathF.Max(0f, gap - 52f) / RunSpeed;

    public void Update(BotView v, float gap)
    {
        // Health bars are read live, like HP everywhere else in the roster: they are on the HUD.
        MyLack  = v.Self.MaxHealth - v.MyHealth;
        FoeLack = v.Target.MaxHealth - v.TargetHealth;
        FoeLeft = v.Target.HealSecondsLeft;

        float reach = Closing(gap);
        Urgent = DenyOn && FoeHealing && reach < FoeLeft;

        FoeArrival = reach;
        if (sense.TargetOffStage)      FoeArrival += 1.5f;
        if (!v.LineOfSight())          FoeArrival += 0.8f;    // a wall to climb or break
        if (sense.TargetHelpless)      FoeArrival += 0.3f;
        if (FoeHealing && !Urgent)     FoeArrival += FoeLeft;

        bool above = v.Dy < -5.5f * T && sense.TargetGrounded && !sense.TargetOffStage;
        _above = above ? _above + 1 : 0;
        if (_rest > 0) _rest--;

        var goal = Pick(v, gap);
        _since = goal == Now ? _since + 1 : 0;
        if (Now == Goal.Heal && goal == Goal.Heal && _since > GetawayFrames) { _rest = GetawayRest; goal = Goal.Fight; _since = 0; }
        Now = goal;
        Frames[(int)goal]++;
    }

    private Goal Pick(BotView v, float gap)
    {
        if (Urgent) return Goal.Deny;
        if (SiegeOn && _above > 25) return Goal.Siege;

        // Getting away is worth it when I am the one who needs the pause, and there is somewhere
        // to go: distance already, or ground behind me.
        if (GetawayOn && HealTime && _rest == 0)
        {
            bool behind = MyLack > FoeLack + (Now == Goal.Heal ? Margin - 0.4f : Margin);
            bool clear  = gap > (Now == Goal.Heal ? KeepGap : ClearGap) || sense.TargetOffStage || sense.TargetHelpless;
            bool room   = sense.MyBack > 7f * T && !sense.WallBehind(v);
            if (behind && clear && (room || Safe(v))) return Goal.Heal;
        }
        return Goal.Fight;
    }
}
