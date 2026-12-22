using Microsoft.Xna.Framework;

namespace MTile;

// Faction tag for self-damage filtering. Used on both Hitbox.Owner (attacker) and
// Hurtbox.Owner (target); intersection skipped when they match. Each player gets its
// own faction (Player1/Player2) so the two can damage each other while still being
// self-immune; NPC code that means "any player" must use Factions.IsPlayer, not an
// equality check. Add Player3/… here if more local players are ever needed.
//
// Hazard is a hitbox-only faction: no body or entity ever carries it, so the
// "same faction ⇒ skip" rule never fires and a Hazard hitbox lands on EVERY hurtbox —
// players of either side (including whoever caused it), Enemy-faction entities and
// Neutral ones alike. Neutral is not enough for that: Entity's default faction is
// Neutral, so a Neutral hitbox silently skips every Neutral entity. Used by the siege
// pod (Entities/Plants/SiegeBlast.cs, plan decision 9: not team-filtered). Appended
// last so existing values (snapshotted as bytes) keep their numbers.
public enum Faction { Player1, Player2, Enemy, Neutral, Hazard }

public static class Factions
{
    // "Belongs to a player" — the test NPC/projectile code wants instead of
    // `== Faction.Player1`, so it stays correct as player factions are added.
    public static bool IsPlayer(Faction f) => f == Faction.Player1 || f == Faction.Player2;

    // The faction for the Nth player (0-based): primary = Player1, first secondary =
    // Player2, etc. Clamped to the last defined player faction.
    public static Faction ForPlayerIndex(int index) =>
        index <= 0 ? Faction.Player1 : Faction.Player2;
}

// Which kinds of targets a hitbox can damage. Useful for "shockwave" effects that
// reach further into terrain than they do entities, or buff hitboxes (heal allies
// only, etc.). Default `All` matches the simple case — damages everything.
public enum HitTargets { All, TilesOnly, EntitiesOnly }

// Hitbox-vs-hitbox contact (CombatSystem's clank pass, todo.txt D). None = passes
// through other attacks (projectiles, fields, Burst, body contact, struggle slashes);
// Blade / Blunt = a melee strike that can meet another one. The kind only picks the
// cue: two blades ring metallic, anything blunt in the pair booms.
public enum ClankKind : byte { None, Blade, Blunt }

// Hitbox.Stick: whether a hit carries what it touched, and whether this frame lets go.
public enum StickPhase : byte { None, Hold, Release }

// Value-typed, single-frame OFFENSIVE region. Renamed from the old `Hurtbox` to
// match fighting-game conventions: the attacker broadcasts hitboxes; the target
// broadcasts hurtboxes; intersection of the two triggers damage.
//
// Hitboxes have no cross-frame identity — HitboxWorld is cleared each frame and
// publishers re-broadcast. The `HitId` field is the *logical* identity: stable
// across the broadcast window of a single attack, used by CombatSystem to dedupe
// so a multi-frame slash lands on a balloon once, not 4 times.
public readonly struct Hitbox
{
    public readonly BoundingBox Region;            // broad-phase AABB; always present
    public readonly int         HitId;             // stable across an attack's broadcast window
    public readonly float       Damage;            // amount applied per intersection event
    // What this hit takes off a BODY (player or entity), when that differs from what
    // it takes out of a tile. Defaults to Damage, which is right for almost everything.
    //
    // The two used to be the same number by necessity and it mostly worked, because
    // under the escalation model a hit's Damage against a player wasn't HP at all — it
    // was a percent contribution, scaled by a separate exchange rate. Direct HP damage
    // removed that rate and left the two readings sharing a scale they were never
    // tuned to share: a beam that has to carve at 2.6 so it clears a stone cell
    // outright (Stone MaxHP is 2.0) would otherwise two-shot a 5 HP player. The
    // terrain-penetrating attacks — Zeus's bolt/sweep/column, the rail bolt — set
    // this; everyone else leaves it alone.
    //
    // The alternative was the two-hitbox split (TilesOnly + EntitiesOnly on a shared
    // HitId) that StabAction and ForceBurst use. That stays the right tool when the
    // two channels want different GEOMETRY as well; this is for when only the number
    // differs.
    public readonly float       BodyDamage;
    public readonly Vector2     KnockbackImpulse;  // px/s · mass-units; target's mass divides this
    public readonly Faction     Owner;             // for self-damage filtering
    public readonly EntityId    Source;            // attacker entity — back-attribution for recoil / AI
    public readonly Color       DebugColor;        // tint for Game1.DrawHitbox overlay
    public readonly HitTargets  Targets;           // tile-only / entity-only / both (default both)
    // Optional narrow-phase shape. When non-null, CombatSystem refines AABB overlap
    // with polygon-vs-AABB SAT — lets stab (and future moves) hit precisely along a
    // diagonal axis instead of the loose axis-aligned bounding box of the rotated
    // shape. `Region` should be Shape.GetBoundingBox(ShapePos, ShapeRotation) so the
    // broad-phase test stays correct.
    public readonly Polygon     Shape;
    public readonly Vector2     ShapePos;
    public readonly float       ShapeRotation;     // radians
    // Newton's-third-law recoil. When > 0, CombatSystem accumulates an opposite
    // impulse per connecting cell/entity into a per-HitId tally that the attacker
    // can read via CombatSystem.PeekRecoil. Default 0 ⇒ no recoil (existing
    // behavior). The attacker scales by its own mass when applying.
    public readonly float       RecoilScale;
    // When true, tile contacts contribute recoil ONLY if the tile survived the
    // hit (DamageCell returned false). Lets a stab plough through breakable
    // material without pogo, but bounce off material too tough to break in one
    // hit. Has no effect on entity recoil.
    public readonly bool        RecoilBreakProtected;
    // Hardness floor (TileMaxHP-units). A tile contributes recoil only if its
    // material's MaxHP > this value — so a stab with floor = 0.6 ignores sand
    // (0.5) but still pogos off dirt (1.0) and stone (2.0), regardless of
    // whether the cell happens to break this frame. Independent of
    // BreakProtected; both gates can apply. Default 0 ⇒ every solid cell counts.
    public readonly float       RecoilMinMaterialHP;
    // Hitstun duration override in SECONDS (COMBAT_FEEL_PLAN Phase 2). Default
    // (< 0) means "derive from impulse magnitude" — see CombatState.OnHitRegistered.
    // Lets a weak multi-hit attack (hold-slash, impulse 60) still carry real
    // hitstun, and a heavy be tuned independently of its knockback number.
    public readonly float       HitstunSecondsOverride;
    // Victim hitstop override in SECONDS. Default (< 0) derives it from the delivered
    // impulse (CombatState.HitstopSecondsFor — zero below BigHitStrength, ≥ 8f above),
    // which has no "small" setting; a clod burst wants a short freeze on a mid shove.
    public readonly float       HitstopSecondsOverride;
    // Struggle / grab-break channel (COMBAT_FEEL_PLAN Phase 6). When > 0, this hit
    // erodes the GRABBER's grab strength by this amount instead of dealing the usual
    // knockback / damage / hitstun — PlayerCharacter.OnHit branches on it and returns
    // early. Default 0 ⇒ a normal hit. Only the exempt GrabbedSlash sets it.
    public readonly float       GrabStrengthDamage;
    // ── Knockback model (Plans/HIT_MOMENTUM_PLAN.md) ────────────────────────────
    // Impulse (default): KnockbackImpulse above is applied directly — right for AoE /
    // field hits. Collision: the hit resolves as a 1D partially-elastic collision
    // between a virtual striker and the target (HitResolver.Resolve); the fields
    // below describe the striker and KnockbackImpulse is unused for momentum (keep
    // it authored as a direction hint — BulletProjectile deflection reads it).
    public readonly KnockbackMode Mode;
    public readonly Vector2     StrikeDir;         // unit launch direction n (authored, a feel knob)
    // Full striker world velocity, computed at publish: attackerVel + StrikeDir·strikeSpeed.
    // Carrying the composed vector (not the parts) keeps the resolver attacker-blind.
    public readonly Vector2     StrikeVelocity;
    public readonly float       StrikeMass;        // attackerMass · per-move scale
    public readonly float       Restitution;       // e ∈ [0,1]: 0 = dead thud, 1 = full bounce
    // Floor on the target's Δv (px/s) so a landed hit always visibly connects even
    // when the closing speed is ~0 (target retreating with the swing). Collision only.
    public readonly float       MinLaunch;
    // Floor on collision-mode TILE recoil (px/s of attacker Δv): however slow the
    // approach, bouncing off an eligible surface always pushes back at least this
    // hard — pogo stays a reliable movement tool, not a speed-dependent gamble.
    // Only applies while the approach speed is positive (no floor-powered pull on
    // a retreating swing); CombatSystem additionally latches the bounce to fire
    // once per attack, so a multi-frame overlap can't machine-gun the floor.
    public readonly float       MinRecoilSpeed;
    // Ceiling on the attacker's recoil Δv (px/s) per frame, every path: collision-mode
    // tile bounce, legacy per-cell impulse sums, and entity recoil alike. CombatSystem
    // clamps the per-HitId tally's MAGNITUDE as it accumulates, so a dive stab into
    // stone, a wall face of many cells, or a heavy target that barely moved all kick
    // back at most this hard. Default 0 ⇒ uncapped (existing behavior). The stab sets
    // it to a jump's worth so a pogo is a movement tool with a known size, not a
    // speed-dependent launch.
    public readonly float       MaxRecoilSpeed;
    // Terrain occlusion (TileReach). When Occluded, the hit only lands on cells and
    // hurtboxes with a clear line from Origin — the attacker's body, a blast
    // center, a projectile — so a swing can't reach through a wall, and tile
    // damage propagates front-to-back from the origin (a cell hidden behind
    // another takes damage only once the one in front has broken). Publishers
    // opt in by passing `origin`; a hitbox without one behaves as before and
    // damages everything it overlaps.
    public readonly bool        Occluded;
    public readonly Vector2     Origin;
    // A shove (ActionKind.Shove): against a raised guard it is not blocked — it breaks
    // the guard and lands in full (EnemyEntity.OnHit).
    public readonly bool        GuardBreak;
    // A player's held guard BLOCKS this hit whatever its body damage (CombatState.ResolveGuard):
    // chip and a shove, the stance stays up. Declared by the hits a shield is meant to hold
    // against although they are over GuardHoldMaxDamage: Slash 3 and thrown clods.
    public readonly bool        GuardHolds;
    // Melee strike that clanks against an opposing one (see ClankKind). Default None.
    public readonly ClankKind   Clank;

    // Stun (CombatState): seconds of the heavy-hit helpless state this hit inflicts on a
    // player, on top of hitstun. 0 (default) = none - stun is DECLARED per attack, never
    // inferred from how hard the hit landed (2026-11-05: it used to be "dv >= a line",
    // which made every launcher, creature shove and hard landing a stun). First-wins
    // while a stun is already running, and a short immunity follows one (CombatState).
    public readonly float       StunSeconds;

    // Soft hit: when > 0, tiles whose material MaxHP is ABOVE this are not touched at
    // all — the mirror of RecoilMinMaterialHP. For attacks that scour loose material
    // but leave rock standing (the Stormcaller's run-phase beams). Default 0 ⇒ every
    // solid cell takes the damage, as before.
    public readonly float       TileMaxMaterialHP;

    // Tile impact: when > 0, the first time this ATTACK (HitId) touches solid terrain it
    // also spends this much energy (HP units, the same scale as Damage) through
    // ImpactSpringField — the crater solver a crashing body uses — seeded at the first
    // cell the strike meets and pushed along the strike direction. Unlike Damage, which
    // stamps every overlapped cell each frame, this is ONE shared budget spent once, and
    // it spreads past the hitbox: deep in dirt, shallow in stone. Default 0 ⇒ off.
    public readonly float       TileImpact;

    // Launch (Physics/Launch.cs). 0 = off: the knockback is plain velocity, as every
    // attack had before launches existed. > 0: the victim's knockback becomes a launch
    // that bleeds off at this many px/s², replacing any launch already running —
    // a fast hit can start fast and still stop in a sane distance.
    public readonly float       LaunchDecay;
    // Multiplier on the victim's Impact.Mass for terrain impacts while launched, fading
    // to 1 with the launch: breaks walls as if heavier, not faster. Energy ∝ m·v², so 4
    // breaks like double speed. Needs LaunchDecay > 0 to have a launch to ride.
    public readonly float       LaunchImpactMass;
    // Restitution the launched victim meets terrain with (Launch.Bounce); 0 = the body's
    // own. A launcher that wants its wall / floor slam to pop the victim back out sets it.
    public readonly float       LaunchBounce;
    // ── Sensor (World/SensorContact.cs) ─────────────────────────────────────────
    // A sensor hitbox does nothing to what it touches: no damage, knockback, recoil,
    // dedupe or hit-confirm. CombatSystem instead finds the EARLIEST point along
    // Region + t·Sweep (t ∈ [0,1]) where it touches a Solid cell or a hurtbox the same
    // hitbox could hit (Targets, faction, team and co-op gates apply), and hands that to
    // its Source entity (IContactSensor) during Apply — before the physics step, so the
    // owner can stop at the contact instead of being moved through it. Sweep is the
    // displacement the owner is about to make this frame (velocity·dt); it is read only
    // for sensors.
    public readonly Vector2     Sweep;
    public readonly bool        Sensor;
    // Sweet-spot / PerfectCharge flag: promotes hitstop to the top sweet-spot tier and
    // stamps CombatState.LastHitWasSweet so presentation can trigger sweet-spot VFX/audio.
    public readonly bool        SweetSpot;

    // ── Sticky contact ──────────────────────────────────────────────────────────
    // A sticky hit does not end at the contact. Hold: the first contact lands as any hit
    // does (damage, hitstun, hitstop, armor and guard all read the collision fields above
    // as usual), but instead of being knocked away the victim is driven toward
    // CarryVelocity - and again on every later frame this HitId still covers it, although
    // the dedupe table has already seen it (IHittable.OnStuck). Release: published on the
    // attack's last frame under the same HitId; a victim still stuck to it is let go with
    // this frame's collision fields (the throw) and no second helping of damage. A target
    // that was never stuck (guarded, armored, or first touched on the release frame)
    // takes a Release box as a plain hit. The pull is a perfectly inelastic collision
    // against StrikeMass, both ways and on both axes (HitResolver.Stick), so it wants a
    // Collision-mode box: with StrikeMass 0 nothing is carried.
    public readonly StickPhase  Stick;
    public readonly Vector2     CarryVelocity;     // world velocity of the thing the victim is stuck to

    // Post-throw self-harm override: when non-None, CombatSystem allows this hitbox (and
    // sensor) to connect against the hurtbox whose Target == SelfHarmTarget even when
    // Owner matches or Coop is enabled. Used by LobbedAreaProjectile once a thrown clod
    // has cleared its thrower following the initial throw, while keeping Faction intact
    // for mound ownership, plants, co-op teammate immunity, and bot sensing.
    public readonly EntityId    SelfHarmTarget;

    // Instant-death hit override (e.g. explosive bird_cliff DiveBirds). Keeps BodyDamage
    // low enough that a timed Blade slash still beats it in ResolveClanks, while an
    // unblocked contact kills the player outright with no knockback.
    public readonly bool        InstantKill;

    // Plant instant-kill override (SiegeBlast blast + lance, Plans/PLANT_SEEDS_PLAN.md §4.4).
    // Explicit so other Faction.Hazard sources (e.g. TntExplosive) deal their normal damage
    // instead of insta-killing mature plants.
    public readonly bool        KillsPlants;

    // Input cheat-sheet (details on the fields above):
    //   Identity   region (broad AABB) · hitId (dedupe key) · owner/source · targets
    //              · shape/shapePos/shapeRotation (optional narrow-phase polygon)
    //   Effect     damage (tiles) · bodyDamage (players/entities; defaults to damage)
    //              · knockbackImpulse (Impulse-mode Δv·mass; in Collision
    //              mode a direction hint only — parry cone, bullet deflect)
    //              · hitstunSecondsOverride · grabStrengthDamage (struggle channel)
    //   Recoil     recoilScale (0 = off) · recoilBreakProtected · recoilMinMaterialHP
    //   Collision  mode + strikeDir (launch axis n) · strikeVelocity (attackerVel
    //              + n·strikeSpeed) · strikeMass · restitution (vs entities;
    //              tiles use their material's) · minLaunch (target Δv floor)
    //              · minRecoilSpeed (tile-pogo floor)
    //   Recoil cap maxRecoilSpeed (per-frame |Δv| ceiling on every recoil path; 0 = off)
    //   Occlusion  origin (null = no terrain occlusion)
    //   Guard      guardBreak (breaks an enemy's guard) · guardHolds (a player's held guard blocks it)
    //   Launch     launchDecay (0 = plain knockback) · launchImpactMass (wall-break weight)
    //              · launchBounce (terrain restitution while launched; 0 = the body's own)
    //   Stun       stunSeconds (0 = none; declared per attack)
    //   Soft hit   tileMaxMaterialHP (0 = off; tiles tougher than this are skipped)
    //   Tile impact tileImpact (0 = off; one crater's worth of HP per attack, on contact)
    //   Clank      clank (None = passes through other attacks; Blade/Blunt = melee)
    //   Sensor     sensor (report first contact to Source, no effects) · sweep (this frame's travel)
    //   Sticky     stick (None / Hold = carry what it hit / Release = let go, as a throw)
    //              · carryVelocity (what a stuck victim is driven toward)
    //   Self-harm  selfHarmTarget (EntityId.None = off; bypasses same-faction/co-op for that target)
    public Hitbox(BoundingBox region, int hitId, float damage,
                  Vector2 knockbackImpulse, Faction owner, EntityId source,
                  Color? debugColor = null, HitTargets targets = HitTargets.All,
                  float bodyDamage = -1f,
                  Polygon shape = null, Vector2 shapePos = default, float shapeRotation = 0f,
                  float recoilScale = 0f, bool recoilBreakProtected = false,
                  float recoilMinMaterialHP = 0f, float hitstunSecondsOverride = -1f,
                  float grabStrengthDamage = 0f,
                  KnockbackMode mode = KnockbackMode.Impulse,
                  Vector2 strikeDir = default, Vector2 strikeVelocity = default,
                  float strikeMass = 0f, float restitution = 0.5f, float minLaunch = 0f,
                  float minRecoilSpeed = 0f,
                  float maxRecoilSpeed = 0f,
                  Vector2? origin = null,
                  bool guardBreak = false,
                  bool guardHolds = false,
                  float launchDecay = 0f,
                  float launchImpactMass = 1f,
                  ClankKind clank = ClankKind.None,
                  float stunSeconds = 0f,
                  float launchBounce = 0f,
                  float hitstopSecondsOverride = -1f,
                  float tileMaxMaterialHP = 0f,
                  float tileImpact = 0f,
                  Vector2 sweep = default,
                  bool sensor = false,
                  bool sweetSpot = false,
                  StickPhase stick = StickPhase.None,
                  Vector2 carryVelocity = default,
                  EntityId selfHarmTarget = default,
                  bool instantKill = false,
                  bool killsPlants = false)
    {
        KillsPlants          = killsPlants;
        InstantKill          = instantKill;
        SelfHarmTarget       = selfHarmTarget;
        Stick                = stick;
        CarryVelocity        = carryVelocity;
        SweetSpot            = sweetSpot;
        Sweep                = sweep;
        Sensor               = sensor;
        TileImpact           = tileImpact;
        TileMaxMaterialHP    = tileMaxMaterialHP;
        Clank                = clank;
        StunSeconds          = stunSeconds;
        LaunchBounce         = launchBounce;
        LaunchDecay          = launchDecay;
        LaunchImpactMass     = launchImpactMass;
        Occluded             = origin.HasValue;
        Origin               = origin ?? default;
        GuardBreak           = guardBreak;
        GuardHolds           = guardHolds;
        Region               = region;
        HitId                = hitId;
        Damage               = damage;
        BodyDamage           = bodyDamage < 0f ? damage : bodyDamage;
        KnockbackImpulse     = knockbackImpulse;
        Owner                = owner;
        Source               = source;
        DebugColor           = debugColor ?? Color.Red;
        Targets              = targets;
        Shape                = shape;
        ShapePos             = shapePos;
        ShapeRotation        = shapeRotation;
        RecoilScale          = recoilScale;
        RecoilBreakProtected = recoilBreakProtected;
        RecoilMinMaterialHP  = recoilMinMaterialHP;
        HitstunSecondsOverride = hitstunSecondsOverride;
        HitstopSecondsOverride = hitstopSecondsOverride;
        GrabStrengthDamage     = grabStrengthDamage;
        Mode                 = mode;
        StrikeDir            = strikeDir;
        StrikeVelocity       = strikeVelocity;
        StrikeMass           = strikeMass;
        Restitution          = restitution;
        MinLaunch            = minLaunch;
        MinRecoilSpeed       = minRecoilSpeed;
        MaxRecoilSpeed       = maxRecoilSpeed;
    }
}
