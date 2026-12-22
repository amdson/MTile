using System;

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

    // ── Ground slash combo (S1 → S2 → S3). One fixed EndLag per move (classic fighter /
    //    Smash model — no hit-confirm recovery discount, so hit/block/whiff share one rhythm
    //    and misspaced shield hits stay grabbable on ~250 ms human reaction). Next combo
    //    step still ignores the recovery countdown via EntryFromAnyRecoveryIndex.
    //    2f startup on every ground and air slash (trial, 2026-12-21; was 4-7f, down-air 10f):
    //    Total dropped by the same amount, so the follow-through and EndLag are unchanged.
    public static class GroundSlash1  { public const float Total =  9   / F, Startup =  2   / F, Active = 3    / F, EndLag = 20   / F; }
    public static class GroundSlash2  { public const float Total =  8.8f/ F, Startup =  2   / F, Active = 3    / F, EndLag = 26   / F; }   // +30% over S1: stopping or getting blocked at S2 costs more; S3 ignores it
    public static class GroundSlash3  { public const float Total = 11.2f/ F, Startup =  2   / F, Active = 4    / F, EndLag = 24   / F; }
    public static class CrouchSlash   { public const float Total =  8.8f/ F, Startup =  2   / F, Active = 3    / F, EndLag = 16   / F; }

    // ── Air slashes (AS1 → AS2; AS1's tail is skipped when chaining into AS2).
    public static class AirSlash1     { public const float Total =  8   / F, Startup =  2   / F, Active = 3    / F, EndLag = 14   / F; }
    public static class AirSlash2     { public const float Total =  8.8f/ F, Startup =  2   / F, Active = 4    / F, EndLag = 16   / F; }
    public static class AirTurnSlash  { public const float Total =  7   / F, Startup =  2   / F, Active = 3    / F, EndLag = 16   / F; }
    public static class DownAirSlash  { public const float Total =  8.2f/ F, Startup =  2   / F, Active = 4    / F, EndLag = 16   / F; }
    // DashSlash (todo I): space-creating poke with 8f startup and one consistent 22f tail.
    public static class DashSlash     { public const float Total = 13   / F, Startup =  8   / F, Active = 4    / F, EndLag = 22   / F; }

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
    // Swipe strikes (SwipeActions.cs): the stab gesture aimed straight up (UpSwipe, ground or air)
    // or behind on the ground (BackSwipe). Stab-length overall; the hit is the snap at the END
    // of the push, so startup runs a beat past the stab's and the window is a short burst.
    public static class UpSwipeAction   { public const float Total = 36   / F, Startup = 12   / F, Active = 4    / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class BackSwipeAction { public const float Total = 36   / F, Startup = 13   / F, Active = 4    / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class PulseAction     { public const float Total = 42   / F, Startup = 12   / F, Active = 18   / F, EndLag = 24 / F, Evict = 6 / F; }
    public static class BurstAction     { public const float Total = 25.2f/ F, Startup =  6   / F, Active = 7.98f/ F, EndLag = 18 / F; }

    // ── Terrain / charged moves. Here Startup is the minimum charge before it can
    //    fire and Active the longest it can run; Total is player-driven.
    public static class LobbedAreaAction { public const float Startup = 24 / F,                             EndLag = 12    / F; }   // min charge to throw
    public static class BlockGrabAction  { public const float                    Active = 36 / F,           EndLag = 12    / F; }   // wait for a drag / tether
    // Startup: committed but holding nothing — the wind-up (6f since 2026-11-05, todo F:
    // a grab has to catch a victim coming out of something; 20 never could). LatchWindow:
    // how long the grab's active latch box stays open before whiffing (so an empty grab
    // can't be held open indefinitely). Active: the longest hold once a victim is latched
    // before the auto-throw. EndLag: the recovery the throw / whiff clips play over
    // (GrabAction.Throw / GrabAction.Whiff). A grab never latches a victim who is launched,
    // stunned or in hitstun (Hurtbox.Helpless) - that is the anti-regrab.
    public static class GrabAction       { public const float Startup =  6 / F,  LatchWindow = 6 / F, Active = 120 / F, EndLag = 18 / F; }   // 6f startup + 6f active latch window; 2s hold once latched

    // ── Charged TNT explosive (RMB -> LMB in open air):
    //    Startup = min creation frames before release can begin (anti-spam);
    //    Active  = total hold cap (auto-releases at full charge);
    //    Release = dedicated toss/heave follow-through animation (spawns live TNT at ReleaseSpawn);
    //    EndLag  = post-release recovery countdown.
    public static class TntSummonAction  { public const float Startup =  8 / F, Active = 60 / F, Release = 10 / F, ReleaseSpawn = 3 / F, EndLag = 8 / F; }

    // Convert an authored FrameData duration (seconds) to an exact whole-frame count
    // at the active timestep `dt` (matching FrameData's 60 Hz frame authoring:
    // ceil(seconds / dt - 1e-3), minimum 1 when seconds > 0).
    public static int Frames(float seconds, float dt)
        => seconds <= 0f ? 0 : Math.Max(1, (int)MathF.Ceiling(seconds / dt - 1e-3f));

    // True on the exact `Active` frames starting at `Startup`: half-open [S, S + A)
    // over the 1-based unfrozen action frame index `frameInState`. Eliminates float
    // accumulation rounding that gave inclusive `<=` comparisons +1 active frame.
    public static bool IsInWindow(int frameInState, float startupSeconds, float activeSeconds, float dt)
    {
        int start  = Frames(startupSeconds, dt);
        int active = Frames(activeSeconds,  dt);
        return frameInState >= start && frameInState < start + active;
    }

    // True on the final active frame of a window (e.g. sticky stab release).
    public static bool IsLastWindowFrame(int frameInState, float startupSeconds, float activeSeconds, float dt)
    {
        int start  = Frames(startupSeconds, dt);
        int active = Frames(activeSeconds,  dt);
        return frameInState == start + active - 1;
    }
}
