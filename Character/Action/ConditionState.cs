using Microsoft.Xna.Framework;

namespace MTile;

// Bundle of combat-condition flags that compose moves. Each flag has an associated
// expire frame; Tick() unsets stale flags so combo windows close cleanly.
//
// Conventions:
//   * The exit of an attack sets the next-stage flag (Slash2Ready, etc.) + the
//     RecoveryActive flag.
//   * The Enter of the chained attack clears the gating flag (Slash2Ready→false)
//     and the RecoveryActive flag (combo move preempts recovery).
//   * Tick is called once per frame at the start of PlayerCharacter.Update so the
//     action FSM sees a consistent snapshot.
public class ConditionState
{
    public bool Slash2Ready;     public int Slash2ExpireFrame;
    public bool Slash3Ready;     public int Slash3ExpireFrame;
    public bool AirSlash2Ready;  public int AirSlash2ExpireFrame;
    // The gap between combo swings: the next combo step may not start before this
    // frame (SlashLikeAction.OpenComboGap). A plain frame, no flag — it only ever
    // gates, and a stale value in the past gates nothing.
    public int ComboGapExpireFrame;
    // RecoveryActive + its expire frame double as the recovery COUNTDOWN: the
    // frames remaining (expire − now) are the "recovery index" entrants gate on
    // via EnvironmentContext.RecoveryIndex(). (The old GuardWindow flag is gone —
    // guard's late-recovery entry is its MaxEntrySeconds index gate now.)
    public bool RecoveryActive;  public int RecoveryExpireFrame;
    // Until this frame a parried attacker's combo is dropped: the next step may not skip the
    // countdown (ActionState.EntryOk). A plain frame, no flag, like ComboGapExpireFrame.
    public int ParriedExpireFrame;
    // No new block grab before this frame: the wait after a thrown clod
    // (MovementConfig.GrabRepeatSeconds). A plain frame, no flag, like the two above.
    // ThrownClodHitId is the clod it was started by, whose landed hit ends it early.
    public int BlockGrabReadyFrame;
    public int ThrownClodHitId;

    public void Tick(int currentFrame)
    {
        if (Slash2Ready    && currentFrame >= Slash2ExpireFrame)    Slash2Ready    = false;
        if (Slash3Ready    && currentFrame >= Slash3ExpireFrame)    Slash3Ready    = false;
        if (AirSlash2Ready && currentFrame >= AirSlash2ExpireFrame) AirSlash2Ready = false;
        if (RecoveryActive && currentFrame >= RecoveryExpireFrame)  RecoveryActive = false;
    }

    // Helper for the common "set flag, schedule expiry" pattern used by every attack's Exit.
    public static void SetFor(ref bool flag, ref int expire, int durationFrames, int currentFrame)
    {
        flag = true;
        expire = currentFrame + durationFrames;
    }

    // The recovery stamp. Unlike SetFor it keeps the LATER of the pending and the new
    // expiry: no move can cut a tail already owed short (a parry counter used to
    // overwrite a finisher's 36f with its own 8f). A combo step that is meant to wipe
    // the countdown clears RecoveryActive in its Enter (OnEnterClearFlags) first, so
    // its own Exit stamps fresh.
    public void StampRecovery(int durationFrames, int currentFrame)
    {
        int expire = currentFrame + durationFrames;
        if (!RecoveryActive || expire > RecoveryExpireFrame) RecoveryExpireFrame = expire;
        RecoveryActive = true;
    }

    // This player's attack was perfectly parried (PlayerCharacter.OnGuardStopped).
    public void StampParried(int durationFrames, int currentFrame)
    {
        StampRecovery(durationFrames, currentFrame);
        ParriedExpireFrame = System.Math.Max(ParriedExpireFrame, currentFrame + durationFrames);
    }

    // A clod left this player's hand (PlayerCharacter.OnClodThrown).
    public void StampClodThrown(int hitId, int waitFrames, int currentFrame)
    {
        BlockGrabReadyFrame = currentFrame + waitFrames;
        ThrownClodHitId     = hitId;
    }

    // ...and it hit somebody: the next one may start at once.
    public void EndClodWait(int currentFrame)
    {
        BlockGrabReadyFrame = System.Math.Min(BlockGrabReadyFrame, currentFrame);
        ThrownClodHitId     = 0;
    }

    public void StampRecoveryForSeconds(float seconds, int currentFrame, float dt)
        => StampRecovery(SimFrames.FromSeconds(seconds, dt), currentFrame);

    // Hitstop is frame-neutral (CombatState.ApplyHitstop): while this player's action
    // clock is frozen, every live window here moves out by the same frames so the
    // freeze changes nothing about who is actionable first.
    public void ShiftExpiries(int frames)
    {
        if (frames <= 0) return;
        if (Slash2Ready)    Slash2ExpireFrame    += frames;
        if (Slash3Ready)    Slash3ExpireFrame    += frames;
        if (AirSlash2Ready) AirSlash2ExpireFrame += frames;
        if (RecoveryActive) RecoveryExpireFrame  += frames;
        ComboGapExpireFrame += frames;
        ParriedExpireFrame  += frames;
        BlockGrabReadyFrame += frames;
    }

    // Seconds-authored variant — durations are tuned in real time and converted at
    // the caller's actual step rate, so combo windows / recovery feel identical at
    // 60 fps (Simulation.FixedDt) and in headless tests stepping a different dt.
    public static void SetForSeconds(ref bool flag, ref int expire, float seconds, int currentFrame, float dt)
        => SetFor(ref flag, ref expire, SimFrames.FromSeconds(seconds, dt), currentFrame);

    private static readonly ConditionState CleanInstance = new();

    // Clear all combo / recovery flags on respawn so a new life starts neutral.
    public void Reset() => CopyFrom(CleanInstance);

    // Snapshot/restore (roadmap goal 4 §E). All fields are value types, so a clone is
    // a flat field-copy into a fresh instance — no aliasing back into the live state.
    public ConditionState Clone() => (ConditionState)MemberwiseClone();

    public void CopyFrom(ConditionState o)
    {
        Slash2Ready = o.Slash2Ready; Slash2ExpireFrame = o.Slash2ExpireFrame;
        Slash3Ready = o.Slash3Ready; Slash3ExpireFrame = o.Slash3ExpireFrame;
        AirSlash2Ready = o.AirSlash2Ready; AirSlash2ExpireFrame = o.AirSlash2ExpireFrame;
        ComboGapExpireFrame = o.ComboGapExpireFrame;
        ParriedExpireFrame = o.ParriedExpireFrame;
        BlockGrabReadyFrame = o.BlockGrabReadyFrame; ThrownClodHitId = o.ThrownClodHitId;
        RecoveryActive = o.RecoveryActive; RecoveryExpireFrame = o.RecoveryExpireFrame;
    }
}
