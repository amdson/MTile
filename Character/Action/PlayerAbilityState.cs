using Microsoft.Xna.Framework;

namespace MTile;

public class PlayerAbilityState
{
    public float TimeInState;
    public bool HasDoubleJumped;
    // DashState spent this airtime. Refreshed by PlayerCharacter.Update on ground /
    // wall slide / ledge hang.
    public bool HasDashed;
    // Water cooldowns, as the frame each becomes ready again. WaterJumpState's double
    // jump stamps the first; a dash started in water stamps the second, and
    // PlayerCharacter.Update only refreshes HasDashed in water once it has passed.
    public int  WaterDoubleJumpReadyFrame;
    public int  WaterDashReadyFrame;
    // Trunk jump (ZClimbStates.cs): the frame the next one may fire (anti double trigger),
    // and the last frame spent in ZTrunkSlideState (a jump pressed just after letting go
    // still kicks off the trunk).
    public int  ZTrunkJumpReadyFrame;
    public int  ZTrunkSlideFrame = int.MinValue / 2;
    public bool JumpJustPressed;
    public bool UpJustPressed;
    public bool DownJustPressed;
    public bool IsLedgeGrabbing;
    public int  GrabWallDir;
    public Vector2 GrabbedCorner;
    // Resolved destination for the active ledge pull: the authored RefGate when
    // the preset clip is C-space clear, or the LatticePathPlanner fallback goal
    // when terrain obstructs the clip. Snapshot-covered so LedgePullState and
    // LedgeGrabState agree on completion across rollbacks.
    public Vector2 PullGoal;
    public bool    PullConstrained;
    // Dropdown → LedgeGrab chain offer (one frame): set by DropdownState.Exit when
    // Down is released with the slide committed (±1 = wall side of the lip to
    // grab, corner already in GrabbedCorner), 0 otherwise — Exit always rewrites
    // it so a stale offer can't survive. Consumed by LedgeGrabState.Enter.
    public int  DropChainDir;
    // The lip a climb (Mantle / Parkour / ArcJump) last gave up on without getting over, and
    // the direction it was held in (0 = none). The climb family will not bid on that lip
    // again until the direction is released or reversed (PlayerCharacter.Update clears it):
    // a move that just failed to deliver must not re-fire every frame on the same corner.
    public Vector2 FailedLip;
    public int     FailedLipDir;
    // Doorway handshake with StagePortal (Entities/StagePortal.cs). DoorwayFrames: an open
    // door sets it to StagePortal.DoorwayTtl every step this player's body centre is in its
    // opening; PlayerCharacter.Update counts it down first thing, so > 0 there means "in a
    // doorway as of last step" (EnterDoorAction's precondition). DoorEntered: set on
    // EnterDoorAction's last frame; the door the player stands in raises its travel request
    // in the same step and clears it (PlayerCharacter.Update clears a stale one).
    public int  DoorwayFrames;
    public bool DoorEntered;
    // This Down press has already paid out a heal (AbsorbAction): one per press. Cleared by
    // PlayerCharacter.Update when Down comes up.
    public bool AbsorbSpent;

    // -1 or +1. Last non-zero Intent.CurrentHorizontal; persisted across standstills
    // so a standstill slash still has a side to swing toward. Refreshed by
    // PlayerCharacter.Update each frame before the action FSM runs.
    public int  Facing = 1;
    // Consecutive non-hitstop frames spent in FallingState after passively stepping off
    // a GroundedForActions surface (0 while grounded, int.MaxValue before first landing
    // or after any intentional/forced airborne state: jump, dash, dropdown, wall/ledge,
    // tumble, swim, launch, hitstun/stun). Feeds grounded superarmor coyote grace.
    public int  PassiveAirFrames = int.MaxValue;
    // Combat condition flags — combo readiness, recovery, guard window. Lives here
    // so action states read/write through the same well-known struct, the same way
    // movement states use PlayerAbilityState for HasDoubleJumped etc.
    public ConditionState Condition = new();

    // Defensive combat state — hitstun / stun / hit-history. Sibling of Condition;
    // populated by PlayerCharacter.OnHit, read by jump preconditions etc.
    public CombatState Combat = new();

    // Block-placement economy (reservoir / working pool / eruption charge). Sibling of
    // Condition; read and spent by the placement actions.
    public BuildMeters Meters = new();

    // Snapshot/restore (roadmap goal 4 §E). Deep-copies the value fields plus the
    // two nested state objects, so the result is a standalone POCO with no aliasing.
    public PlayerAbilityState Clone()
    {
        var c = (PlayerAbilityState)MemberwiseClone();   // copies value fields
        c.Condition = Condition.Clone();
        c.Combat    = Combat.Clone();
        c.Meters    = Meters.Clone();
        return c;
    }

    // Apply a previously-cloned snapshot back onto the live instance in place (so
    // references held elsewhere — EnvironmentContext wiring — stay valid).
    public void CopyFrom(PlayerAbilityState o)
    {
        TimeInState     = o.TimeInState;
        HasDoubleJumped = o.HasDoubleJumped;
        HasDashed       = o.HasDashed;
        WaterDoubleJumpReadyFrame = o.WaterDoubleJumpReadyFrame;
        WaterDashReadyFrame       = o.WaterDashReadyFrame;
        ZTrunkJumpReadyFrame      = o.ZTrunkJumpReadyFrame;
        ZTrunkSlideFrame          = o.ZTrunkSlideFrame;
        JumpJustPressed = o.JumpJustPressed;
        UpJustPressed   = o.UpJustPressed;
        DownJustPressed = o.DownJustPressed;
        IsLedgeGrabbing = o.IsLedgeGrabbing;
        GrabWallDir     = o.GrabWallDir;
        GrabbedCorner   = o.GrabbedCorner;
        PullGoal        = o.PullGoal;
        PullConstrained = o.PullConstrained;
        DropChainDir    = o.DropChainDir;
        FailedLip       = o.FailedLip;
        FailedLipDir     = o.FailedLipDir;
        DoorwayFrames    = o.DoorwayFrames;
        DoorEntered      = o.DoorEntered;
        AbsorbSpent      = o.AbsorbSpent;
        Facing           = o.Facing;
        PassiveAirFrames = o.PassiveAirFrames;
        Condition.CopyFrom(o.Condition);
        Combat.CopyFrom(o.Combat);
        Meters.CopyFrom(o.Meters);
    }
}
