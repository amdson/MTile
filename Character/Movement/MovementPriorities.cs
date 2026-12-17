namespace MTile;

// Single source of truth for movement-state arbitration priorities.
//
// Selection model (see PlayerCharacter.Update): every frame, each registered state
// whose CheckPreConditions passes is a candidate. The highest-PassivePriority
// candidate replaces the current state iff its Passive STRICTLY exceeds the current
// state's Active:
//
//     candidate replaces current  ⟺  candidate.PassivePriority > current.ActivePriority
//
//   - Passive = the strength of a state's bid to take over (how assertively it
//     preempts whatever's running).
//   - Active  = a state's resistance to being taken over once it IS running.
//
// A high Active with a low Passive (the jump family) means "hard to interrupt while
// active, but doesn't aggressively grab control" — it only fires from a deliberate
// trigger in its precondition. Equal Active==Passive (the free/ground states) means
// "as easy to leave as to enter". Ties between equal-Passive candidates break by
// registration order in PlayerCharacter's _stateRegistry (first-found wins).
//
// Bands (Passive unless noted):
//   free / ground     0–20   Falling, Standing, Crouched, WallSlide, Dropdown
//   stun              25     StunnedState (preempts free air, NOT active jumps)
//   climb band        29     Parkour/Mantle/ArcJump's feasibility-triggered bid
//   jump passives     30–48  the launch family's bids (low — trigger-driven)
//   holds             42–44  LedgeGrab / LedgePull / LedgeJump's bid
//   launch actives    50–60  jump family's resistance-while-active
//   grabbed           70     GrabbedState — someone else's hold beats everything
public static class MovementPriorities
{
    // Grabbed: another player's grab field holds this body (Combat.GrabbedActive). Above
    // every other band, Passive included, so the hold takes over even mid-jump: a
    // jump's own forces (and the fold states' hover/landing catch) would otherwise
    // fight the carry and cushion every throw. Leaves the moment the flag lapses.
    public const int GrabbedActive  = 70;
    public const int GrabbedPassive = 70;

    // Free / passive (Active == Passive: trivially enter and leave).
    public const int FallingActive    = 0;
    public const int FallingPassive   = 0;
    public const int StandingActive   = 10;
    public const int StandingPassive  = 10;
    public const int CrouchedActive   = 15;
    public const int CrouchedPassive  = 15;
    // Swimming: active while meaningfully submerged in water (SwimmingState). Above the
    // dry-land free/ground states so being submerged switches cleanly to water controls
    // (an underwater floor never walks). WallSlide/Dropdown and the dry jumps are kept
    // out by SwimmingState.Suppresses; ledge grabs, mantles, dashes and combat reactions
    // still win by priority.
    public const int SwimmingActive   = 18;
    public const int SwimmingPassive  = 18;
    public const int WallSlideActive       = 20;
    public const int WallSlidePassive      = 20;
    // Wet wall-slide (SwimmingState.cs): sliding/gripping a waterfall cliff or tall submerged
    // wall while in water. Same 20/20 band as WallSlide so pressing into a cliff face in a
    // waterfall cleanly preempts Swimming (18) and enables WallJumping (45) up the cascade.
    public const int WaterWallSlideActive  = 20;
    public const int WaterWallSlidePassive = 20;
    // Dropdown: hold Down on the edge of a platform → slip off. Preempts Standing/Crouched;
    // preempted by jumps (so Space mid-drop still launches), LedgeGrab (grab a ledge on the way down),
    // and Guided states.
    public const int DropdownActive   = 20;
    public const int DropdownPassive  = 20;

    // Trunk slide (ZClimbStates.cs): cling to / slide down a z = -1 trunk. Passive 20 like
    // WallSlide, registered after it, so a real wall wins the entry tie. Active 19, one
    // under WallSlide's Passive, so a real wall also takes over a slide already running.
    public const int ZTrunkSlideActive  = 19;
    public const int ZTrunkSlidePassive = 20;

    // Terrain-carried: the body is being displaced by growing terrain with a real
    // horizontal component (mass sweeping the player, not just a floor rising —
    // pure vertical lift stays Standing's). Environmental like Dropdown, one notch
    // above it: preempts the whole free/ground band, but loses to stun (25 — hits
    // win), the climb assists (29 — a vault over the crest still fires), and every
    // deliberate jump (30–48 — jumping out of the wave is the payoff move).
    // Active == Passive: as easy to leave as to enter; it holds only while the
    // push itself persists (CheckConditions).
    public const int TerrainCarriedActive  = 22;
    public const int TerrainCarriedPassive = 22;

    // Stun: heavy-hit lock-out. Preempts the free/ground band so the muted air-control
    // profile applies on a stun-flagged hit, but its Passive (25) sits BELOW the active
    // jumps (50+) — a player hit mid-jump finishes the arc, entering Stunned only once
    // Falling takes over. See StunnedState.
    public const int StunnedActive  = 25;
    public const int StunnedPassive = 25;

    // Tumble: airborne heavy-hit launch (COMBAT_FEEL_PLAN Phase 4). Active 51 keeps
    // it in the launch band — once launched, Falling/WallSlide/ledge-grabs can't
    // steal the body (and those grabs are capability-blocked during the disadvantage
    // window anyway). Passive 26 sits just above StunnedState (25) so a grounded
    // stun that gets knocked airborne flips into Tumble, while staying below the
    // active jumps (50+) so a player hit mid-jump finishes the arc before tumbling.
    public const int TumbleActive  = 51;
    public const int TumblePassive = 26;

    // The climb family (Parkour/ArcJump/Mantle) — AUTOMATIC maneuvers,
    // triggered by feasibility, never by a button. Their Passive (29) sits below
    // every deliberate launch's Passive (Jump 30, RunningJump 35, DoubleJump 40,
    // WallJump 45, CoveredJump 48) so a player's own input ALWAYS wins the
    // same-frame race at a lip: press jump at a step and you jump, the assist
    // yields. (The old 46/46 values claimed "< 50 so jumps preempt" — but
    // preemption compares the candidate's PASSIVE to the current ACTIVE, and
    // the jump family's passives are 30–48: climbs were in fact unbeatable.)
    // Passive 29 still outbids every free state (Standing 10, Crouched 15,
    // WallSlide/Dropdown 20) and the stun band's passives (25/26). Active 29
    // too: a deliberate launch overrides a COMMITTED vault as well — mid-arc
    // the contact context picks the jump (WallJump beside the step face,
    // DoubleJump once airborne — vault entry re-arms it, CoveredJump under a
    // low ceiling, the ground jumps while the probe still binds). The holds
    // band (42–44) only bids on deliberate Up/Down edges, and the stun band
    // (25/26) still cannot break a committed arc.
    public const int ClimbActive  = 29;
    public const int ClimbPassive = 29;

    // StairClimb (Character/Movement/StairClimbState.cs): a regular flight of one-riser
    // steps is one fold climb, not a chain of vaults. Same band as the climb family —
    // every deliberate launch (30+) still overrides it, stun (25) still can't — and the
    // SAME numbers as Parkour on purpose: when both bid at the first riser the tie goes to
    // registration order, and StairClimb is registered before the vaults. Once active its
    // 29 keeps the vaults (Passive 29, not > 29) from stealing the flight riser by riser.
    public const int StairClimbActive  = 29;
    public const int StairClimbPassive = 29;

    // Holds.
    public const int LedgeGrabActive  = 42;
    public const int LedgeGrabPassive = 42;
    public const int LedgePullActive  = 43;
    public const int LedgePullPassive = 43;
    // LedgeJump: launches off a gripped corner. Passive 44 preempts the hang (Active 42)
    // and the pull (Active 43) on a jump press, but stays below WallJump's Passive
    // (45) so a same-frame Space+away still wins the bail-out. Active 55 is in the
    // launch band — Falling/Stunned/DoubleJump can't steal it mid-launch.
    public const int LedgeJumpActive  = 55;
    public const int LedgeJumpPassive = 44;

    // Launches (jump family) — high Active (hard to interrupt while airborne), low
    // Passive (only fire from a deliberate trigger in their preconditions).
    public const int JumpActive       = 50;
    public const int JumpPassive      = 30;
    public const int RunningJumpActive  = 55;
    public const int RunningJumpPassive = 35;
    // Covered jump (partial-overhang exit). Passive sits above the climb band (29) so
    // that "hold jump + walk toward an overhang edge" goes to the covered jump rather than the duck,
    // and above RunningJump's 35 so a fast run into a low overhang slides out and then jumps rather
    // than jumping straight into the slab.
    public const int CoveredJumpActive  = 52;
    public const int CoveredJumpPassive = 48;
    // WallJump: Passive 45 strictly above DoubleJump's 40 — when both could fire (near a
    // wall, jump tapped, double-jump still available), WallJump wins outright; DoubleJump
    // fires only when no wall is detected. Its 45 is for bailing out of holds (LedgeGrab 42,
    // LedgePull 43) and vaults (29); it never outbids a ground jump, because it does not bid
    // while the body stands on ground or a stair tread (JumpingState.HasGroundSource).
    public const int WallJumpActive   = 50;
    public const int WallJumpPassive  = 45;
    // Trunk jump (ZClimbStates.cs): Space off a trunk slide. Passive 44 outbids the slide
    // and DoubleJump (40), stays under WallJump (45, a real wall wins) and Dash (56), and
    // under every launch's Active (50+), so it never cuts into a running jump. Active 50
    // like WallJump.
    public const int ZTrunkJumpActive  = 50;
    public const int ZTrunkJumpPassive = 44;
    // DoubleJump never outbids a ground jump despite 40 > 30: it is not a rival bid at
    // all, because its precondition is the exact complement of JumpingState's launch
    // source (ground, stair tread, or gripped corner — JumpingState.HasLaunchSource).
    public const int DoubleJumpActive  = 60;
    public const int DoubleJumpPassive = 40;

    // WaterJump (SwimmingState.cs): Space while swimming — floor push-off, bank hop, or
    // the cooldown-gated water double jump. Passive 41 outbids Swimming (18) and only
    // bids out of SwimmingState, so it never steals a dry jump; it stays below Dash's
    // 56 so Shift+Space still dashes. Active 48 holds it through its short, time-bounded
    // hold window.
    public const int WaterJumpActive  = 48;
    public const int WaterJumpPassive = 41;

    // Air dash (DashState): the Shift+Space chord. Passive 56 clears every launch's
    // Active (Jump 50 … RunningJump/LedgeJump 55), so the chord fires out of any jump —
    // including one frame into the ground take-off it started — and out of the holds
    // and wall slide. Active 60 keeps everything but Grabbed (70) from stealing the
    // burst; hits end it through its own CheckConditions, not a priority race.
    public const int DashActive  = 60;
    public const int DashPassive = 56;
}
