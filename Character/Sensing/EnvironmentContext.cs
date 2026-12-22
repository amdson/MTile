using System;
using Microsoft.Xna.Framework;

namespace MTile;

public class EnvironmentContext
{
    public PlayerInput Input;
    public Controller Controller;
    public Func<int, MovementState> PreviousState;
    public Func<int, ActionState>   PreviousAction;
    public ChunkMap Chunks;
    public HitboxWorld  Hitboxes;     // offensive — publishers (action FSM, AI) push hitboxes here
    public HurtboxWorld Hurtboxes;    // defensive — read-only for actions, populated each frame by IHittable.PublishHurtboxes
    public IEntitySpawner Spawner;    // ranged-attack actions call SpawnEntity to launch projectiles; null in headless tests
    // Owning player's faction. Stamped on every hitbox/projectile an action publishes
    // so attacks from different players resolve against each other (and stay self-
    // immune). Set by PlayerCharacter.Update from its own Faction each frame.
    public Faction Faction;
    // Owning player's team (PlayerCharacter.Team) — stamped on spawned entities so a
    // player's projectile is on the player's team.
    public int Team;
    // Owning entity's id. Stamped on every hitbox an action publishes (Hitbox.Source)
    // so a hit can be attributed back to its attacker. Set by PlayerCharacter.Update.
    public EntityId SelfId;
    // Deterministic HitId source for any hitbox an action publishes / projectile it
    // spawns. Set by PlayerCharacter.Update from its (sim-shared) allocator. Replaces
    // the old per-class static counters — see HitIdAllocator.
    public HitIdAllocator HitIds;
    // Player-selected block material, driven by this player's own input (1-4 keys).
    // Read by every action that deposits terrain. Carried here (rather than a static)
    // so each player's selection is independent and rollback-deterministic.
    public TileType ActiveBlockType;
    // Block picker key 5 selects the Spike material: the RMB gestures lay spike tiles
    // and the charged release launches the crystal wave instead of an avalanche.
    public bool SpikesSelected => ActiveBlockType == TileType.Spike;
    // The seed bar is up (F): the place gesture plants SelectedSeed instead of a block,
    // and plain RMB places (one seed per press) instead of painting. See
    // BlockPlaceAction's seed mode and SeedPlanting.TryPlant.
    public bool     SeedBarActive;
    public SeedKind SelectedSeed;
    // A crouch request that is NOT the Down key: RMB held on the seed bar, on the ground, on
    // a site legal from a crouch (PlayerCharacter.SeedCrouchRequested — a pure function of
    // this frame's input and sim state). Read ONLY by CrouchedState, so none of Down's other
    // meanings (dropdown off a ledge, fast-fall, ledge/wall drop, tumble DI) fire, and by
    // CrouchSlashAction, which declines a crouch held only by this request.
    public bool     SeedCrouch;
    // For AbsorbAction. Hurt: alive and below max HP. LastDamageFrame: the last frame HP was lost
    // to anything. Heal: HP the action asks for this frame, paid by PlayerCharacter.Update right
    // after the action runs.
    public bool     Hurt;
    public int      LastDamageFrame;
    public float    Heal;
    public IntentBuffer Intents;      // gesture-parsed action intents (Click, LongClick, Stab, PressEdge); action FSM reads + consumes
    public InputParser  InputParser;  // gesture parser; actions that claim an active LMB hold suppress its release intents
    public void ClaimActivePress()     => InputParser?.ClaimActivePress();
    public void ClaimBareActivePress() => InputParser?.ClaimBareActivePress();
    public bool ShiftPressIsHold       => InputParser?.ShiftPressIsHold(CurrentFrame, Dt) == true;
    public ConditionState Condition;  // combat condition flags (Slash2Ready, RecoveryActive, …) — lives on PlayerAbilityState
    public CombatState    Combat;     // defensive condition: hitstun, stun, last-hit data — gates jump preconditions etc.
    public CombatSystem   CombatSystem; // sim-shared hit resolver — actions read PeekRecoil(HitId) to apply Newton's-third-law back-impulse
    public int   CurrentFrame;        // monotonic frame counter for intent age + flag expiry
    public float Dt;
    // Frame-scoped force-field registry (COMBAT_FEEL_PLAN Phase 2) — actions publish
    // holding/push fields here, mirroring the Hitboxes lifecycle (cleared every frame
    // by the sim, re-broadcast by live states). Null in hosts that don't drive fields.
    public ForceFieldWorld ForceFields;
    // Jump-press buffer window in frames at THIS context's step rate. Jump states
    // pass this to Intents.Peek/Consume/Refresh so the real-time window
    // (IntentBuffer.JumpBufferSeconds) is rate-independent.
    public int JumpBufferFrames => SimFrames.FromSeconds(IntentBuffer.JumpBufferSeconds, Dt);
    // Up-gesture window (UpPress / UpHold) at this step rate.
    public int UpBufferFrames => SimFrames.FromSeconds(IntentBuffer.UpBufferSeconds, Dt);
    public int DashBufferFrames => SimFrames.FromSeconds(IntentBuffer.DashBufferSeconds, Dt);
    // The current Up hold's length in frames, counting this one (0 when up), and on
    // the frame Up comes up, the length of the hold that just ended (else 0) —
    // InputParser's, so states never re-derive holds from controller history.
    public int UpHeldFrames;
    public int UpReleasedHoldFrames;
    public PhysicsBody Body;
    // Owning player's mass — collision-mode attacks stamp Hitbox.StrikeMass from it
    // (PhysicsBody itself is massless). Set by PlayerCharacter.Update.
    public float Mass;
    public InputIntent Intent;
    // Full action registry, for RecoveryAction's eviction lookahead (it re-runs
    // candidate preconditions under a hypothetical future). Null in hand-built
    // test contexts — lookahead eviction simply disables there.
    public System.Collections.Generic.IReadOnlyList<ActionState> ActionRegistry;
    // Struct copy of the live activation's ActionVars, refreshed each frame by
    // PlayerCharacter.Update before action selection — lets precondition-side
    // logic (the lookahead → CommitProfile) read the incumbent's phase without
    // widening the CheckPreConditions signature.
    public ActionVars CurrentActionVars;
    // The LIVE incumbent action at scan time — unlike PreviousAction(0), which on
    // an exit frame still points at the action that just ended. RecoveryAction
    // keys its entry cases off this: a countdown handoff only happens from a
    // neutral incumbent, so a state that legitimately entered mid-countdown
    // (guard's MaxEntry window) isn't dragged back into the airlock while the
    // stamp is still ticking. Refreshed by PlayerCharacter.Update right before
    // the action scan; null in hand-built test contexts (treated as neutral).
    public ActionState CurrentAction;
    // This frame's movement state (selection runs before the action FSM), for actions
    // that ask GroundedForActions. Set by PlayerCharacter.Update.
    public MovementState CurrentMovement;

    // "Am I on the ground?" as attacks see it: the active movement state is the single
    // source of truth once movement selection has run (Standing, Crouched, Climb maneuvers,
    // and StairClimb declare GroundedForActions => true; airborne states declare false), so
    // the checks maintaining walking/crouching state can never disagree with action pre-checks.
    // Falls back to the floor probes only in hand-built test contexts with no CurrentMovement.
    public bool GroundedForActions
        => CurrentMovement != null
            ? CurrentMovement.GroundedForActions
            : (Legs || TryGetGround(out _));

    // Consecutive non-hitstop frames in FallingState since passively stepping off a
    // GroundedForActions surface (0 while grounded, int.MaxValue before first landing or
    // after any active/forced airborne transition). Refreshed by PlayerCharacter.Update
    // right after movement selection; defaults to int.MaxValue so hand-built contexts
    // never spuriously claim coyote grace.
    public int PassiveAirFrames = int.MaxValue;

    // Grounded check with passive step-off coyote grace: true while GroundedForActions, or
    // within `coyoteSeconds` of passively walking off a lip into FallingState (never true
    // after jumps, dashes, dropdowns, wall/ledge states, or hitstun/launch).
    public bool GroundedWithPassiveCoyote(float coyoteSeconds)
        => GroundedForActions
        || (coyoteSeconds > 0f && PassiveAirFrames <= SimFrames.FromSeconds(coyoteSeconds, Dt));
    // Lookahead overlay: while RecoveryAction probes a hypothetical future frame,
    // this carries the hypothetical countdown index and RecoveryIndex() returns
    // it verbatim (CurrentFrame is shifted by the same probe). Null outside it.
    public int? LookaheadRecoveryIndex;

    // Frames of hit-imposed disadvantage remaining (hitstun or stun, whichever is
    // longer) — the INVOLUNTARY twin of the Condition recovery stamp
    // (Plans/HIT_AIRLOCK_PLAN.md). Folded into RecoveryIndex below so per-action
    // entry windows gate disadvantage with the same law as self-recovery. Reads
    // CurrentFrame, so it shrinks honestly under the lookahead's frame shift.
    public int HitDisadvantageFrames()
    {
        if (Combat == null) return 0;
        int h = Combat.HitstunActive ? Math.Max(0, Combat.HitstunExpireFrame - CurrentFrame) : 0;
        int s = Combat.StunActive    ? Math.Max(0, Combat.StunExpireFrame    - CurrentFrame) : 0;
        return Math.Max(h, s);
    }

    // The recovery countdown as entrants see it: 0 = fully ready (neutral, or the
    // stamped recovery has expired), >0 = frames remaining on the countdown,
    // null = a live action holds the slot — no direct entry; reaching this state
    // routes through RecoveryAction's eviction lookahead. Neutral hub states
    // (Null, the build holds — ActionState.NeutralForEntry) read through to the
    // countdown; every other action is opaque.
    //
    // The countdown is the MAX of the self stamp (an attack's Exit) and the
    // hit-imposed disadvantage window — max-merge, so getting jabbed mid-move
    // can never shorten the move's own tail (a hit is not a cheap self-cancel).
    // `includeHitDisadvantage: false` is the struggle channel's exemption
    // (GrabbedSlash): it reads the self stamp alone, since pummel hitstun must
    // not lock a grabbed victim out of struggling.
    public int? RecoveryIndex(bool includeHitDisadvantage = true)
    {
        int hit = includeHitDisadvantage ? HitDisadvantageFrames() : 0;
        if (LookaheadRecoveryIndex is int overlay) return Math.Max(overlay, hit);
        var cur = PreviousAction?.Invoke(0);
        if (cur != null && cur is not RecoveryAction && !cur.NeutralForEntry) return null;
        int stamp = Condition != null && Condition.RecoveryActive
            ? Math.Max(0, Condition.RecoveryExpireFrame - CurrentFrame)
            : 0;
        return Math.Max(stamp, hit);
    }
    // Multiplicative scalars on movement knobs (WalkAccel, MaxAirSpeed, GroundFriction, …).
    // Reset to Identity each frame in PlayerCharacter.Update, populated by the current
    // action's ApplyMovementModifiers, then read by movement states at their config sites.
    public MovementModifiers Modifiers;

    private struct CachedProbe<T>
    {
        public bool Searched;
        public bool Found;
        public T    Value;
    }

    private CachedProbe<FloatingSurfaceDistance> _ground, _crouchGround, _ceiling;
    private CachedProbe<FloatingSurfaceDistance> _wallPos, _wallNeg;
    private CachedProbe<ExposedCorner>           _cornerPos, _cornerNeg;
    private CachedProbe<ExposedLowerCorner>      _lowerCornerPos, _lowerCornerNeg;
    private CachedProbe<ExposedCorner>           _ledgeCornerPos, _ledgeCornerNeg;

    private Corridor _corridor1;
    private Corridor _corridorMinus1;

    // Optional long-lived scratch corridors (owned by PlayerCharacter) so the per-frame
    // corridor cache above doesn't allocate; a scan fully rewrites them before any read.
    // Null (e.g. a hand-built test context) falls back to allocating per scan.
    public Corridor CorridorScratch1;
    public Corridor CorridorScratchMinus1;

    // Pooled corrector scratch (predict → rows → solve buffers), owned by
    // PlayerCharacter. Pure derived data, never snapshot state. Null in hand-built
    // test contexts — corrector states degrade to their authored feedforward.
    public CorrectorScratch Corrector;
    // Direction the character is facing (+1 right, -1 left; 0 = unspecified in
    // hand-built unit tests). Used by arm-reach hand probes (HandCorner, Walls)
    // so the character only plants hands on corners ahead of them, not behind their back.
    public int Facing;
    // Effective gravity for the current phase: starts as PlayerCharacter.Gravity
    // during movement selection (so BallisticPredictor applies its own per-tick
    // FallGravityScale without double-scaling), then switches to effective gravity
    // (Gravity * gravityScale) before MovementState.Update so FoldBaseline, DashState,
    // and PathTracker.FreeRollout all see the same vertical field.
    public Vector2 Gravity;
    // Ambient continuous non-gravity accelerations (e.g. FallDrag; future wind/buoyancy)
    // computed before MovementState.Update and added to Body.AppliedForce afterward.
    // PathTracker.FreeRollout integrates Gravity + ExternalAccel as one opaque vector
    // without coupling to individual force sources, while gravity-cancelling baselines
    // (FoldBaseline, DashState) still negate only Gravity.
    public Vector2 ExternalAccel;

    // ── Channel probes (Plans/MOVEMENT_RESOURCE_MODEL.md §3.1) ───────────
    // Named tests on the environment, each answering "can this channel act
    // here". A channel's mask and a state's gate read the SAME probe, so they
    // cannot disagree. Geometry (Floor) is cached per body position; the
    // velocity-dependent parts are evaluated on demand, because a state's
    // Enter may write the velocity between a precondition and the tracker.

    public struct FloorProbe
    {
        public bool    Found;            // a standable C-space surface under the body, in band
        public float   Y;                // its y (the body center's resting line on it)
        public float   Distance;         // Y − body.Y (∞ when not found)
        public Vector2 SurfaceVelocity;  // the standing ground probe's surface velocity (0 if none)
    }

    private bool _floorProbed;
    private Vector2 _floorProbePos;
    private FloorProbe _floor;

    private bool _fluidProbed;
    private Vector2 _fluidProbePos;
    private FluidSample _fluid;

    // Fluid overlap sample for the body's current position (cached per position within the
    // frame). Drives SwimmingState entry/exit, buoyancy scaling, and surface hop-out.
    public FluidSample Fluid
    {
        get
        {
            if (!_fluidProbed || _fluidProbePos != Body.Position)
            {
                _fluid         = FluidForces.Sample(Body, Chunks);
                _fluidProbePos = Body.Position;
                _fluidProbed   = true;
            }
            return _fluid;
        }
    }

    private bool _zProbed;
    private Vector2 _zProbePos;
    private ZOverlapSample _zOverlap;

    // What the body overlaps on the -1 / +1 layers (trunks, leaves), cached per position
    // within the frame like Fluid. Drives the trunk slide and trunk jump.
    public ZOverlapSample ZOverlap
    {
        get
        {
            if (!_zProbed || _zProbePos != Body.Position)
            {
                _zOverlap = ZLayerForces.Sample(Body, Chunks);
                _zProbePos = Body.Position;
                _zProbed   = true;
            }
            return _zOverlap;
        }
    }

    // Floor: a standable surface under the body (C-space floor envelope), from
    // 2 px above the center down to the longer of leg reach and support reach
    // (the envelope is the highest surface in band, so anything in leg reach
    // is found the same either way).
    public FloorProbe Floor
    {
        get
        {
            if (!_floorProbed || _floorProbePos != Body.Position)
            {
                var pos = Body.Position;
                float reach = MathF.Max(CorrectorChannels.LegReach, SupportReachC);
                float y = AmbientCorrector.FloorEnvelope(Chunks, CObstacleTemplate.For(Body.Polygon),
                    pos.X, pos.Y - 2f, pos.Y + reach, out bool found);
                _floor = new FloorProbe
                {
                    Found = found, Y = y,
                    Distance = found ? y - pos.Y : float.PositiveInfinity,
                    SurfaceVelocity = TryGetGround(out var g) ? g.SurfaceVelocity : Vector2.Zero,
                };
                _floorProbed = true; _floorProbePos = pos;
            }
            return _floor;
        }
    }

    // The floor is within the legs' reach.
    public bool LegsInReach { get { var f = Floor; return f.Found && f.Distance <= CorrectorChannels.LegReach; } }

    // Leaving the floor: rising faster, relative to it, than support could push.
    public bool Launching => -(Body.Velocity.Y - Floor.SurfaceVelocity.Y) > MovementConfig.Current.SpringMaxRiseSpeed;

    // Plunging past the ground-engage speed gate: hits tiles raw instead of flipping
    // into StandingState + zero-g FoldBaseline mid-fall.
    public bool Plunging => (Body.Velocity.Y - Floor.SurfaceVelocity.Y) > MovementConfig.Current.MaxGroundEngageVnRel;

    // Legs: the floor in leg reach, neither launching nor plunging past engage speed.
    public bool Legs => LegsInReach && !Launching && !Plunging;

    // Support: the Floor within support reach, neither launching nor plunging. Hold = the
    // gravity hold's strength, full inside HoldFullDist, zero at SupportReach.
    // SupportReach / HoldFullDist are center → tile top; on the C-space floor
    // that is the Floor distance plus the hull's bottom offset, so the
    // vertical numbers are the live gravity hold's as before, measured on the
    // one floor geometry the legs use (one probe for FoldBaseline, the
    // tracker's anchor and IsStandingGround — plan §10 q2).
    private float BottomOffset => Body.Bounds.Bottom - Body.Position.Y;
    private float SupportReachC => BallisticPredictor.SupportReach - BottomOffset;
    public bool Support(out float hold)
    {
        hold = 0f;
        var f = Floor;
        if (!f.Found || Launching || Plunging) return false;
        float dist = f.Distance + BottomOffset;
        if (dist > BallisticPredictor.SupportReach) return false;
        hold = Math.Clamp((BallisticPredictor.SupportReach - dist)
            / (BallisticPredictor.SupportReach - BallisticPredictor.HoldFullDist), 0f, 1f);
        return true;
    }

    private bool    _handCornerProbed;
    private Vector2 _handCornerPos;
    private Vector2 _handCornerVel;
    private int     _handCornerFacing;
    private bool    _handCorner;

    private bool    _wallsProbed;
    private Vector2 _wallsPos;
    private int     _wallsFacing;
    private bool    _wallPushLeft;
    private bool    _wallPushRight;

    // Clear all per-frame lazy probe caches so a pooled EnvironmentContext can be
    // reused across PlayerCharacter.Update calls with zero allocation.
    public void ResetCaches()
    {
        _ground = default; _crouchGround = default; _ceiling = default;
        _wallPos = default; _wallNeg = default;
        _cornerPos = default; _cornerNeg = default;
        _lowerCornerPos = default; _lowerCornerNeg = default;
        _ledgeCornerPos = default; _ledgeCornerNeg = default;
        _corridor1 = null;
        _corridorMinus1 = null;
        _floorProbed = false;
        _fluidProbed = false;
        _zProbed = false;
        _handCornerProbed = false;
        _wallsProbed = false;
        Facing = 0;
        ExternalAccel = Vector2.Zero;
        LookaheadRecoveryIndex = null;
        CurrentAction = null;
        CurrentMovement = null;
        InputParser = null;
        PassiveAirFrames = int.MaxValue;
    }

    // HandCorner: a plantable convex corner within hand reach of the body as
    // it is now (CorrectorChannels.HasCornerPlant, lips above a rising body).
    // Cached per (Position, Velocity) within the frame.
    public bool HandCorner
    {
        get
        {
            var pos = Body.Position;
            var vel = Body.Velocity;
            if (!_handCornerProbed || _handCornerPos != pos || _handCornerVel != vel || _handCornerFacing != Facing)
            {
                _handCorner = CorrectorChannels.HasCornerPlant(Chunks, pos, vel, LegsInReach, risingLips: true, Facing);
                _handCornerProbed = true;
                _handCornerPos = pos;
                _handCornerVel = vel;
                _handCornerFacing = Facing;
            }
            return _handCorner;
        }
    }

    // WallLeft / WallRight: an exposed wall face within hand reach that the
    // body can shove off toward -x / +x (CorrectorChannels.CheckContactPush).
    // Cached per (Position, Facing) within the frame.
    public void Walls(out bool pushLeft, out bool pushRight)
    {
        var pos = Body.Position;
        if (!_wallsProbed || _wallsPos != pos || _wallsFacing != Facing)
        {
            CorrectorChannels.CheckContactPush(Chunks, pos, out _wallPushLeft, out _wallPushRight, Facing);
            _wallsProbed = true;
            _wallsPos = pos;
            _wallsFacing = Facing;
        }
        pushLeft  = _wallPushLeft;
        pushRight = _wallPushRight;
    }

    // Grip: a held corner within arm's reach.
    public bool Grip(Vector2 corner) => CorrectorChannels.InGripReach(Body.Position, corner);

    public bool TryGetGround(out FloatingSurfaceDistance ground) =>
        TryGetGroundAt(PlayerCharacter.Radius, GroundChecker.StandingProbeSlack, ref _ground, out ground);

    // Crouch probe keeps floatHeight 0 (the contact's hover distance — CoveredJump
    // servos against it), but must still SEE ground from the fold-standing hover
    // (FoldHoverOffset above the surface), so the hover is added to the probe reach.
    public bool TryGetCrouchGround(out FloatingSurfaceDistance ground) =>
        TryGetGroundAt(0f, GroundChecker.ProbeSlack + MovementConfig.Current.FoldHoverOffset, ref _crouchGround, out ground);

    private bool TryGetGroundAt(float floatHeight, float probeSlack, ref CachedProbe<FloatingSurfaceDistance> slot, out FloatingSurfaceDistance ground)
    {
        if (!slot.Searched)
        {
            slot.Found = GroundChecker.TryFind(
                Body, Chunks,
                PlayerCharacter.Radius, floatHeight,
                probeSlack, Dt,
                MovementConfig.Current.MaxGroundEngageVnRel,
                out slot.Value);
            slot.Searched = true;
        }
        ground = slot.Value;
        return slot.Found;
    }

    public bool TryGetWall(int dir, out FloatingSurfaceDistance wall)
    {
        if (dir is not (1 or -1)) { wall = null; return false; }
        ref var slot = ref (dir == 1 ? ref _wallPos : ref _wallNeg);
        if (!slot.Searched)
        {
            slot.Found = WallChecker.TryFind(Body, Chunks, PlayerCharacter.Radius, 0f, dir, out slot.Value);
            slot.Searched = true;
        }
        wall = slot.Value;
        return slot.Found;
    }

    public bool TryGetExposedCorner(int dir, out ExposedCorner corner)
    {
        if (dir is not (1 or -1)) { corner = default; return false; }
        ref var slot = ref (dir == 1 ? ref _cornerPos : ref _cornerNeg);
        if (!slot.Searched)
        {
            slot.Found = ExposedUpperCornerChecker.TryFind(Body, Chunks, dir, out slot.Value);
            slot.Searched = true;
        }
        corner = slot.Value;
        return slot.Found;
    }

    public bool TryGetLedgeCorner(int dir, out ExposedCorner corner)
    {
        if (dir is not (1 or -1)) { corner = default; return false; }
        ref var slot = ref (dir == 1 ? ref _ledgeCornerPos : ref _ledgeCornerNeg);
        if (!slot.Searched)
        {
            slot.Found = ExposedUpperCornerChecker.TryFindAboveHead(Body, Chunks, dir, out slot.Value);
            slot.Searched = true;
        }
        corner = slot.Value;
        return slot.Found;
    }

    // Local-geometry corridor ahead of the body (Plans/CORRIDOR_MANEUVER_PLAN.md). Unlike the
    // TryGetX queries there is no "absent" case — a scan always yields a Corridor (possibly with
    // ColumnCount == 0 when the very first column is a wall). Cached per frame per direction;
    // the Corridor itself is pure derived data and never snapshot state.
    public Corridor GetCorridor(int dir)
    {
        if (dir == 1)  return _corridor1      ??= CorridorProbe.ScanInto(CorridorScratch1      ?? new Corridor(1),  Body, Chunks);
        if (dir == -1) return _corridorMinus1 ??= CorridorProbe.ScanInto(CorridorScratchMinus1 ?? new Corridor(-1), Body, Chunks);
        return null;
    }

    public bool TryGetCeiling(out FloatingSurfaceDistance ceiling)
    {
        if (!_ceiling.Searched)
        {
            _ceiling.Found = CeilingChecker.TryFind(Body, Chunks, out _ceiling.Value);
            _ceiling.Searched = true;
        }
        ceiling = _ceiling.Value;
        return _ceiling.Found;
    }

    public bool TryGetExposedLowerCorner(int dir, out ExposedLowerCorner corner)
    {
        if (dir is not (1 or -1)) { corner = default; return false; }
        ref var slot = ref (dir == 1 ? ref _lowerCornerPos : ref _lowerCornerNeg);
        if (!slot.Searched)
        {
            slot.Found = ExposedLowerCornerChecker.TryFind(Body, Chunks, dir, out slot.Value);
            slot.Searched = true;
        }
        corner = slot.Value;
        return slot.Found;
    }
}
