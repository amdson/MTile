using Microsoft.Xna.Framework;

namespace MTile;

// Plain-data per-activation state for the action FSM — the action-side analogue of
// MovementVars. One instance lives on each PlayerCharacter and is passed by ref into
// the current action state's lifecycle methods (Enter/Update/Exit/CheckConditions),
// and by `in` into the read-only hooks (ApplyMovementModifiers/ApplyActionForces/Draw).
// Only the active action's fields are meaningful at any moment; a transition
// reinitializes the incoming action's slice in its Enter.
//
// This is the snapshot unit for actions: a flat value type, so capture/restore is a
// struct copy (roadmap goal 4 / Plans/STATE_SNAPSHOT_PLAN.md). Reference-type
// per-activation state is deliberately NOT here:
//   • Render-only caches (Trail _trail/_tipTrail,
//     BlockEruptionAction._simResult) — cosmetic, self-heal as play resumes.
// (BlockEruptionAction used to keep a SmoothPen + List<PathSample> here for exactly this
// reason; both are gone — its gesture is now the two Vector2s below.)
//
// Fields are reused across states where the meaning matches (TimeInState, HitId,
// IsGrounded, ChargeTime), since actions are mutually exclusive in time.
public struct ActionVars
{
    public float   TimeInState;       // Recovery, Slash*, Stab, Pulse, EnergyBall, Grenade, BlockPaint
    public int     FrameInState;      // 1-based unfrozen action frame count (incremented in Update; drives exact FrameData windows)
    public bool    Charging;          // Recovery — LMB wind-up hold live (the merged ReadyAction role)
    public float   ChargeTime;        // LobbedArea
    public bool    IsGrounded;        // Ready, Stab, Pulse
    public int     Facing;            // Ready
    public int     HitId;             // Slash*, Stab, Pulse
    public bool    AttackConnected;   // Slash* — latched true once the HitId connects with an
                                      // entity (read from CombatSystem.PeekHits), so combo
                                      // openers can gate their follow-up on a hit (Phase 3).

    public Vector2 AttackDir;          // Slash* (incl. GuardRetaliate)

    public Vector2 StabDir;           // Stab / AirWhipKick (aim)
    public float   InitialStabAngle;  // Stab
    public float   Boost;             // Stab (air-dive multiplier on damage + block box size)
    public float   StabCharge;        // Recovery → Stab/Burst handoff: charge fraction [0,1] stamped by
                                      // RecoveryAction.Exit when a wind-up hold ends. Consumed (zeroed)
                                      // by RecoveryAction.TakeCharge (every swipe strike + Burst), and only honored when StabChargeFrame is
                                      // at most 1 frame old — a buffered stab firing seconds later must
                                      // not inherit a charge from a hold that resolved into something else.
    public int     StabChargeFrame;   // frame StabCharge was stamped (the freshness gate above)
    public float   ChargeBoost;       // Stab / AirWhipKick / AirHammer — damage multiplier resolved from StabCharge at Enter;
                                      // Burst — the raw charge fraction [0,1] (knockback/reach lerp)
    public bool    PerfectCharge;     // Stab / AirWhipKick / AirHammer — released inside the sweet spot (the
                                      // flash); latched at Enter by RecoveryAction.TakeChargeDamageBoost
    public float   TipExt;            // Stab — live tip extension; drives the per-frame
                                      // hitbox lengths (sim) AND the glow tip (render)

    public Vector2 OriginCell;        // BlockPlace (last placed cell)

                                      // (sim state: it drives hitbox placement).

    public Vector2 CursorAtPress;     // LobbedArea

    // BlockGrabAction. The grab's mechanics — peel group, pull contest, carried orb —
    // live on a PullPointEntity the action spawns on the press and drives while the
    // button is held (Plans/BLOCK_THROW_PLAN.md §4.3). The action keeps only the id
    // (never the object: a rollback restore replaces it) plus a read-only summary
    // mirrored back each frame for the movement modifiers and the tests.
    public EntityId PullPointId;
    public Vector2  SwipeVel;     // EMA of cursor world velocity — the point's hand-off velocity
    public Vector2  PrevCursor;   // last frame's cursor: MouseGesturePosition for the grabs' EMA, MouseWorldPosition elsewhere
    public bool     OrbHeld;      // mirror: a ball is in hand (tracking a driven point)
    public float    OrbMass;      // mirror: live clod mass (blocks × PeelWeight) for carry slowdown
    public int      PeelCount;    // mirror: live group size
    public float    PeelStrain;   // mirror: spring load / hardest pull, 0..1
    // The misclick hand-over (GrabAction.CheckConditions -> BlockGrabAction): the frame a grab
    // that had nobody to catch gave its press to the block under the cursor, and whether this
    // block grab started that way (it then owes the grab's whiff lag if it takes nothing).
    public int      GrabMissFrame;
    public bool     FromGrabMiss;
    // (BallPos below doubles as the mirror of the held ball's position, for the animator.)

    // BlockPaintAction — the mass ball. Seeded at the cursor on RMB down, then
    // critically-damped toward it each frame, leaking mass into the cell beneath it.
    // Two plain Vector2s, so the whole painter snapshots as part of the struct copy.
    public Vector2 BallPos;
    public Vector2 BallVel;
    // BlockPaintAction — which half of the plain-RMB gesture this hold is. Latched at the
    // PRESS (cursor in solid = charge, in open air = paint) rather than re-evaluated per
    // frame, because the painter fills the cell under its own cursor: a per-frame
    // "is the cursor in solid" test flips to charging the instant the first tile
    // finalizes, so a stroke could only ever place one block. See BlockPaintAction.Update.
    public bool    ChargeGesture;
    // BlockPaintAction — where a charged release can launch from (TryLaunch). ChargeOrigin:
    // where the ball last sat slow in the ground. LaunchCell: center of the last cell on the
    // ball's path since then that a wave could start from, valid while HasLaunchCell.
    public Vector2 ChargeOrigin;
    public Vector2 LaunchCell;
    public bool    HasLaunchCell;
    // BlockPaintAction spike mode (todo.txt #7): the hold started with Spike selected, so
    // the stroke paints spike tiles and the eruption is a crystal wave. Latched at the
    // press; switching material ends the hold.
    public bool     SpikeMode;
    // Per-gesture wave id for crystal shards spawned alongside manual RMB / Shift+RMB
    // spike placements (BlockPaintAction / BlockPlaceAction). Lazily minted on first spike.
    public EntityId SpikeWaveId;
    // BlockPlaceAction seed mode (Plans/PLANT_SEEDS_PLAN.md §3): the hold started on the
    // seed bar, so it plants instead of placing blocks. Latched at the press; swapping bars
    // ends the hold. SeedArmed: this hold began on an RMB press edge on the ground, on a site
    // legal from a crouch, and has neither completed nor been cancelled. Its target is
    // OriginCell (cell indices, latched at the press). SeedStarted: the crouch has landed and
    // the channel is counting; SeedChannelFrames counts the crouched frames so far (plants at
    // PlantTuning.SeedChannelFrames). One planting per hold.
    public bool    SeedMode;
    public bool    SeedArmed;
    public bool    SeedStarted;
    public int     SeedChannelFrames;

    public Vector2 GrabDir;           // GrabAction — hold focus / throw direction
    public Vector2 GuardDir;          // Guard — unit aim (body → cursor), tracked every frame;
                                      // mirrors CombatState.GuardDir for the shield telegraph
    public float   GuardAirTime;      // Guard — continuous airborne seconds in FallingState;
                                      // lets the stance survive stepping down ledges before dropping
    // GrabAction — the one body this grab has hold of. A grab is a pair of hands, not
    // an area effect, so the action latches a single victim and stamps it on its force
    // field (ForceField.Only); everyone else the field's region covers is ignored.
    // EntityId.None while the grab is whiffing — it re-latches each frame until it
    // catches someone, so walking into a live hold still gets you grabbed. Only the id
    // is kept, never the object, for the same reason PullPointId is (rollback restore
    // replaces the instance).
    public EntityId GrabVictim;
    // The hold ended because the victim was SLAMMED into terrain (GrabAction): the hand-off
    // keeps the victim's bounce instead of re-driving them at the swipe velocity.
    public bool     SlamReleased;

    // AbsorbAction (the heal). AbsorbLo/Hi: the blocks the ring has taken, one bit per cell of an
    // 11x11 square about AbsorbOrigin. AbsorbFill: what those blocks are worth, 0..1 of a full heal.
    // AbsorbProgress: how close the gulp is, 0..1 (runs ahead of Fill once the blocks in reach
    // have run out). AbsorbWork: seconds banked on AbsorbNext, the block being taken now (cell
    // index, -1 = none; NextFrac 0..1 of it done). AbsorbRing: distance of the farthest taken
    // block, px. AbsorbGulped: paid out, the rest is the blocks flying in (AbsorbGulpTime).
    public int     AbsorbStartFrame;
    public Vector2 AbsorbOrigin;
    public ulong   AbsorbLo;
    public ulong   AbsorbHi;
    public float   AbsorbFill;
    public float   AbsorbWork;
    public int     AbsorbNext;
    public float   AbsorbNextFrac;
    public float   AbsorbRing;
    public float   AbsorbProgress;
    public bool    AbsorbGulped;
    public float   AbsorbGulpTime;

    // TntSummonAction (RMB -> LMB in open air): creation/charge -> release phase tracking.
    // Flat value types so rollback snapshots copy them verbatim.
    public bool     TntReleased;     // false = materializing/charging in hands, true = release heave
    public bool     TntSpawned;      // true once the live TntExplosive has detached into the world
    public bool     TntLmbDown;      // tracks originating LMB hold so its release intent is consumed
    public float    TntReleaseTime;  // elapsed seconds inside the release animation phase
}

// (PeelMember / PeelMemberBuffer lived here while the peel group rode ActionVars; they
// moved to Sim/ECS/Components/PeelGroupComp.cs with the group's move onto the
// PullPointEntity.)
//
// (EruptionGestureState lived here — a deep-copyable capture of BlockEruptionAction's
// SmoothPen + List<PathSample>, the last per-activation action state that couldn't ride
// in the flat struct above. It went away with the one-shot eruption planners: the
// gesture is now just BallPos/BallVel, and the released ball is a world entity, so
// there is no reference-type action state left to special-case.)
