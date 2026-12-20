using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Generic, hittable, configurable non-player entity. One class covers balloons,
// balls, and future combat targets — behavior is parametrized via Mass, GravityScale,
// Health, Color rather than via subclasses. Subclasses come back when something
// genuinely diverges (an enemy with AI, a projectile that fires hitboxes).
//
// IHittable contract:
//   * Faction filters self-damage at the CombatSystem level.
//   * PublishHurtboxes broadcasts a single body-bounds hurtbox each frame.
//   * OnHit applies damage and knockback; CombatSystem already deduped per HitId.
public class Entity : IHittable
{
    public PhysicsBody Body;
    public float Health;
    public float MaxHealth;
    // Higher mass = less knockback (target.Velocity += impulse / Mass). Mass ≤ 0
    // is treated as immovable (no knockback applied).
    public float Mass         = 1f;
    // 1 = full gravity, 0 = none (floating), 0.5 = half. PreStep adds a counter-force
    // to the global gravity so we don't have to touch PhysicsWorld.
    public float GravityScale = 1f;

    // Nailed to the spot. Not "heavy", not "weightless" — a rooted body does not move,
    // and the two halves of that have to travel together, which is why this is a
    // property rather than a field anyone can set half of:
    //
    //   * PreStep zeroes Velocity and cancels gravity every frame. It runs immediately
    //     before PhysicsWorld.StepSwept, downstream of knockback, force fields and the
    //     entity's own Update, so it catches every writer without any of them knowing.
    //   * IgnoreTiles takes the depenetration solver out of the loop, which is the one
    //     mover PreStep cannot get in front of — it runs INSIDE StepSwept. Without it a
    //     player who builds a block into a rooted body still shoves it out of the wall.
    //
    // Position is therefore constant from spawn. That is what keeps this off the
    // snapshot: there is no anchor to remember, because a body that is never integrated
    // has nothing to drift from. Mass is a separate question and still worth setting —
    // it is what keeps the hit-feel stamp (LastHitDir/LastHitImpulse) proportionate.
    public bool Rooted
    {
        get => _rooted;
        set
        {
            _rooted = value;
            if (value)
            {
                Body.IgnoreTiles   = true;
                Body.FluidResponse = FluidResponse.None;
            }
        }
    }
    private bool _rooted;
    public Color Color        = Color.White;
    public Faction Faction { get; set; } = Faction.Neutral;
    // Who this entity fights for (Plans/FIGHTER_DESIGN_PLAN.md §5.3). Enemies target
    // the nearest live candidate whose Team differs from theirs; Enemy-faction
    // hitboxes land on Enemy-faction hurtboxes only across a team line (CombatSystem).
    // Every entity defaults to Teams.Enemies, so the stock roster shares one team and
    // never turns on itself; a fighter's spawn assigns its own. Projectiles inherit
    // their spawner's. Snapshotted via EntityData.
    public int Team { get; set; } = Teams.Enemies;
    // Optional visual. When null, Game1 falls back to drawing the body polygon outline.
    public Sprite Sprite;

    // Stable identity for snapshot/restore (roadmap goal 4 §G). Assigned once by
    // Simulation when the entity is spawned, from a deterministic counter, so the
    // same entity carries the same id across a snapshot/restore round-trip — which
    // is what lets the combat dedupe table be snapshotted by id (see CombatSystem).
    public EntityId Id { get; set; }

    // Render-only hit-feel stamp (Plans/HIT_FEEL_PLAN.md) — same "stamp advances,
    // HitFeelSystem edge-detects" contract as CombatState.LastHit* on PlayerCharacter,
    // just keyed on a per-hit counter instead of a frame number since a bare Entity
    // has no frame clock of its own. Set by OnHit below; snapshotted in
    // CaptureState/RestoreState so a rollback restore can't hand HitFeelSystem a
    // stale direction/impulse for a hit that's about to be replayed differently.
    // HitGeneration doubles as the white-flash stamp (Drawing/HitFlash.cs).
    public int     HitGeneration;
    public float   LastHitImpulse;
    public Vector2 LastHitDir;
    // Hitstop this hit earned (0 = light); HitFeelSystem shakes off it.
    public float   LastHitStopSeconds;

    // Hitstop (same curve and body hold as CombatState's): a landed hit parks the body
    // for a few frames — velocity stashed, zeroed, gravity cancelled in PreStep — then
    // hands the knockback back, so the freeze reads as a freeze instead of the target
    // already sliding away during it. Counted in frames because an Entity has no frame
    // clock. Snapshotted via EntityData.
    private int     _hitstopFrames;
    private bool    _holdingBody;
    private Vector2 _heldVelocity;

    // Rollback-safe hitstop view for subtypes (backed purely by snapshotted fields above):
    // IsInHitstop is true while the upcoming PreStep will hold the body frozen; EffectiveVelocity
    // reads/writes the stashed launch velocity during hitstop hold or Body.Velocity otherwise.
    protected bool IsInHitstop => _hitstopFrames > 0;
    protected Vector2 EffectiveVelocity
    {
        get => _holdingBody ? _heldVelocity : Body.Velocity;
        set { if (_holdingBody) _heldVelocity = value; else Body.Velocity = value; }
    }
    // HitId of the sticky attack (Hitbox.Stick) this entity is stuck to; 0 = none.
    private int     _stuckHitId;
    // Last Simulation.Frame this entity took a lava burn tick (World/Fluids.cs).
    // Snapshotted via EntityData.LastLavaFrame.
    public  int     LastLavaFrame = -1000;

    public bool IsDead => Health <= 0f;

    // Concrete-type tag for rehydration (see EntityFactory.Rehydrate). The base
    // Entity (balloons/balls) reports Generic; each polymorphic subtype overrides.
    public virtual EntityKind Kind => EntityKind.Generic;

    public Entity(PhysicsBody body, float health)
    {
        Body      = body;
        Health    = health;
        MaxHealth = health;
    }

    // Virtual so non-hittable helpers (a block-grab pulling point) can opt out — a
    // hurtbox is also what force fields act on, so "no hurtbox" means "not a target".
    public virtual void PublishHurtboxes(HurtboxWorld world)
        => world.Publish(new Hurtbox(Body.Bounds, Faction, Id));

    // What a hit divides its impulse by. Mass for everything except an enemy that
    // bought Armor — "mass that only counts for shoves" (FIGHTER_DESIGN_PLAN §3.2).
    protected virtual float KnockbackMass => Mass;

    public virtual Vector2 OnHit(in Hitbox hit, in Hurtbox _)
    {
        Health -= hit.BodyDamage;
        var res = HitResolver.Resolve(in hit, KnockbackMass, Body.Velocity);
        if (hit.Stick == StickPhase.Hold)
        {
            // Sticky contact: caught, not knocked away (OnStuck carries it from here).
            AddHeldOrLive(HitResolver.Stick(in hit, KnockbackMass, _holdingBody ? _heldVelocity : Body.Velocity));
            _stuckHitId = hit.HitId;
        }
        else if (hit.LaunchDecay > 0f)
        {
            // A decaying launch (Physics/Launch.cs), on whichever velocity is real.
            if (_holdingBody) LaunchSystem.Hit(Body, ref _heldVelocity, res.TargetDeltaV, hit.LaunchDecay, hit.LaunchImpactMass);
            else              LaunchSystem.Hit(Body, ref Body.Velocity, res.TargetDeltaV, hit.LaunchDecay, hit.LaunchImpactMass);
        }
        else if (_holdingBody) _heldVelocity += res.TargetDeltaV;
        else                   Body.Velocity += res.TargetDeltaV;

        // Keyed on the shared body-damage hitstop ladder (CombatState.HitstopSecondsForHit)
        // so both sides of a hit freeze for the exact same window. Immovable and rooted
        // bodies have nothing to hold; grab erosion returns 0.
        LastHitStopSeconds = CombatState.HitstopSecondsForHit(in hit);
        if (LastHitStopSeconds > 0f && Mass > 0f && !_rooted)
        {
            int frames = SimFrames.FromSeconds(LastHitStopSeconds, Simulation.FixedDt);
            if (frames > _hitstopFrames) _hitstopFrames = frames;
        }

        LastHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f
            ? Vector2.Normalize(res.TargetDeltaV)
            : hit.StrikeDir;
        LastHitImpulse = res.TargetDeltaV.Length();   // dv, as the player's
        HitGeneration++;

        return res.Impulse;
    }

    private void AddHeldOrLive(Vector2 dv)
    {
        if (_holdingBody) _heldVelocity += dv;
        else              Body.Velocity += dv;
    }

    // IHittable.OnStuck: the sticky attack this entity is stuck to still covers it.
    // Carried on a Hold frame; on the Release frame thrown with that frame's collision -
    // a second hit for the cues (HitGeneration) and the freeze, with no damage.
    public virtual bool OnStuck(in Hitbox hit, in Hurtbox _)
    {
        if (_stuckHitId != hit.HitId || IsDead) return false;
        var vel = _holdingBody ? _heldVelocity : Body.Velocity;
        if (hit.Stick == StickPhase.Hold)
        {
            AddHeldOrLive(HitResolver.Stick(in hit, KnockbackMass, vel));
            return false;
        }

        _stuckHitId = 0;
        var res = HitResolver.Resolve(in hit, KnockbackMass, vel);
        if (hit.LaunchDecay > 0f)
        {
            if (_holdingBody) LaunchSystem.Hit(Body, ref _heldVelocity, res.TargetDeltaV, hit.LaunchDecay, hit.LaunchImpactMass);
            else              LaunchSystem.Hit(Body, ref Body.Velocity, res.TargetDeltaV, hit.LaunchDecay, hit.LaunchImpactMass);
        }
        else AddHeldOrLive(res.TargetDeltaV);

        LastHitStopSeconds = CombatState.HitstopSecondsForHit(in hit);
        if (LastHitStopSeconds > 0f && Mass > 0f && !_rooted)
        {
            int frames = SimFrames.FromSeconds(LastHitStopSeconds, Simulation.FixedDt);
            if (frames > _hitstopFrames) _hitstopFrames = frames;
        }
        LastHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f
            ? Vector2.Normalize(res.TargetDeltaV)
            : hit.StrikeDir;
        LastHitImpulse = res.TargetDeltaV.Length();
        HitGeneration++;
        return true;
    }

    // Called before PhysicsWorld.StepSwept. Cancels (or amplifies) the global
    // gravity by adding an opposing force scaled by (GravityScale - 1). With
    // GravityScale = 1 this is a no-op; with 0, the body is weightless.
    public void PreStep(Vector2 globalGravity)
    {
        // Parked this step (rooted / hitstop hold) — LaunchSystem pauses on it.
        Body.Frozen = _rooted || _hitstopFrames > 0;
        if (_rooted)
        {
            // Discard whatever the frame accumulated and hand StepSwept a body whose net
            // acceleration is exactly zero: it does `Velocity += AppliedForce * dt` then
            // `Velocity += gravity * dt`, so cancelling gravity here leaves the velocity
            // it integrates at 0 and the position unchanged. Assigning rather than adding
            // is the point — a rooted body owes nothing to the forces pushing on it.
            Body.Velocity     = Vector2.Zero;
            Body.AppliedForce = -globalGravity;
            return;
        }
        if (_hitstopFrames > 0)
        {
            if (!_holdingBody) { _heldVelocity = Body.Velocity; _holdingBody = true; }
            _hitstopFrames--;
            Body.Velocity     = Vector2.Zero;
            Body.AppliedForce = -globalGravity;
            return;
        }
        if (_holdingBody)
        {
            Body.Velocity += _heldVelocity;
            _heldVelocity  = Vector2.Zero;
            _holdingBody   = false;
        }
        if (GravityScale == 1f) return;
        Body.AppliedForce += globalGravity * (GravityScale - 1f);
    }

    // Per-frame AI / scripted-behavior hook. Default is no-op — passive entities
    // (balloons, balls) ignore it. Active entities (enemies) override to drive
    // their physics body and publish offensive hitboxes. Called by Game1 between
    // hurtbox publication and CombatSystem.Apply so hitboxes published here
    // resolve the same frame.
    //
    // `spawner` lets an entity emit new entities mid-update (e.g. a turret firing
    // a bullet). Spawned entities are added to the game's lists after the loop
    // finishes, so they don't trip the in-flight foreach.
    public virtual void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner) { }

    // Sync any sprite state that's NOT a 1:1 mirror of Body.Position — Game1 sets
    // Position uniformly; orientation, animation phase, or tinting are owned here.
    // Default no-op for entities whose sprite is purely positional (balls, balloons).
    public virtual void SyncSprite()
    {
        if (Sprite != null) Sprite.Position = Body.Position;
    }

    // ── Snapshot/restore (Plans/ECS_MIGRATION_PLAN.md, Phases 4-6) ───────────────
    // Serializable state lives in the World's value-component stores (EntityData +
    // BodyStateComp) keyed by this entity's Id. The live object stays the authority
    // during a Step; these methods sync it to/from the components only at snapshot
    // boundaries. The component-set IS the snapshot — no separate per-entity struct
    // array. Symmetric with WriteState/ReadState, which marshal the subtype fields.
    // Virtual for entities that carry a sparse component beyond EntityData (a peel
    // group): they override, call base, and marshal their own store by Id.
    public virtual void CaptureState(World world)
    {
        ref var d = ref world.Get<EntityData>(Id);
        d.Kind         = Kind;
        d.Health       = Health;
        d.MaxHealth    = MaxHealth;
        d.Mass         = Mass;
        d.GravityScale = GravityScale;
        d.Color        = Color;
        d.Faction      = Faction;
        d.Team         = Team;
        d.Polygon      = Body.Polygon;   // immutable shape
        d.Impact       = Body.Impact;    // immutable config
        d.Sprite       = Sprite;         // visual handle for Generic rehydration
        d.HitGeneration  = HitGeneration;
        d.LastHitImpulse = LastHitImpulse;
        d.LastHitDir     = LastHitDir;
        d.LastHitStopSeconds = LastHitStopSeconds;
        d.HitstopFrames  = _hitstopFrames;
        d.HoldingBody    = _holdingBody;
        d.HeldVelocity   = _heldVelocity;
        d.StuckHitId     = _stuckHitId;
        d.LastLavaFrame  = LastLavaFrame;
        WriteState(ref d);
        world.Get<BodyStateComp>(Id).State = BodyState.Capture(Body);
    }

    public virtual void RestoreState(World world)
    {
        var d = world.Get<EntityData>(Id);
        Health       = d.Health;
        MaxHealth    = d.MaxHealth;
        Mass         = d.Mass;
        GravityScale = d.GravityScale;
        Color        = d.Color;
        Faction      = d.Faction;
        Team         = d.Team;
        HitGeneration  = d.HitGeneration;
        LastHitImpulse = d.LastHitImpulse;
        LastHitDir     = d.LastHitDir;
        LastHitStopSeconds = d.LastHitStopSeconds;
        _hitstopFrames = d.HitstopFrames;
        _holdingBody   = d.HoldingBody;
        _heldVelocity  = d.HeldVelocity;
        _stuckHitId    = d.StuckHitId;
        LastLavaFrame  = d.LastLavaFrame;
        ReadState(in d);
        world.Get<BodyStateComp>(Id).State.RestoreInto(Body);
    }

    // Subtype hooks for the per-type fields (AI state, projectile fuses, …). Base
    // entities (balloons/balls) carry none, so the defaults are no-ops.
    protected virtual void WriteState(ref EntityData s) { }
    protected virtual void ReadState(in EntityData s) { }
}

// Callback handed to entity Update so AI can spawn child entities (projectiles,
// summons) without touching Game1's internal lists directly.
public interface IEntitySpawner
{
    void SpawnEntity(Entity e);
    // Shared, deterministic HitId source so AI / projectiles mint ids from the same
    // sequence as player attacks (see HitIdAllocator).
    HitIdAllocator HitIds { get; }
    // World handle for AI states that need tile queries (e.g. surface-anchored
    // movement). Read-only sampling only — don't mutate from inside a state, so
    // sampling order doesn't matter for determinism.
    ChunkMap Chunks { get; }
    // Look up a live entity by id. Actions that own a helper entity (BlockGrabAction's
    // pulling point) keep the EntityId in their ActionVars — never the object, which a
    // rollback restore replaces — and resolve it every frame. Null once the entity has
    // died and been swept (end of the Step it died in). Default null so spawner stubs
    // that never mint entities need no change.
    Entity Resolve(EntityId id) => null;
    // This frame's published hurtboxes. Entities are updated AFTER every hurtbox has
    // been published, so an entity that must react to touching a body — a thrown clod
    // bursting on the player it hits rather than sailing through to land — can query
    // the set directly instead of waiting a frame for CombatSystem to dispatch. Read-only
    // sampling; publishing from inside an entity update would be order-dependent.
    // Default null so spawner stubs that never need it are unaffected.
    HurtboxWorld Hurtboxes => null;
    // This frame's force-field registry, for entities that carry a body after an action
    // hands it off (GrabThrowEntity). Fields are only READ in ForceFieldSystem.Apply,
    // after every update, so publishing from an entity is order-independent. Default
    // null: such entities just end.
    ForceFieldWorld ForceFields => null;
    // Any body by id — players included, which Resolve (entities only) cannot reach.
    // Default null.
    PhysicsBody ResolveBody(EntityId id) => null;
    // Co-op match (Stage.Coop): player factions can't hurt each other. Read by contact
    // fuses that should ignore bodies their burst could never damage. Default false;
    // Simulation implements it with its own Coop.
    bool Coop => false;
    // A mass ball landed and erupted: a cosmetic event for the render shell (particle
    // splash, audio). Default no-op — only Simulation forwards it, as OnMassLanded.
    void NotifyMassLanded(EntityId id, Vector2 pos, TileType type, int blocks, bool bodyHit = false) { }
    // A spitter's shot burst (cosmetic, render shell only). Default no-op; Simulation forwards it as OnShotBurst.
    void NotifyShotBurst(EntityId id, Vector2 pos, int team) { }
    // An explosion went off (TNT, mines, enemy blasts): the same cosmetic channel as above, sized by
    // the blast's world-space radius so the render shell doesn't have to know the
    // entity's constants. Default no-op — only Simulation forwards it, as OnChargedBlast.
    void NotifyChargedBlast(EntityId id, Vector2 pos, float radius) { }
    // Move where dead players come back (a tutorial checkpoint). Sim state: Simulation
    // writes its snapshotted RespawnPoint. Default no-op.
    void SetRespawnPoint(Vector2 point) { }
    // The primary player reached a stage exit (TutorialExit). Default no-op; Simulation
    // forwards it as OnStageExit for the host to load the next stage.
    void NotifyStageExit() { }
    // The primary player entered a StagePortal (Up, EnterDoorAction): travel to the named stage. Default
    // no-op; Simulation forwards it as OnStageTravel and the host (Game1, offline only)
    // loads that stage after Step returns. The sim itself never loads anything.
    void RequestStage(string stage) { }
    // "Who should I be fighting?" for EnemyEntity (Plans/FIGHTER_DESIGN_PLAN.md §5.3).
    // Default null: an enemy handed a spawner without one targets the player it was
    // given, which is what every enemy did before teams existed.
    ITargetSource Targets => null;
    // The nearest living player to `from` (primary first, then secondaries in add order;
    // ties go to the earlier). Returns `fallback` when the spawner has no better answer —
    // stubs, or nobody alive. For the older enemies (Stalker, Turret) that are handed only
    // the primary player and never went through ITargetSource.
    PlayerCharacter NearestPlayer(Vector2 from, PlayerCharacter fallback) => fallback;
    // Every live entity in spawn order (deterministic), for entities that count their
    // surroundings (EnemySpawner). Read-only; default empty for stubs.
    IEnumerable<Entity> LiveEntities => System.Array.Empty<Entity>();
    // The sim's own enemy-blueprint table, for spawning enemies by kind
    // (EntityFactory.CreateEnemy). Default null: only registry/subclass kinds resolve.
    IReadOnlyDictionary<EntityKind, EnemyBlueprint> BlueprintTable => null;
    // Every player in the sim's fixed order (primary, then secondaries in add order),
    // dead ones included — callers filter IsAlive. For entities that pick among players
    // by team (the spitter plant). Default empty for stubs.
    IEnumerable<PlayerCharacter> Players => System.Array.Empty<PlayerCharacter>();
}

// Entities that show something beyond their Sprite in the world-space overlay pass
// (enemy telegraphs, the block-grab tether tint) implement ITelegraphSource
// (Presentation/TelegraphList.cs) and append shapes to the frame's TelegraphList.
