namespace MTile;

// ============================================================================
// FRAME DATA — every attack's startup, active window, length and end-lag, in one
// place. Authored in frames at 60 Hz (F = 60); each value is a const in SECONDS,
// so the sim stays rate-independent (tests step at other dts) and the classes
// below read e.g. FrameData.StabAction.Startup.
//
//   Total    the action's own length (it exits when TimeInState reaches this)
//   Startup  first frame the hitbox exists
//   Active   how long the hitbox stays out
//   EndLag   the recovery stamped on exit — no new action until it runs out
//            (movement is never slowed by it)
//   Evict    end-lag charged instead when the move is cancelled during the wind-up
//
// Decimal frames are values that were authored in seconds (0.18 s = 10.8f), kept
// as they were — each still lands on the same frame; round them only as a
// deliberate retime.
// ============================================================================
public static class FrameData
{
    private const float F = 60f;

    // ── Ground slash combo (S1 → S2 → S3). S1/S2 quote S3's tail: it's only paid
    //    when the chain is dropped, the next step ignores the countdown.
    //    EndLag is the WHIFF tail; HitEndLag is stamped instead when the swing connected
    //    (todo J, 2026-11-05): landing is rewarded, whiffing is the cost. S3's startup is
    //    7 so the string stays a true combo (S2's full hitstun ends the frame S3 lands).
    public static class GroundSlash1  { public const float Total = 12   / F, Startup =  5   / F, Active = 3    / F, EndLag = 36   / F, HitEndLag = 18 / F; }
    public static class GroundSlash2  { public const float Total = 10.8f/ F, Startup =  4   / F, Active = 3    / F, EndLag = 47   / F, HitEndLag = 23 / F; }   // +30% over S1 (2026-11-06): stopping or being blocked at S2 costs more; S3 ignores it
    public static class GroundSlash3  { public const float Total = 16.2f/ F, Startup =  7   / F, Active = 4    / F, EndLag = 36   / F, HitEndLag = 18 / F; }
    public static class CrouchSlash   { public const float Total = 13.8f/ F, Startup =  7   / F, Active = 3    / F, EndLag = 16   / F, HitEndLag = 10 / F; }

    // ── Air slashes (AS1 → AS2; AS1 quotes AS2's tail, as above).
    public static class AirSlash1     { public const float Total = 12   / F, Startup =  6   / F, Active = 3    / F, EndLag = 18f/ F, HitEndLag = 10 / F; }
    public static class AirSlash2     { public const float Total = 13.8f/ F, Startup =  7   / F, Active = 4    / F, EndLag = 18f/ F, HitEndLag = 10 / F; }
    public static class AirTurnSlash  { public const float Total = 12   / F, Startup =  7   / F, Active = 3    / F, EndLag = 19   / F, HitEndLag = 10 / F; }
    public static class DownAirSlash  { public const float Total = 16.2f/ F, Startup = 10   / F, Active = 4    / F, EndLag = 18.8f/ F, HitEndLag = 10 / F; }
    // DashSlash (todo I): a space-creating poke. 8f startup (was 3 - a reaction tool), a
    // short tail on a connect, the full 33f tail + spent air dash on a whiff.
    public static class DashSlash     { public const float Total = 13   / F, Startup =  8   / F, Active = 4    / F, EndLag = 33   / F, HitEndLag = 12 / F; }

    // ── Counters / struggle. GrabbedSlash keeps SlashLikeAction's legacy window
    //    (20% → 70% of Total): the mash is its own rhythm.
    // GuardRetaliate: 8f startup since 2026-11-06 (was 4 - landed before anyone could see it;
    // it still punishes a parried S2, whose tail runs ~20f past the parry). Total keeps the
    // same 3.2f follow-through after the active window.
    public static class GuardRetaliateAction { public const float Total = 14.2f / F, Startup = 8 / F, Active = 3 / F, EndLag = 7.8f / F; }
    public static class GrabbedSlash         { public const float Total =  9.6f / F,                                 EndLag = 9    / F; }

    // ── Heavy strikes: armored through the wind-up, cheap to cancel before the hitbox.
    public static class StabAction      { public const float Total = 36   / F, Startup = 10.8f/ F, Active = 7    / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class AirWhipKick     { public const float Total = 28.8f/ F, Startup =  6   / F, Active = 5    / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class AirHammerAction { public const float Total = 37.2f/ F, Startup = 15   / F, Active = 4    / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class PulseAction     { public const float Total = 42   / F, Startup = 12   / F, Active = 18   / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class BurstAction     { public const float Total = 25.2f/ F, Startup =  6   / F, Active = 7.98f/ F, EndLag = 18 / F; }

    // ── Terrain / charged moves. Here Startup is the minimum charge before it can
    //    fire and Active the longest it can run; Total is player-driven.
    public static class LobbedAreaAction { public const float Startup = 24 / F,                             EndLag = 12    / F; }   // min charge to throw
    public static class BlockGrabAction  { public const float                    Active = 36 / F,           EndLag = 12    / F; }   // wait for a drag / tether
    // Startup: committed but holding nothing — the wind-up (6f since 2026-11-05, todo F:
    // a grab has to catch a victim coming out of something; 20 never could). Active: the
    // longest hold before the auto-throw. EndLag: the recovery the throw / whiff clips
    // play over (GrabAction.Throw / GrabAction.Whiff). A grab never latches a victim who
    // is launched, stunned or in hitstun (Hurtbox.Helpless) - that is the anti-regrab.
    public static class GrabAction       { public const float Startup =  6 / F,  Active = 120 / F,                EndLag = 18 / F; }   // 6f: Smash's grab (todo F); was 20. Hold 72 -> 120f (2 s) 2026-11-10
}
