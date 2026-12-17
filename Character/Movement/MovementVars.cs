using Microsoft.Xna.Framework;

namespace MTile;

// Two-phase progression for CoveredJumpState. Lifted to namespace scope (was a
// private nested enum) so it can live in MovementVars — the snapshot blob.
public enum CoveredJumpPhase { SlidingOut, Jumping }

// Which launch WaterJumpState picked at Enter (SwimmingState.cs).
public enum WaterJumpKind { FloorPush, DoubleJump, SurfaceHop }

// Plain-data per-activation state for the movement FSM. One instance lives on each
// PlayerCharacter and is passed by ref into the current movement state's lifecycle
// methods (Enter/Update/Exit/CheckConditions). Only the active state's fields are
// meaningful at any moment; a transition reinitializes the incoming state's slice.
//
// This is the snapshot unit for movement: a flat value type, so capture/restore is
// a struct copy (roadmap goal 4 / Plans/STATE_SNAPSHOT_PLAN.md). Soft constraints
// are NOT here — they ride in the body's BodyState and the states re-take them by
// tag (see PhysicsContact.Owner); only scalars live in this struct. It's the superset of every movement
// state's mutable fields; fields are reused across states where the meaning matches
// (TimeInState, JumpReleased, SlideSpeed/SlideTime), since states are mutually
// exclusive in time.
public struct MovementVars
{
    public float TimeInState;       // Jumping, RunningJump, WallJumping, DoubleJumping, LedgeGrab, LedgePull
    public int   EntryFrame;        // LedgeGrab: frame of Enter (is the grabbing Up press still held?)
    public bool  JumpReleased;      // Jumping, RunningJump, WallJumping, DoubleJumping, CoveredJump
    public float SlideSpeed;        // CoveredJump, Dropdown
    public float SlideTime;         // CoveredJump, Dropdown
    public int   OpenDir;           // CoveredJump
    public int   DropDir;           // Dropdown
    public Vector2 DashDir;         // Dash: unit direction (body → cursor), locked at Enter
    public Vector2 DropCorner;      // Dropdown: the drop edge (edgeX, platformTopY) from
                                    // TryPickDropDir — handed to LedgeGrab on a late-release
                                    // chain (the corner checkers can't see a foot-level
                                    // corner from the mid-slide pose)
    public float JumpHoldTime;      // CoveredJump (phase 2)
    public float EntrySpeed;        // Parkour
    public bool  ExitingAirborne;   // Dropdown
    public CoveredJumpPhase CoveredPhase;  // CoveredJump
    public WaterJumpKind WaterJumpKind;    // WaterJump: the launch picked at Enter
    public bool  ZTrunkJumpVertical;       // ZTrunkJump: jump-climb (true) or sideways kick
    public Vector2 CarryVelocity;   // TerrainCarried: current ride target (live push, else the
                                    //   lead-weighted nearby-mass motion)
    public float   CarryHoldX;      // TerrainCarried: evidence grace keeping the state alive
                                    //   across momentary query gaps
    public Vector2 JumpCarrySource; // TerrainCarried → Jump handoff: the ride's flow velocity
                                    //   at exit, so a jump launches in the carrier's frame even
                                    //   with no live contact (the rider floats off the crest)
    public int     JumpCarryFrame;  // frame the handoff was written; consumed within a few
    public Vector2 MantleCorner;    // Mantle: the step lip being climbed (from the corridor probe)
    public float MantleTargetY;     // Mantle: body-center Y to deliver into the landing gate
    public float MantleEntryY;      // Mantle: body-center Y at entry (for AnimationProgress)
    public int   JumpHoldFrames;    // The jump channel (§11): frames of push left (0 = no
                                    // channel). Created by JumpingState.Enter, zeroed on
                                    // release; rollback state.
    public float JumpSourceVy;      // The jump channel: the launch surface's vertical
                                    // velocity — its top speed is relative to it
    public Vector2 RefEntry;        // LedgePull, Dropdown: the clip's entry anchor (set at Enter)
    public Vector2 RefGate;         // LedgePull, Dropdown: the clip's gate anchor (set at Enter)
}
