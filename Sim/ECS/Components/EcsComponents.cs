using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Live-only components that wrap the existing OO objects so the World can own
// identity + iteration without decomposing them (Plans/ECS_MIGRATION_PLAN.md,
// Phase 2). Each holds a class reference, so these stores are marked live-only on
// the World (never value-snapshotted) and rebuilt from rehydrated entities on
// restore. Decomposition into fine-grained value components is a later phase.

// Every physical entity (players + entities) carries one. PhysicsWorld.StepSwept
// iterates the store of these instead of a List<PhysicsBody>.
public struct PhysicsBodyComponent { public PhysicsBody Body; }

// Non-player hittable/AI entities (enemies, projectiles, props).
public struct EntityRef { public Entity Obj; }

// Player characters (primary + secondaries).
public struct PlayerRef { public PlayerCharacter Obj; }

// ── Snapshotted value components (Plans/ECS_MIGRATION_PLAN.md, Phases 4-6) ────────
// Unlike the live-only refs above, these hold pure value data and ARE captured by the
// World snapshot. The live OO objects (Entity/PlayerCharacter) remain the behavioral
// homes and authority during a Step; these components mirror their serializable state
// and are synced to/from the objects only at snapshot boundaries (CaptureState /
// RestoreState). This is what makes the World snapshot the single rollback substrate
// while keeping PhysicsBody — and the FSM-bearing entities — as classes.

// A body's pose + kinematics + maintained (hard) contacts. Carried by every physical
// entity (entities now; players in Phase 5). The Maintained contact array holds class
// refs that are deep-copied in place, so its store registers a Cloner (see
// World.SetCloner + BodyState.DeepCopy) — a shallow array copy would alias the live
// body's contacts into the snapshot.
public struct BodyStateComp { public BodyState State; }

// A bundled fighter brain's memory (Plans/FIGHTER_DESIGN_PLAN.md §5.2). Controllers
// are shared flyweights with no per-entity fields, so the only place a brain may
// keep a timer or a mode is here, on the entity, where it snapshots as a flat
// value copy. Fixed-size on purpose: four floats and two ints is a timer, a mode,
// a remembered position and a counter, and anything richer wants a real component.
public struct BrainScratch
{
    public float F0, F1, F2, F3;
    public int   I0, I1;
}

// A fighter's recent views of its target, newest first, for reaction latency
// (FIGHTER_DESIGN_PLAN §16): FighterSenses serves the entry ReactionFrames back. Fixed
// eight slots as plain fields so the snapshot stays a flat value copy; Count is how many
// are filled, Head the index of the newest.
public struct TargetHistory
{
    public const int Capacity = 8;
    public EnemyTarget T0, T1, T2, T3, T4, T5, T6, T7;
    public int Head, Count;

    public void Push(in EnemyTarget t)
    {
        Head = (Head + 1) % Capacity;
        Set(Head, t);
        if (Count < Capacity) Count++;
    }

    // The view `back` frames ago (0 = newest). Clamped to what has been recorded, so a
    // fresh fighter with a long reaction time sees its oldest frame rather than nothing.
    public readonly EnemyTarget Back(int back)
    {
        if (Count == 0) return default;
        back = Math.Clamp(back, 0, Count - 1);
        return Get(((Head - back) % Capacity + Capacity) % Capacity);
    }

    private void Set(int i, in EnemyTarget t)
    {
        switch (i)
        {
            case 0: T0 = t; break; case 1: T1 = t; break; case 2: T2 = t; break; case 3: T3 = t; break;
            case 4: T4 = t; break; case 5: T5 = t; break; case 6: T6 = t; break; default: T7 = t; break;
        }
    }

    private readonly EnemyTarget Get(int i) => i switch
    {
        0 => T0, 1 => T1, 2 => T2, 3 => T3, 4 => T4, 5 => T5, 6 => T6, _ => T7,
    };
}

// What a fighter's senses last BOUGHT (FIGHTER_DESIGN_PLAN §16): an unpaid query
// returns these with their age instead of nothing, so an empty meter degrades a
// fighter's picture of the fight rather than blinding it.
public struct SenseMemory
{
    public EnemyTarget  Target;        // last paid exact read
    public int          TargetFrame;   // entity frame it was bought on (-1 ⇒ never)
    public TerrainProbe Probe;         // last paid probe
    public int          ProbeFrame;
    public int          ProbeDir;      // the direction it was asked for (+1 / -1)
    // The brain's seeded random stream (FighterSenses.Random): one 64-bit xorshift
    // state, seeded by the bout (FighterArena) or lazily from the entity id. Lives here
    // so a rollback rewinds the stream with everything else; 0 = not seeded yet.
    public ulong        Rng;
}

// Everything an Entity needs snapshotted EXCEPT its body pose (BodyStateComp) and its
// EntityId (the World owns identity). Fields are unioned across entity types exactly
// like the old EntitySnapshot — an AIState int reused by Stalker/Turret, a HitId reused
// by every projectile — so one component covers the whole zoo. Kind is the rehydration
// discriminant (a despawned entity restored at an earlier frame must know which class
// to reconstruct); Polygon/Impact are the immutable construction inputs a Generic
// entity needs to rebuild its body. The subtype WriteState/ReadState hooks marshal
// their own fields into/out of this struct (same field names the old EntitySnapshot
// had, so those hooks are unchanged save the parameter type).
public struct EntityData
{
    public EntityKind Kind;

    // Entity base
    public float   Health;
    public float   MaxHealth;
    public float   Mass;
    public float   GravityScale;
    public Color   Color;
    public Faction Faction;
    public int     Team;      // Entity.Team (FIGHTER_DESIGN_PLAN §5.3)

    // Render-only hit-feel stamp (Plans/HIT_FEEL_PLAN.md) — mirrors CombatState's
    // LastHit* fields on PlayerCharacter. HitGeneration advances once per landed
    // hit (deterministic under replay: OnHit is called the same number of times
    // for the same input sequence), which is all HitFeelSystem needs to edge-detect
    // a new hit without a frame counter of its own.
    public int     HitGeneration;
    public float   LastHitImpulse;
    public Vector2 LastHitDir;
    public float   LastHitStopSeconds;

    // Entity hitstop body hold (see Entity._hitstopFrames).
    public int     HitstopFrames;
    public bool    HoldingBody;
    public Vector2 HeldVelocity;
    public int     StuckHitId;

    // Immutable construction inputs (rebuild a Generic entity's body + visual on rehydrate).
    public Polygon      Polygon;
    public ImpactDamage Impact;
    public Sprite       Sprite;

    // Projectile base
    public float Age;
    public float Lifetime;

    // AI (Stalker / Turret / EnemyEntity movement-FSM index).
    public int     AIState;
    public float   StateTime;
    public int     Facing;
    public Vector2 Aim;
    // EnemyMovementVars.SavedGravityScale: the GravityScale a movement state (cling)
    // took off the entity on Enter and owes back on Exit. Snapshotted because a
    // restore mid-state otherwise hands Exit a zero, and the enemy stays weightless.
    public float   SavedGravityScale;

    // EnemyEntity action-FSM (ActionIdx == -1 ⇒ no action active).
    public int   ActionIdx;
    public float ActionTime;
    public int   LockedFacing;
    // The action's Committed flag (movement lock). Snapshotted, not derived: a Contact
    // touch runs uncommitted so flight survives the hit, and a restore that re-derived
    // "committed = has an action" froze a body that was moving in the live run — the
    // wave-3 rollback divergence (FighterRollbackKillTests).
    public bool  ActionCommitted;

    // Target memory, for enemies whose blueprint sets TargetMemory (see
    // EnemyEntity). LastSeenPos is the last player position the enemy actually had
    // line of sight to and LastSeenAge is seconds since — negative means "never
    // looked", which is the seed sentinel. Snapshotted because it is the only thing
    // that makes an out-of-sight enemy's aim a function of history rather than of
    // the current frame: restore it wrong and a rollback replays the same frames
    // with a different target.
    public Vector2 LastSeenPos;
    public float   LastSeenAge;

    // The target EnemyEntity chose last frame (a player's or an entity's World id;
    // None before the first choice). Snapshotted so target stickiness survives a
    // rollback: the choice is a function of this plus the current positions, and
    // restoring positions without it would let a replay pick a different opponent.
    public EntityId TargetId;

    // Fighter runtime state (Plans/FIGHTER_DESIGN_PLAN.md §5.2, §6). Scratch is the
    // bundled brain's memory; Energy / EnergyMax the per-entity meter. Regen is a
    // blueprint constant, rebuilt on rehydrate, so it has no slot.
    public BrainScratch Scratch;
    public float        Energy;
    public float        EnergyMax;
    // Fighter perception (FIGHTER_DESIGN_PLAN §16): the target views the senses serve
    // from, and what was last paid for.
    public TargetHistory Targets;
    public SenseMemory   Senses;
    // EnemyEntity's own Update counter. Brains derive time from it (PatrolController's
    // square wave) and the sense memory stamps reads with it, so it has to rewind with
    // everything else — it did not before §16, which was a latent rollback divergence
    // for every patrolling bird.
    public int           EnemyFrame;

    // Projectile subtype state
    public int                 HitId;
    public float               ProjDamage;  // EnergyBall / RailBolt: per-hit body damage handed in by the spawning ActionSpec
    public bool                Exploded;    // FighterMine
    public float               MineRadius;  // FighterMine: blast reach (px)
    public float               MineArm;     // FighterMine: arming delay (s)
    public float               MineFuse;    // FighterMine: fuse (s)
    public bool                Detonated;   // LobbedArea
    public int                 Budget;      // LobbedArea
    public TileType            TileType;    // LobbedArea + MassBall + PullPoint (orb material)
    public float               BuildMass;   // MassBall — remaining mass to leak
    public bool                BallArmed;   // MassBall — has left the solid it launched from (walls stop it from here on)
    public bool                BallCrystal; // MassBall — a crystal wave (todo.txt #7): commits become crystals

    // PullPointEntity + the ball it spawns (Plans/BLOCK_THROW_PLAN.md). The peel group
    // itself is the sparse PeelGroupComp. LinkedId is the point→ball / ball→point
    // cross-reference (an id, never an object — objects are replaced on rehydrate).
    public bool     Driven;       // point: the owning BlockGrabAction still drives it
    public Vector2  TargetPos;    // point: action-written each driven frame (kernel / spring endpoint)
    public Vector2  OwnerPos;     // point: action-written each driven frame (reach origin)
    public Vector2  SwipeVel;     // point: live EMA of cursor world velocity (auto-throw launch)
    public float    HandoffTime;  // point: seconds since the action released it
    public EntityId LinkedId;     // point: its ball; ball: its point
    public bool     Tracking;     // ball: still following the point (gravity off, no hurtbox)
    public int      HarvestBlocks;// ball: blocks at break-out (Budget is what's left)
    public int      ChargedBlocks;// ball: how many of those were charged tiles (blast scaling)
    public bool     ContactPending; // ball: its sensor touched something (IContactSensor) — burst next update
    public bool     ContactBody;    // ball: …and it was a body, not terrain
    public Vector2  ContactVelocity;// ball: velocity at the touch (aims the core hit)
    public float    CarryTime;    // ball: seconds held while the point was driven (dissipation clock)
    public Vector2  SpawnPos;     // ball: world point where the clod broke out (control-zone anchor)
    public bool     CraterGrace;  // ball: brief terrain-sensor grace while leaving its own break-out crater
    public float    ChaseTime;    // ball: seconds chasing a released point (detach cap)
    public ClodShapeMask ClodShape; // ball: 16x16 post-CA shape mask derived from pulled blocks
    public float    ClodSpinAngle;// ball: deterministic roll angle (shared by sensor polygon & sprite)
    public EntityId ThrowerId;    // ball: entity that threw it (for post-throw self-harm targeting)
    public bool     SelfHarmArmed;// ball: true once clear of thrower following the initial throw

    // Lava burn cadence cooldown for non-player entities.
    public int      LastLavaFrame;

    // Diving/flocking bird runtime state (Entities/Enemies/Types/DiveBirdEnemy.cs).
    public DiveBirdData DiveBird;

    // Plants (Entities/Plants/PlantEntity.cs): every rollback-varying field of a plant,
    // in its own block rather than squatting on the projectile slots above.
    public PlantData Plant;

    // Tutorial props (Entities/Tutorial/): every rollback-varying field of a prop. Slot
    // meanings are per kind and documented on each class.
    public TutorialData Tutorial;

    // SpringDummy (Entities/SpringDummy.cs): anchor, bag spring state, break/rebuild clock.
    public SpringDummyData SpringDummy;
}

// Rollback-snapshotted state for DiveBirdEnemy (swarming/hovering, windup, swooping dive, swatted/dying tumble).
public struct DiveBirdData
{
    public byte    Mode;            // 0=Swarm, 1=Windup, 2=Dive, 3=Swatted, 4=Dying
    public byte    Flags;           // bit 0 = OneHitKill, bit 1 = ExplosiveDive, bit 2 = HighDive
    public int     ModeFrames;      // frames spent in current mode
    public int     DiveCooldown;    // frames remaining before eligible to dive again
    public int     DiveHitId;       // HitId for the active swoop hitbox
    public int     PatrolDir;       // -1 or +1 horizontal patrol heading
    public float   FlapPhase;       // continuous wingbeat phase (radians)
    public float   FlapSpeed;       // current wingbeat angular rate (rad/s)
    public float   AltitudeOffset;  // deterministic per-bird preferred height above target
    public float   PatrolSpan;      // deterministic per-bird horizontal patrol half-width
    public Vector2 DiveStart;       // world position where the swoop arc began
    public Vector2 DiveTarget;      // locked target point (nadir of swoop arc)
    public Vector2 DiveExit;        // recovery point on the far upswing of the arc
    public float   DiveAngle;       // chosen approach angle in radians below horizontal (0 = flat skim, up to ~0.58 rad)
    public float   DiveArcPos;      // arc-length progress (px) along the current 3-phase swoop curve
    public float   TumbleSpin;      // visual spin angle while swatted or dying
}

// Everything a PlayerCharacter needs snapshotted EXCEPT its body pose (BodyStateComp)
// and EntityId — the player-side analogue of EntityData. Carried by the primary and
// every secondary player. The two FSMs are registry indices (flyweight states built in
// a fixed order, so an index is stable across snapshot/restore); per-activation data
// rides in the MovementVars/ActionVars value structs; the helper objects are
// deep-copied. Because several members are reference types whose state matters
// (history int[]s, the intent array, the cloned abilities), the
// store registers a Cloner (DeepCopy) so capture/restore never alias the live player.
public struct PlayerData
{
    public float Health;
    public float HitInvulnRemaining;
    public int   LastCrushFrame;
    public int   LastWavePinFrame;   // wall-pin crush re-bill cooldown (PlayerCharacter)
    public int   LastLavaFrame;      // lava burn tick cooldown (PlayerCharacter)
    // Last frame ANY HP was lost (hit or crush) — anchors the out-of-combat regen
    // delay, so it has to survive a rollback like LastCrushFrame does.
    public int   LastDamageFrame;
    public int   Frame;

    // FSM current selection + history rings, as registry indices.
    public int   StateIndex;
    public int   ActionIndex;
    public int[] StateHistory;
    public int[] ActionHistory;
    public int   HistoryHead;
    public int   ActionHistoryHead;

    // Per-activation FSM data (pure value structs).
    public MovementVars MoveVars;
    public ActionVars   ActionVars;

    // Helper objects (deep-copied — see DeepCopy).
    public PlayerAbilityState Abilities;
    public InputParserState   Parser;    // pure value struct
    public ActionIntent[]     Intents;

    // Player-local selection.
    public TileType ActiveBlockType;
    // Seed bar (Plans/PLANT_SEEDS_PLAN.md §3): which bar the number row drives, and the
    // seed picked on it. Both survive a swap and ride the snapshot like ActiveBlockType.
    public bool     SeedBarActive;
    public SeedKind SelectedSeed;
    // The seed-crouch latch (PlayerCharacter.SeedCrouchRequested): this RMB hold's cell.
    public bool     SeedCrouchLatched;
    public Point    SeedCrouchCell;

    // Deep-copy the reference members so a captured/restored PlayerData never shares
    // mutable state with the live player or with another (repeated-restore) copy. Value
    // fields — including the pure-value InputParserState/MoveVars/ActionVars — copy with
    // the struct itself.
    public readonly PlayerData DeepCopy()
    {
        var c = this;
        c.StateHistory  = (int[])StateHistory?.Clone();
        c.ActionHistory = (int[])ActionHistory?.Clone();
        c.Intents       = (ActionIntent[])Intents?.Clone();
        c.Abilities     = Abilities?.Clone();
        return c;
    }
}
