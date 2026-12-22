using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MTile;

public class MovementConfig
{
    // General Air Movement
    // Horizontal locomotion (air/walk/crouch/wall-jump speeds, their accel/drag, and
    // the entry-speed gates keyed off them) was scaled x0.8 on 2026-10-19 to slow
    // movement ~20%, then x0.75 again on 2026-11-03 (todo #9: "combat is still way too
    // fast"; dash, the stab lunge and knockback-into-players went x0.75 with it).
    // Trial 2026-12-21: running x1.2 (60 -> 72), with the air cap and the two entry-speed
    // gates that are fractions of it; crouch, wall jump and dash speeds left alone.
    // Gravity is fixed, so jumps are scaled by HEIGHT, not speed: on 2026-11-03 every
    // jump's launch velocity and hold force went x0.875, which (solved numerically
    // with the 0.12 s hold and quadratic drag) lands each apex at 75% — a ground jump
    // ~4.9 → ~3.7 tiles. Scaling the speeds x0.75 instead would cut height to ~56%.
    public float AirAccel { get; set; } = 900f;
    // 0.9x MaxWalkSpeed (todo K2, 2026-11-05; play-tested up from 0.7x): 90 (1.5x walk)
    // was an oversight that made the air the fastest way to travel. This caps what air
    // control can ADD; a jump keeps the lateral speed it took off with (AirControl).
    public float MaxAirSpeed { get; set; } = 64.8f;
    // Descent-only gravity scale (todo L): gravity x this while airborne and moving DOWN,
    // full gravity on the way up, so jump height and every take-off calibration are
    // untouched and only the fall is floatier - a floaty body is easier to juggle and a
    // floaty hopper is easier to hit. BallisticPredictor applies the same rule. Fast fall
    // (Down held) is the opt-in out of it.
    public float FallGravityScale { get; set; } = 0.7f;
    public float AirDrag { get; set; } = 300f;
    // Quadratic air resistance on the player body (PhysicsBody.QuadraticDrag, 1/px):
    // decel = k·|v|², always on, both axes. Terminal fall speed = √(600 / k).
    public float QuadraticAirDrag { get; set; } = 0.0005f;

    // Jumping
    public float JumpVelocity { get; set; } = -87.5f;

    // The speed-cap principle (movement_todo #3): no AUTOMATIC move — vault
    // hops, corrector channels, any assist — may push the body upward faster
    // than the fastest deliberate ground jump ACHIEVES. That's the launch
    // impulse plus the hold force sustained over the full hold window (a bare
    // 120 impulse only reaches 12px — jumps get their height from the hold),
    // ≈208 at default tuning. Derived, not authored: retuning the jump
    // family moves the assist ceiling with it. The combat band (tech bounce
    // -260, knockback) is ImpactDamage's domain, outside this principle;
    // the invariant is pinned by SpeedInvariantTests.
    [JsonIgnore]
    public float MaxAssistRiseSpeed
    {
        get
        {
            float g = Simulation.WorldGravityY;
            float covered = -JumpVelocity
                + MathF.Max(0f, (-JumpHoldForce - g) * MaxJumpHoldTime);
            return MathF.Max(JumpTopSpeed, MathF.Max(covered, -DoubleJumpVelocity));
        }
    }
    // The jump channel (Plans/MOVEMENT_RESOURCE_MODEL.md §11): an upward push
    // created when jump is pressed with the feet planted (or a corner in the
    // hands), live while the button is held, up to MaxJumpHoldTime. Its cap is
    // JumpPushForce and it never pushes the rise (relative to the surface it
    // left) past JumpTopSpeed, so the first frame is a solid kick (a tap is a
    // short hop) and each further held frame adds about JumpTopSpeed·dt of
    // height. Starting values aimed at ≈33 px full hold and ≈11 px for a tap.
    public float JumpPushForce { get; set; } = 7500f;
    public float JumpTopSpeed  { get; set; } = 145f;
    // (JumpVelocity / JumpHoldForce / JumpInitForce now drive only
    // CoveredJumpState's phase 2, which is left as it is.)
    public float JumpHoldForce { get; set; } = -1312.5f;
    public float JumpInitForce { get; set; } = 0f;
    public float MaxJumpHoldTime { get; set; } = 0.12f;

    // Wall Sliding
    public float SlideTerminalSpeed { get; set; } = 32f;
    public float SlideDrag { get; set; } = 300f;

    // Wall Jumping
    public float WallJumpInitialVelX { get; set; } = 150f;
    public float WallJumpInitialVelY { get; set; } = -131.25f;
    public float WallJumpAirAccel { get; set; } = 900f;
    public float WallJumpMaxAirSpeed { get; set; } = 90f;
    public float WallJumpAirDrag { get; set; } = 300f;
    public float WallJumpHoldForce { get; set; } = -875f;
    public float WallJumpMaxHoldTime { get; set; } = 0.12f;

    // Ground Movement
    public float SpringK { get; set; } = 300f;
    public float SpringDamping { get; set; } = 35f;
    public float SpringMaxRiseSpeed { get; set; } = 80f;
    // Max relative normal velocity at which the standing-FSD is allowed to
    // engage. Body approaching the surface faster than this defers to the
    // swept-tile-collision path (so ImpactDamage.BounceRestitution fires);
    // body moving away faster (just bounced / jumped) isn't spring-caught.
    // Default float.MaxValue ⇒ off — the spring catches every landing as
    // before. Bodies that want to bounce off non-breaking tiles (e.g. the
    // player off stone) lower this so the swept-impact path sees the hit.
    public float MaxGroundEngageVnRel { get; set; } = 300f;
    public float WalkAccel { get; set; } = 450f;
    public float MaxWalkSpeed { get; set; } = 72f;
    // Legacy: used to be StandingState/CrouchedState's brake force when no input.
    // Now the equivalent role is played by SurfaceContact.Friction (set on floor
    // contacts at collision time, value below).
    // Floor-contact friction coefficient (px/s²), applied by the physics solver as
    // a cap on relative tangential velocity change per frame. Matches the old
    // BrakingForce in magnitude so braking from a walk still stops the body in
    // one frame on static ground; on a moving surface it pulls the body's
    // tangential velocity toward the surface's (the tangential carry).
    public float GroundFriction { get; set; } = 2250f;
    
    // Crouching
    public float CrouchMaxWalkSpeed { get; set; } = 30f;

    // Fast Falling / Sliding
    public float FastFallForce { get; set; } = 1000f;
    public float FastSlideTerminalSpeed { get; set; } = 160f;

    // The 2-block arc (ArcJumpState) only fires when genuinely
    // running in — |vx along dir| at or above this — AND Up is held
    // (movement_todo #6). Half of MaxWalkSpeed: moving with intent, without
    // demanding a full-speed runway.
    public float ArcJumpRunSpeed { get; set; } = 36f;

    // Running Jump
    // The running jump is the jump entered with speed: horizontal speed at
    // least this, in the direction being pressed. 0.95x MaxWalkSpeed, just under
    // the steady walk.
    public float RunJumpEntrySpeed { get; set; } = 68.4f;


    // Ledge Grab / Pull
    public float GrabGravityCancel { get; set; } = 600f;
    public float GrabSpringK       { get; set; } = 300f;
    public float GrabDamping       { get; set; } = 100f;

    // Ledge Jump (launch off a gripped corner, from the hang or any point of a pull —
    // see LedgeJumpState; powered until the legs clear the corner).
    // The launch is a saturated velocity servo toward TargetVy relative to the
    // ledge: it pushes a slow body toward the target and brakes the pull's surplus
    // vy down to it, so the jump can never exit faster than the target. ServoAccel
    // caps the per-step push (3000 ⇒ ~100 px/s gained per frame at 30 fps);
    // GravityCancel keeps the servo authoritative over vy while powered.
    public float LedgeJumpTargetVy      { get; set; } = -210f;
    public float LedgeJumpServoAccel    { get; set; } = 3000f;
    public float LedgeJumpGravityCancel { get; set; } = 600f;


    // Guided lip maneuvers (ledge pull, parkour, mantle, arc jump)
    public float LipLiftForce  { get; set; } = 2000f;
    public float LipPushForce  { get; set; } = 500f;
    public float MaxLipManeuverTime    { get; set; } = 0.5f;
    // Hold-to-climb: holding the Up press that caught a ledge for this long rolls the
    // grab straight into LedgePull; a shorter tap just hangs. 0 disables (tap-only).
    // Keep it above a deliberate tap (~0.1 s) or taps start pulling.
    public float LedgeAutoPullHoldTime { get; set; } = 0.15f;


    // Reference clips (ReferenceClips/<name>.json, baked defaults in
    // ReferenceClipRegistry): LedgePull and Dropdown FOLLOW their clips as paths
    // (PathTracker); each move's pace is its arc's length over the CLIP's own
    // Duration (HermiteClipDocument.Duration — one duration per move, shared with
    // animation). Both clips are 0.45 s because a constant-pace follower must be
    // re-derived against the state's own timing: the pull at 0.60 crossed the
    // corner right at the 0.5 s MaxLipManeuverTime and re-grabbed; the dropdown at
    // 0.30 slipped off at twice the old exit speed (only its on-platform stretch
    // plays).

    // Corridor probe (shared local-geometry sensing for the maneuver layer —
    // see Plans/CORRIDOR_MANEUVER_PLAN.md and Character/CorridorProbe.cs).
    // Columns of tiles scanned ahead of the body's leading face (capped at
    // Corridor.MaxColumns = 6, so this is the maximum). Deliberately short:
    // ~6 columns / ~66 px reads as character reflexes; more reads as autopilot.
    public int   CorridorHorizonColumns { get; set; } = 6;
    // Vertical search window around the standing base (px). Up must cover the
    // tallest measurable rise (CorridorMaxRise) plus headroom above it; down
    // bounds how deep a drop still counts as "floor" rather than NoFloor.
    // Body-relative px, deliberately independent of Chunk.TileSize.
    public float CorridorWindowUp   { get; set; } = 64f;
    public float CorridorWindowDown { get; set; } = 40f;
    // Minimum floor-to-ceiling gap a column must offer to be traversable — a
    // tight standing body fit. Body-relative px, independent of Chunk.TileSize.
    public float CorridorMinGap { get; set; } = 24f;
    // Largest single-column floor rise that is still maneuver territory (the
    // mantle/arc-jump envelope). Above this the column is a wall.
    // Body-relative px, independent of Chunk.TileSize.
    public float CorridorMaxRise { get; set; } = 42f;

    // Mantle (deliberate flush-step climb — see MantleState, Plans/CORRIDOR_MANEUVER_PLAN.md).
    // Rise band in px the mantle accepts (the leg-reach vault band, matching
    // ExposedUpperCornerChecker's). Steeper is arc-jump territory; shallower is a walk-over.
    // Body-relative px, deliberately independent of Chunk.TileSize.
    public float MantleMinRise { get; set; } = 8f;
    public float MantleMaxRise { get; set; } = 20f;
    // |vx| gate: above this the body is mid-run and the reflex ramps own the vault; the
    // mantle only claims stalled/deliberate entries. Below MaxWalkSpeed by a wide margin.
    public float MantleMaxEntrySpeed { get; set; } = 36f;

    // Arc jump (automatic ballistic arc over a 1-block rise hit AT SPEED — see ArcJumpState).
    // The running companion to the mantle: same rise band (MantleMinRise..MantleMaxRise), split
    // by entry speed at MantleMaxEntrySpeed (a single shared threshold so the bands always
    // tile) — above it the body pops an honest hop and arcs over, reproducing the old
    // ramp-vault feel with real ballistics; at or below it the flush/slow approach belongs
    // to MantleState.
    // Extra apex height (px) above the landing gate the entry hop budgets for, so the
    // ballistic rollout crosses the lip with a small clearance instead of grazing it.
    public float ArcJumpApexMargin { get; set; } = 4f;

    // Ballistic corrector (Plans/BALLISTIC_CORRECTOR_PLAN.md). CorrectorClimbEnabled
    // gates ParkourState (the corrector-driven running vault) for A/B against
    // the ramp stack; the rest tune the predict → rows → solve loop. Iteration counts
    // and the hinge/ε weights are deliberately NOT here — fixed constants, not knobs.
    public bool  CorrectorClimbEnabled          { get; set; } = true;
    // StairClimbState A/B (hot-reload): off = a regular flight is climbed by the vault
    // chain again (one Parkour re-entry per riser).
    public bool  StairClimbEnabled              { get; set; } = true;
    // ParkourState alone (hot-reload): off = no at-speed 1-block vault. Mantle keeps its
    // slow/flush entries and ArcJump its taller band; an at-speed 1-block step is left
    // to the ambient fold. Turned off 2026-10-18 in configs/movement_config.json.
    public bool  ParkourEnabled                 { get; set; } = true;
    public int   CorrectorHorizon               { get; set; } = 18;
    public float CorrectorMargin                { get; set; } = 2f;
    public float CorrectorDeltaWeight           { get; set; } = 5f;
    // Body face within this many px of the rise lip before the vault fires — generous,
    // because the corrector plans the whole arc rather than reacting at the lip.
    // Body-relative px, deliberately independent of Chunk.TileSize.
    public float CorrectorClimbTriggerDistance  { get; set; } = 32f;
    // Ambient corrector mode (plan step 7 — replaces the ambient reflex ramps).
    // Runs during free movement under a held direction: free-coast predict over a
    // short horizon, passable-feature rows only, redirect-only solve, applied iff
    // fully feasible (anti-autopilot: infeasible plans are discarded whole).
    // Dev/test capability-probing harness (NOT a shipping config): which channel
    // set the stand-fold solve uses — "full", "redirect-traction", "legs-only".
    // Hot-reloadable: edit movement_config.json while the game runs to switch
    // live. Anything but "full" deliberately cripples locomotion.
    public string CorrectorScenario             { get; set; } = "full";
    // Ablation switch for the fold's plant-and-deflect disc (channel
    // slot 3) — hot-reloadable A/B for measuring what the redirect actually
    // buys on a course. Off masks the channel everywhere, including the
    // feature-anchored (cave-mouth) plant ticks.
    public bool FoldRedirectEnabled             { get; set; } = true;
    // Bound on the redirect's per-tick deflection, as an acceleration
    // (‖Δv‖ ≤ FoldRedirectForce·dt). The bare Thales disc lets one tick take
    // the body to rest — a plant against the ground is a push of bounded
    // strength, so a walk into a face slows over several ticks instead of
    // halting. 0 = unbounded (the bare disc).
    public float FoldRedirectForce              { get; set; } = 1500f;
    public bool  AmbientCorrectorEnabled        { get; set; } = true;
    // ── Fold tuning surface (CONSOLIDATION_PLAN §6) — hot-reloadable feel knobs.
    // Structural constants (HingeWeight, hinge scales, anchor leak, SupportReach)
    // stay in code: they are stability/semantics, not feel.
    // Hover clearance above the C-obstacle top surface for the standing fold
    // and for the crouch (0 = resting on it). 13.0 + HullBottom (7.2) = 20.2 px
    // center height (head at 32.2 px, matching SimRunner.StandRest = 20.17 px and
    // sitting centered in lattice cell 5.5, cleanly below 3-tile ledges at 33 px).
    public float FoldHoverOffset                { get; set; } = 13.0f;
    public float CrouchHoverOffset              { get; set; } = 0f;
    // Climb band of the LatticePlanner PROTOTYPE oracle (Game1's freeze-frame
    // overlay) — the live engine prices climbs with FoldRiseCost instead.
    public float FoldClimbReachUp               { get; set; } = 20f;
    // Lattice engine (FoldProfile.RiseCost / RecoverCost): the state's prices
    // per px CLIMBED on the planned path, traded against LatticeProgressWeight
    // at the goal; drops are free (gravity delivers them). The climb is split
    // at the hover height (2026-11-12): the walk owns 1-tile steps, the climb
    // states own everything taller.
    //   FoldRecoverCost  px climbed up TO hover height — the body standing
    //                    back up after the floor rose under it. Rising a sag s
    //                    costs Recover·s once; staying sagged across a feature
    //                    w px wide costs LatticeHoverWeight·s·w. So the body
    //                    rises for any feature wider than Recover/HoverWeight
    //                    (4/0.4 = 10 px), whatever its height: a single block
    //                    (≈21 px in C-space) is ridden over, a one-tile gap
    //                    between ceiling bumps (≈1 px) is not stood up in.
    //   FoldRiseCost     px climbed more than one lattice cell (≈3.7 px)
    //                    BEYOND hover height. The cell of slack lets the path
    //                    start rising just before a block (measured: the body
    //                    lifts 5.5 px over a single block with it, 3.5 px
    //                    without). A 1-tile (11 px) step never pays this
    //                    price (hover 14.8 clears it); a 2-tile (22 px) step
    //                    needs 7.2 px beyond hover, ≈3.5 px past the slack.
    //                    Pressed against the obstacle the window's whole
    //                    progress (7 × 56 = 392) is the climb's reward, so
    //                    120 buys 392/120 ≈ 3.3 px — the walk refuses every
    //                    step of 2 tiles or more. With no cap at all (4 for
    //                    every px) the walk mounts a 2-tile step on its own.
    // Crouch 30 (both halves; its hover is 0) still mounts nothing taller
    // than a tile. All in PX: unchanged by Chunk.TileSize.
    public float FoldRiseCost                   { get; set; } = 120f;
    public float FoldRecoverCost                { get; set; } = 4f;
    public float CrouchRiseCost                 { get; set; } = 30f;
    // Fixed inner iteration budget of the per-tick fold solve (determinism
    // requires it fixed; raise for convergence, costs linearly).
    public int   FoldIterations                 { get; set; } = 16;
    // Fold channel authority caps (px/s²) and the leg-servo push fade-out
    // speed (px/s) — see CorrectorChannels for each channel's role.
    public float FoldLegForce                   { get; set; } = 2500f;
    public float FoldDriveForce                 { get; set; } = 3000f;
    // Grip and slip (Plans/MOVEMENT_RESOURCE_MODEL.md §9): above walk speed
    // relative to the floor the feet slip. Slipping, Drive's one cap drops to
    // SlipDriveForce, and SlipFriction — passive, input-independent, part of
    // the baseline the solver predicts from — decelerates the body toward walk
    // speed. Their ratio is the victim's influence on a knockback slide.
    // Starting values, to be tuned with the knockback retune.
    public float SlipDriveForce                 { get; set; } = 400f;
    public float SlipFriction                   { get; set; } = 400f;
    public float FoldCornerForce                { get; set; } = 1500f;
    public float FoldTuckForce                  { get; set; } = 3600f;
    public float FoldLegPushFadeSpeed           { get; set; } = 400f;
    // Flight authority (px/s²): lateral air steering along intent, and the
    // deliberately TINY two-sided vertical nudge — in flight there is nothing
    // to push against (no redirect, no legs), only air control.
    public float FoldAirLateralForce            { get; set; } = 1500f;
    public float FoldAirVerticalForce           { get; set; } = 300f;
    // TEMP EXPERIMENT: free 2D force at convex-corner plant ticks (see
    // CorrectorChannels' CornerPlant channel). 0 (default) disables the
    // channel; opt in via movement_config.json while playtesting.
    public float FoldCornerPlantForce           { get; set; } = 0f;
    // Contact push (px/s²): an airborne body may shove itself sideways off an
    // exposed wall face or lower corner within hand reach — lateral only,
    // always AWAY from the surface. Deliberately mild (below AirAccel): a
    // nudge that lets a jump thread a 1-wide hole, not a wall-run. 0 disables.
    public float FoldContactPushForce           { get; set; } = 1000f;
    // Lattice path planner (Plans/LATTICE_PATH_PLANNER.md) — the fold's
    // reference generator, also the freeze-frame oracle. Window =
    // the disk of radius LookaheadPx around the seed (radial horizon). ConeCos > 0 is structural (the DAG condition, §3.3) and
    // is set to "90° − ε" so every forward offset is an edge — climbing is
    // priced by RiseWeight, never filtered (with the ±3 offset table any
    // value ≤ 0.316 admits the same edges). Sim-affecting —
    // hot-reload is gated like every movement knob.
    // Planning horizon: the radius of the disk around the seed the DP searches
    // (2026-09-30; was a distance along u with a cone-footprint window). It is
    // also the most progress any route can earn, so it sits in the
    // "mount 1-high, refuse 2-high" trade with ProgressWeight and the rise
    // cost. A physical distance, so body-relative px and deliberately
    // independent of Chunk.TileSize.
    public float LatticeLookaheadPx             { get; set; } = 56f;
    // DP grid cell = Chunk.TileSize / this ⇒ ~3.7 px per cell. Tuned for the
    // physical cell size, not the tile count: raising it past the intended
    // resolution inflates the node count quadratically. Clamped to [2,8].
    public int   LatticeCellsPerTile            { get; set; } = 3;
    public float LatticeConeCos                 { get; set; } = 0.05f;
    // Progress worth per px along u, traded against the edge costs at the
    // goal (argmax of w·progress − cost over every reachable node). Bounded by
    // "mount a 1-high block, refuse a 2-high wall" at SteepWeight 30:
    // roughly (5, 9). The §4.1 taste number.
    public float LatticeProgressWeight          { get; set; } = 7f;
    // Hover: price per px of sag from the hover height, per px of path
    // (linear, like RiseCost). Hover is deliberately WEAKER than progress
    // everywhere, so a forced sag never refuses a passable route — the
    // planner takes any admissible passage and the state crouches inside it.
    // The trades this weight sits in (2026-09-05; progress 7, rise 16 per px):
    //   corridor entry   a 2-high corridor forces a 12.8 px sag on the 19.2 px
    //                    body; entering must cost less per px than it
    //                    progresses: w_h·12.8 < 7 ⇒ w_h < 0.55;
    //   climb-back       after a duck, rising d px back to hover costs 16·d
    //                    once, against w_h·d per px of path spent sagged; the
    //                    DP climbs iff that pays back inside the 56 px window:
    //                    16/w_h < 56 ⇒ w_h > 0.29 (below it the body rides low
    //                    forever after any dip);
    //   wall refusal     rise against progress only — untouched by this weight.
    // 0.4 sits mid-range: climb-back pays off within ~40 px (≈ 20 at the old
    // per-node 3). Resolution-independent now that hover is priced per px.
    // Both ends are pinned by LatticePathPlannerTests (TwoHighCorridor_* and
    // SaggedSeed_ClimbsBackWithinWindow).
    public float LatticeHoverWeight             { get; set; } = 0.4f;
    public float LatticeSeedWeight              { get; set; } = 0f;
    // Seed run (§3.5): the path's first SeedRunPx are FORCED along the body's
    // current velocity direction (quantized to the nearest admitted offset)
    // when it moves at ≥ SeedRunMinSpeed and that direction lies inside the
    // cone; a blocked run is forced as far as it fits. Otherwise only the
    // soft SeedWeight bias applies. 0 disables the run — the default since
    // 2026-08-24: with a tracker that re-plans from the body every tick, the
    // run feeds the current velocity back into the target (measured three
    // times: a landing that never rose, a drop caught at leg reach, a jump
    // arc straightened into a line off a tunnel roof). Kept as a knob for
    // the freeze-frame oracle only.
    public float LatticeSeedRunPx               { get; set; } = 0f;
    public float LatticeSeedRunMinSpeed         { get; set; } = 15f;

    // Trigger-by-feasibility gate tolerance (px): the final corrected rollout must
    // reach within this of the landing gate line, past the lip, before any
    // unavoided impact — otherwise the maneuver refuses. Per-maneuver knob by
    // design (plan §1: refusal calibrates against the maneuver's NORMAL tracking
    // level, not ≈0 — the spring settles a couple px shy of the exact gate).
    public float CorrectorRefusalResidual       { get; set; } = 4f;

    // Covered Jump (jump initiated while partially under an overhang — see CoveredJumpState)
    // Hard cap on the slide-out phase so a degenerate "can't actually get clear" position bails to
    // Falling instead of hanging. The slide itself reuses WalkAccel / MaxWalkSpeed.
    public float MaxCoveredSlideTime { get; set; } = 0.4f;

    // Dropdown (hold Down on a platform edge — see DropdownState). Same role as MaxCoveredSlideTime:
    // hard cap so a stuck position falls through to Falling instead of hanging.
    public float MaxDropdownTime { get; set; } = 0.4f;
    // Horizontal velocity is scaled by this factor at the moment the body goes airborne off the
    // platform edge, so the drop trajectory lands close to the wall rather than flinging the body
    // forward at the full slide speed.
    public float DropdownExitVelMult { get; set; } = 0.4f;

    // Tile sprout — duration of the grow animation when a new tile is placed.
    // Sprout translates from its parent tile's center to its target cell center
    // over this window, then commits as a regular solid tile. Per source (todo #2):
    // an avalanche front is the fastest, painting (and every non-player builder)
    // the default, and deliberate Shift placement the slowest. Seconds per cell.
    // Knockback INTO PLAYERS: scales the velocity a hit gives the victim (PlayerCharacter
    // .OnHit), not the hit's impulse, so armor/stun/hitstun thresholds — which read the
    // unscaled dv — are unchanged. Part of the todo #9 slowdown.
    public float KnockbackSpeedScale     { get; set; } = 0.75f;
    // Launches INTO PLAYERS: scales every hit's LaunchDecay (PlayerCharacter.Launch), so a
    // launch keeps its starting speed and flies longer. Carry and flight time both go as
    // 1/scale. Throws (ThrowLaunchDecay) and hits on entities are not scaled. 2026-11-19:
    // 0.5, so a launch outlasts the attacker's walk-up and neutral resets.
    public float LaunchDecayScale        { get; set; } = 0.5f;

    public float SproutLifetime          { get; set; } = 0.07f;   // painting / default
    public float AvalancheSproutLifetime { get; set; } = 0.04f;   // wave-tagged cells
    public float PlaceSproutLifetime     { get; set; } = 0.1f;    // Shift+RMB placement

    // Avalanche schedule gate (AVALANCHE_RIDING_V2 Part 3): how long after the
    // mass ball's recorded passage a wave-tagged cell may begin growing. The one
    // knob that turns the isotropic shell into a front sweeping in deposition
    // order — 0 disables the gate entirely (wave requests behave like manual
    // building). Seconds; does not scale with Chunk.TileSize.
    public float AvalancheSurfaceLag { get; set; } = 0.25f;

    // Double Jump
    public float DoubleJumpVelocity { get; set; } = -87.5f;
    public float DoubleJumpHoldForce { get; set; } = -1312.5f;
    public float DoubleJumpInitForce { get; set; } = 0f;
    public float DoubleJumpMaxHoldTime { get; set; } = 0.12f;

    // ── Block peel (Shift+LMB terrain grab rework — see BlockGrabAction) ─────────
    // OFF restores the legacy one-frame drag-rip. All forces here are in abstract
    // "peel units": the spring force and the glue values live on the same scale, so
    // break-out is a direct comparison. Hot-reloads like everything else in this file.
    public bool  BlockPeelEnabled { get; set; } = true;
    // Gaussian paint kernel around the cursor: tether deposited per second at the
    // kernel center; falls off exp(-r²/2σ²). A cell is ADMITTED to the group (up to
    // PeelMemberBuffer.Capacity) when the kernel weight over it reaches
    // PeelJoinThreshold — i.e. the threshold sets the admission radius as a fraction
    // of the kernel peak; skirt grazes deposit nothing on non-members.
    public float PeelKernelSigma   { get; set; } = 0.7f * Chunk.TileSize;
    public float PeelTetherRate    { get; set; } = 3.0f;
    public float PeelJoinThreshold { get; set; } = 0.25f;
    // Player→group spring: F = Coeff * (|mouse − group COM| / 16px)^Power. The
    // divisor is a FIXED px scale, not Chunk.TileSize — see PullPointEntity.
    // Max is the hardest pull there is (reached ~90 px out): a yank past it holds there,
    // it never cancels the attempt (2026-12-21; it used to snap at 16.2). A firm yank
    // frees dirt or a stroke of stone out of flat ground in well under 0.2 s; what still
    // resists is a group whose glue floor is above Max, and one pushed into solid rock
    // (PeelPushResistance).
    public float PeelSpringCoeff { get; set; } = 1.85f;
    public float PeelSpringPower { get; set; } = 1.5f;
    public float PeelSpringMax   { get; set; } = 25f;
    // Wear rates, per (force·second): group→block tethers erode with each block's
    // share of the spring force (dropping the block from the group at zero), and
    // the block→world glue erodes the same way — that's the "peeling" itself.
    public float PeelTetherWear { get; set; } = 0.015f;
    public float PeelGlueWear   { get; set; } = 1.2f;
    // Glue never wears below this fraction of its live base value — the residual
    // stickiness that makes oversized groups permanently unliftable.
    public float PeelGlueFloor { get; set; } = 0.66f;
    // How long a group that is being out-pulled takes to slide free (seconds of winning
    // pull; it settles back at the same rate when the pull stops winning). Kept to 2f, so
    // the throw answers the yank; the limit on throwing is GrabRepeatSeconds, after it.
    // 0 = break out on the spot.
    public float PeelBreakoutSeconds { get; set; } = 0.033f;
    // Per-block base glue = weight(material) * (Core + Σ outward-edge factors),
    // where an outward edge is a solid neighbor NOT in the group: 1.0 same
    // material, PeelCrossMaterialEdge if different. Core is the per-block term
    // (its own weight/inertia) that exists even for a free-hanging block.
    public float PeelGlueCore          { get; set; } = 0.25f;
    public float PeelCrossMaterialEdge { get; set; } = 0.2f;
    // Directional push-into-blocks breakaway resistance (PullPointEntity.UpdatePeel):
    // when the pull drives the group's leading cross-section directly INTO solid non-member
    // tiles (rather than pulling out into open air or lifting at a shallow angle off a
    // surface), non-eroding compressive resistance is added to the breakaway threshold:
    //   PeelPushResistance * blockedFrac^1.5 * sqrt(avgNeighborWeight / PeelWeightDirt)
    //   + PeelPushPerFace * weightedBlockedFaces * blockedFrac
    // Calibrated well above PeelSpringMax so stone/dirt blocks pushed straight into solid
    // neighbors stay put instead of ripping through terrain, while outward and shallow
    // surface peels stay untouched.
    public float PeelPushResistance    { get; set; } = 50f;
    public float PeelPushPerFace       { get; set; } = 8f;
    // Material weights, descending by toughness (rough energy-to-break).
    public float PeelWeightStone { get; set; } = 2.2f;
    public float PeelWeightDirt  { get; set; } = 0.8f;
    public float PeelWeightSand  { get; set; } = 0.45f;
    public float PeelWeightFoam  { get; set; } = 0.3f;
    // Hardened rock is refused admission to the group outright (TileTypes.IsGrabbable),
    // so this is unreachable today — it's here so that if that gate is ever relaxed the
    // material lands at a glue no spring under PeelSpringMax can wear through, rather
    // than silently inheriting the old `_ => Foam` default and peeling like scaffolding.
    public float PeelWeightHardened { get; set; } = 1000f;

    // Carry budget: the harvested orb bleeds linearly to nothing over this long, then the
    // grab ends empty (Plans/BLOCK_THROW_PLAN.md T1). Longer = the clod can be carried
    // further before it crumbles away.
    public float GrabDissipateSeconds { get; set; } = 8.0f;

    // ── The heal (Character/Action/AbsorbAction.cs) ──────────────────────────────
    public float AbsorbHeal       { get; set; } = 1.5f;   // HP per gulp
    public float AbsorbSeconds    { get; set; } = 2.0f;   // whole wind-up on natural dirt or stone, delay included
    public float AbsorbDelay      { get; set; } = 0.2f;   // crouched this long before anything shows
    public float AbsorbDirtBlocks { get; set; } = 15f;    // natural dirt blocks to a gulp; others by PeelWeight
    public float AbsorbReach      { get; set; } = 56f;    // px, at most 60 (the cell mask)
    public float AbsorbLightTime  { get; set; } = 0.6f;   // sand/foam: share of the wind-up a full gulp takes
    public float AbsorbOwnShare   { get; set; } = 0.5f;   // own fresh block: fills this much of what it would...
    public float AbsorbOwnTime    { get; set; } = 0.5f;   // ...and a full gulp of them takes this much of the time
    // ── Block throw (Plans/BLOCK_THROW_PLAN.md §5) ───────────────────────────────
    // Held position: the clod follows the cursor freely in both axes out to this far
    // from the body center (tanh-saturated), clamped short of terrain along the line
    // of sight. Px — an arm's swing, calibrated against the player, not the tile grid.
    // Shapes only where the ball SITS — the throw is the cursor's velocity.
    public float GrabHoldReach       { get; set; } = 64f;
    // ── Block throw (zone-of-control + mass model) ───────────────────────────────
    // Clod mass = max(1, blocks) * PeelWeight(tileType).
    //
    // Inside GrabControlZoneRadius of where the clod spawned (transitioning smoothly
    // over GrabControlZoneBlend), the clod is very responsive: high acceleration
    // (GrabControlAccel), tight tracking (GrabControlSmoothTime), zero gravity sag,
    // and velocity soft-clamped to a low, mass-dependent cap:
    //   Clamp(GrabBallBaseSpeed * (GrabReferenceMass / mass)^GrabMassSpeedExponent,
    //         GrabBallMinSpeed, GrabBallMaxSpeed)
    //
    // Outside that zone while still held, control transitions fairly sharply to low,
    // mass-limited acceleration (min(GrabOuterMaxAccel, GrabArmForce / mass)) with
    // linear drag (GrabOuterDrag) and optional held gravity (GrabHeldGravityScale),
    // with velocity governed naturally by acceleration & drag up to GrabOuterMaxSpeed.
    // Releasing LMB transitions into ballistic flight under GrabClodGravityScale.
    // Experimental auto-throw: when true, breaking a peel group free immediately launches
    // the clod ballistically instead of entering the held carry phase. Mouse speed at
    // break-out linearly modulates throw speed from MinSpeedFrac to 1.0 of MaxSpeedForMass
    // across [0 .. SwipeMaxSpeed], saturating cleanly at 1.0 past SwipeMaxSpeed (where even
    // a very large clod hits its full ~20-block 45° arc). Mouse movement direction blends
    // with the com→mouse pull line by VelDirWeight.
    public bool  GrabAutoThrowOnBreakout    { get; set; } = true;
    public float GrabAutoThrowSpeedScale    { get; set; } = 1.0f;
    public float GrabAutoThrowSwipeMaxSpeed { get; set; } = 400f;
    public float GrabAutoThrowMinSpeedFrac  { get; set; } = 0.25f;
    public float GrabAutoThrowVelDirWeight   { get; set; } = 0.70f;
    public float GrabAutoThrowUpBias         { get; set; } = 0.0f;
    // Reach from the player's body center within which block grab can initiate and admit
    // cells into the peel group (px; ~5 blocks at 11 px/tile).
    public float GrabReach                   { get; set; } = 56f;
    // Brief crater-exit grace window (seconds) at the start of an auto-thrown clod's
    // flight (5 frames at 60 Hz). Strictly forgives shallow-angle surface-lip grazing near
    // the origin crater so throws along a floor/wall launch cleanly; driving into solid
    // walls/floors/ceilings always impacts immediately on the near face.
    public float GrabClodTerrainGraceSeconds { get; set; } = 0.085f;
    // Size (in blocks) at which a thrown clod's hit launches the victim. Under it the hit is a
    // plain shove with poke-length hitstun: a quick 2-4 block grab chips, a full paint
    // (7-12 blocks) knocks down.
    public float GrabClodLaunchMinBlocks     { get; set; } = 6f;
    public float GrabControlZoneRadius  { get; set; } = 40f;
    public float GrabControlZoneBlend   { get; set; } = 12f;
    public float GrabControlSmoothTime  { get; set; } = 0.045f;
    public float GrabControlAccel       { get; set; } = 14000f;
    public float GrabBallSmoothTime     { get; set; } = 0.08f;
    public float GrabChaseSmoothTime    { get; set; } = 0.045f;
    public float GrabBallMaxSpeed       { get; set; } = 470f;
    public float GrabBallBaseSpeed      { get; set; } = 420f;
    public float GrabBallMinSpeed       { get; set; } = 365f;
    public float GrabReferenceMass      { get; set; } = 6.0f;
    public float GrabMassSpeedExponent  { get; set; } = 0.12f;
    public float GrabArmForce           { get; set; } = 5500f;
    public float GrabOuterMaxAccel      { get; set; } = 2200f;
    public float GrabOuterDeadband      { get; set; } = 40f;
    public float GrabOuterDrag          { get; set; } = 2.8f;
    public float GrabOuterMaxSpeed      { get; set; } = 1200f;
    public float GrabClodGravityScale   { get; set; } = 1.0f;
    public float GrabHeldGravityScale   { get; set; } = 0.35f;
    public float GrabCarrySlowdown      { get; set; } = 0.25f;
    // Detach: the ball lets go of the released point once its velocity has converged to
    // the clamped point velocity (|Δv| below GrabCatchSpeed) or after GrabChaseMaxSeconds.
    public float GrabCatchSpeed         { get; set; } = 40f;
    public float GrabChaseMaxSeconds    { get; set; } = 0.10f;
    // Cursor-velocity EMA blend per frame (~4 frames of memory at 0.35): the point's
    // hand-off velocity is this, measured on the raw cursor in world space.
    public float GrabSwipeSmoothing  { get; set; } = 0.35f;
    // Lifetime of a released point that still has a peel contest to finish.
    public float GrabPointMaxSeconds { get; set; } = 0.25f;
    // One pull at a time: a new block-grab press cancels every point this player
    // already has out — a released contest still auto-pulling stops (blocks stay in
    // the ground), and a clod still chasing its released point detaches where it is.
    public bool  GrabSinglePull      { get; set; } = true;
    // After a clod leaves the hand, the thrower can't start another block grab for this
    // long - unless the clod hits somebody, which ends the wait (a shielded clod doesn't).
    // Only block grabs wait; everything else is free after the throw's ordinary end-lag.
    public float GrabRepeatSeconds   { get; set; } = 0.5f;
    // ── Player grab-throw (GrabAction / GrabThrowEntity) ────────────────────────────
    // Started 2026-10-18 as a copy of the block throw's numbers above, kept separate so
    // carrying a body can be tuned apart from carrying a clod. Held: the victim tracks
    // the cursor's rest position (out to PlayerGrabHoldReach, tanh-saturated, clamped
    // short of terrain) on the clod tracker. Released: a flying point carries on at the
    // swipe velocity and the victim chases it until |Δv| < PlayerGrabCatchSpeed or
    // PlayerGrabChaseMaxSeconds, then flies free. PlayerGrabMaxSpeed caps both — the
    // throw-speed cap — and PlayerGrabMaxAccel bounds the force, so a body can still
    // be dragged against terrain without teleporting.
    public float PlayerGrabHoldReach        { get; set; } = 64f;
    public float PlayerGrabSmoothTime       { get; set; } = 0.08f;
    public float PlayerGrabChaseSmoothTime  { get; set; } = 0.05f;
    public float PlayerGrabMaxSpeed         { get; set; } = 800f;
    // Throw-speed cap straight BACKWARD (GrabAction.ThrowVelocity blends the two by angle):
    // enough to swap sides, not enough to ring someone out off the ledge at your back.
    public float PlayerGrabBackThrowSpeed   { get; set; } = 250f;
    public float PlayerGrabCatchSpeed       { get; set; } = 40f;
    public float PlayerGrabChaseMaxSeconds  { get; set; } = 0.25f;
    public float PlayerGrabSwipeSmoothing   { get; set; } = 0.35f;
    public float PlayerGrabMaxAccel         { get; set; } = 30000f;

    // ── Launch decay (Physics/Launch.cs) ─────────────────────────────────────────────
    // px/s² a launch bleeds off at, on top of gravity and air drag. Stopping distance
    // from speed v is v²/(2·decay): at 1500, the whip's ~770 px/s sweet spot coasts
    // ≈200 px of launch, an 800 px/s throw ≈210 px. 0 = off (plain velocity, the
    // pre-launch behavior). Sim-affecting; hot-reload is gated off in multiplayer.
    public float WhipKickLaunchDecay        { get; set; } = 400f;    // was 1500: bled out in 0.13s / 12px (todo H)
    public float ThrowLaunchDecay           { get; set; } = 1500f;
    // Restitution a thrown body meets terrain with (Launch.Bounce): a throw into the
    // floor pops the victim back up for the follow-up (2026-11-05). 0 = the body's own 0.35.
    public float ThrowLaunchBounce          { get; set; } = 0.7f;

    // ── Stab striker (StabAction primary box, Collision mode) ──────────────────────
    // A heavy, slow virtual striker: Δv on the target = (1+e)·u·ms/(ms+mt), which tends
    // to (1+e)·u as StabStrikeMassScale grows — the target can't be pushed much past the
    // striker's own speed. Keep StabStrikeSpeed comfortably above the stun line's
    // equivalent (dv 210 ⇒ ≈215 here) or the stab stops stunning. StabMinLaunch is the
    // connect floor; it adds on top of a target's velocity, so it pokes through the cap.
    // The launch carries StabLaunchImpactMass × the victim's impact mass (fading with
    // it), so a stabbed body breaks walls as if heavier; the low decay keeps the velocity
    // essentially "real".
    public float StabStrikeSpeed            { get; set; } = 380f;
    public float StabStrikeMassScale        { get; set; } = 8f;
    public float StabRestitution            { get; set; } = 0.1f;
    public float StabMinLaunch              { get; set; } = 60f;
    // Sticky stab: the thrust catches what it hits and carries it on the tip for the rest
    // of the active window, then throws it (Hitbox.Stick). Off = the old stab, which
    // launches at StabStrikeSpeed on contact. While carrying, StabStrikeSpeed is only the
    // contact's STRENGTH (armor, recoil); the victim moves at the tip's real velocity,
    // and leaves at StabThrowSpeed along the thrust, on top of the attacker's own.
    public bool  StabSticky                 { get; set; } = true;
    public float StabThrowSpeed             { get; set; } = 320f;   // on the flat: ~9 tiles for a quick stab, ~25 for a perfect one
    public float StabLaunchDecay            { get; set; } = 100f;
    public float StabLaunchImpactMass       { get; set; } = 4f;
    // Restitution the stab's victim meets a wall with (Launch.Bounce): the wall slam pops
    // them back out toward the attacker rather than pinning them (2026-11-05).
    public float StabLaunchBounce           { get; set; } = 0.4f;
    // The held victim's own steering (GrabbedState): a flat push along their held
    // direction, px/s². Limited by construction — the hold's tracker absorbs it, so in
    // the hold it shifts the victim by ≈ accel·(PlayerGrabSmoothTime/2)² (≈10px at
    // 6000): a wriggle against the grip, not an escape. 0 = no control.
    public float PlayerGrabbedDriftAccel    { get; set; } = 6000f;

    // Water physics & swimming (Physics/FluidForces.cs, Character/Movement/SwimmingState.cs).
    // A character hovers at neutral buoyancy once WaterNeutralSubmersion deep (gravity
    // ramps back in above it, so an idle swimmer floats head-out); high drag and modest
    // thrust make swimming sluggish. Up/Down/Left/Right swim; Space is a jump only
    // (WaterJumpState: bank hop, floor push-off, or the cooldown-gated water double jump).
    public float WaterBuoyancy              { get; set; } = 1.0f;
    public float WaterNeutralSubmersion     { get; set; } = 0.70f;
    // Buoyancy of non-character dynamic bodies (< 1: they sink gently).
    public float WaterObjectBuoyancy        { get; set; } = 0.82f;
    public float WaterLinearDrag            { get; set; } = 6.0f;
    public float WaterQuadraticDrag         { get; set; } = 0.06f;
    public float WaterCurrentAccel          { get; set; } = 160f;
    public float WaterSwimAccel             { get; set; } = 230f;
    public float WaterMaxSwimSpeed          { get; set; } = 42f;
    public float WaterSwimUpAccel           { get; set; } = 285f;
    public float WaterMaxSwimUpSpeed        { get; set; } = 46f;
    public float WaterDiveAccel             { get; set; } = 220f;
    public float WaterMaxDiveSpeed          { get; set; } = 46f;
    // Bank hop: one-shot launch onto a 1-tile shoreline bank, plus a hold force while
    // Space stays held (up to the max hold time).
    public float WaterSurfaceHopSpeed       { get; set; } = 155f;
    public float WaterSurfaceHopHoldForce   { get; set; } = -600f;
    public float WaterSurfaceHopMaxHoldTime { get; set; } = 0.12f;
    // Floor push-off: Space with an underwater floor underfoot. No cooldown.
    public float WaterFloorPushSpeed        { get; set; } = 155f;
    public float WaterFloorPushHoldForce    { get; set; } = -420f;
    public float WaterFloorPushHorizBoost   { get; set; } = 55f;
    public float WaterFloorPushMaxHoldTime  { get; set; } = 0.13f;
    // Water double jump: Space mid-water, gated by its own cooldown (not HasDoubleJumped).
    public float WaterDoubleJumpSpeed       { get; set; } = 96f;
    public float WaterDoubleJumpHoldForce   { get; set; } = -320f;
    public float WaterDoubleJumpHorizScale  { get; set; } = 0.50f;
    public float WaterDoubleJumpMaxHoldTime { get; set; } = 0.11f;
    public float WaterDoubleJumpCooldown    { get; set; } = 0.95f;
    // DashState in water: cooldown before HasDashed refreshes, and a burst-speed scale
    // (drag already slows the burst).
    public float WaterDashCooldown          { get; set; } = 0.85f;
    public float WaterDashSpeedScale        { get; set; } = 1.0f;

    // Tree trunks on z = -1 (Character/Movement/ZClimbStates.cs, D5). The slide clings
    // with Up (vy braked to 0, never climbs), slides slowly when neutral or pressing toward
    // the trunk, fast with Down (FastSlideTerminalSpeed). Rates are 1/s.
    public float ZTrunkSlideTerminalSpeed   { get; set; } = 32f;
    public float ZTrunkSlideResponse        { get; set; } = 10f;
    public float ZTrunkClingDrag            { get; set; } = 14f;
    public float ZTrunkHorizontalDrag       { get; set; } = 8f;
    // Pull toward the trunk's center while clinging, px/s² per px.
    public float ZTrunkCenteringStiffness   { get; set; } = 40f;
    // Space off a trunk: a sideways kick in the held direction, or (Up / no direction)
    // a vertical jump-climb steered toward the trunk above. Both hold like WallJump.
    public float ZTrunkWallJumpVelX         { get; set; } = 145f;
    public float ZTrunkWallJumpVelY         { get; set; } = -132f;
    public float ZTrunkClimbJumpVelY        { get; set; } = -138f;
    public float ZTrunkClimbFollowGain      { get; set; } = 6f;
    public float ZTrunkJumpCooldown         { get; set; } = 0.10f;

    public float PeelWeight(TileType t) => t switch
    {
        TileType.Stone or TileType.Cobblestone or TileType.Brick
            or TileType.Ore or TileType.Magma or TileType.Glowstone or TileType.Doorframe => PeelWeightStone,
        TileType.Wood or TileType.Planks      => (PeelWeightStone + PeelWeightDirt) * 0.5f,
        TileType.Dirt or TileType.Mud         => PeelWeightDirt,
        TileType.Sand or TileType.Gravel      => PeelWeightSand,
        TileType.Hardened or TileType.Root
            or TileType.Obsidian              => PeelWeightHardened,
        _                                     => PeelWeightFoam,
    };

    private static MovementConfig _current = new MovementConfig();
    
    [JsonIgnore]
    public static MovementConfig Current => _current;

    public static void Load(string path)
    {
        try
        {
            using var stream = TitleContent.TryOpenRead(path);
            if (stream == null)
            {
                // Say so. This config is sim-affecting, so a peer that silently falls
                // back to defaults desyncs from one that loaded the file — immediately
                // and permanently, since even the resting Y differs. That failure used
                // to be completely quiet, which made it near-impossible to diagnose from
                // the symptom (see the notes on Simulation.Checksum's desync guard).
                Console.WriteLine($"[MovementConfig] {path} not found — running on DEFAULT " +
                                  "movement tuning. In multiplayer this WILL desync unless " +
                                  "every peer is missing it too.");
                // On desktop, seed an editable copy next to the binary so dev hot-reload
                // has something to watch. On web (TitleContainer-only), Save will no-op
                // via its own try/catch; defaults stay in effect.
                Save(path);
                return;
            }
            var options = new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            _current = JsonSerializer.Deserialize<MovementConfig>(stream, options) ?? new MovementConfig();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MovementConfig] Load failed: {ex.Message}");
        }
    }

    public static void Save(string path)
    {
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(_current, options);
            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MovementConfig] Save failed: {ex.Message}");
        }
    }
}