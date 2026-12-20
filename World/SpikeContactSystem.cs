using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Contact damage from spike tiles (Plans/BLOCK_OWNERSHIP_SPIKES.md §2). A spike tile
// (TileState.Spike) is a non-blocking cell clinging to a solid neighbour; a body hurts
// when it overlaps an ARMED one (ChunkMap.IsArmedSpike) placed by another team. Runs once per
// Simulation.Step, right after the physics sweep, so it sees where bodies actually came
// to rest this frame — and, via CapturePreStep, how fast they were going on the way in.
//
// Why a dedicated system rather than publishing Hitboxes into CombatSystem: the hitbox
// path dedupes per (HitId, Target) for as long as a HitId keeps broadcasting, and a
// hitbox carries ONE damage number for everyone it overlaps. Spikes want the opposite
// on both counts — a per-victim re-arming cooldown, and damage that depends on each
// victim's own impact speed. So detection, side filtering and the cooldown live here,
// and the landed tick is delivered through the ordinary IHittable.OnHit with a
// synthesized Hitbox. That keeps every downstream rule of a real hit — invulnerability,
// guard, superarmor, hitstun, knockback through HitResolver, the regen-delay stamp —
// exactly as for any attack; and because only published hurtboxes are candidates, an
// invulnerable (hurtbox-suppressed) player is skipped for free.
//
// State: the per-victim last-hit frame (snapshotted, checksummed). The pre-step
// velocity map is per-Step scratch, filled and consumed inside the same Step, so it is
// always stale-but-unused at a frame boundary and needs no snapshot.
public sealed class SpikeContactSystem
{
    // ── Tuning (spec starting numbers) ──────────────────────────────────────────
    // HP taken by a gentle contact: standing on spikes, walking into them.
    public const float ContactDamage    = 0.25f;
    // HP taken at (and above) FullImpactSpeed of normal approach — being knocked into
    // spikes. Linear between the two.
    public const float MaxImpactDamage  = 1.5f;
    // Normal approach speed (px/s) at or below which a contact counts as "walking"
    // and deals ContactDamage. At or above the movement config's MaxWalkSpeed (80), so
    // strolling into a spiked wall reads the same as standing on a spiked floor.
    public const float RampStartSpeed   = 100f;
    public const float FullImpactSpeed  = 400f;
    // Per-victim re-arm time: contact ticks, it doesn't shred.
    public const float CooldownSeconds  = 0.5f;
    // Knockback impulse away from the block the spike clings to (Impulse mode; the victim's
    // mass 2.5 divides it, then MovementConfig.KnockbackSpeedScale 0.75 scales it:
    // 385 / 2.5 * 0.75 ≈ 115.5 px/s). Exceeds MovementConfig.SpringMaxRiseSpeed (80 px/s) so
    // a grounded player cleanly detaches from the standing fold into a noticeable small upward
    // hop (~11–12 px), while landing back below RampStartSpeed (100 px/s) within CooldownSeconds.
    public const float KnockbackImpulse = 385f;
    // Horizontal push away from a wall spike, paired with UpwardLiftImpulse so running sideways
    // into spiked walls also pops the victim up and away.
    public const float WallPushImpulse   = 260f;
    public const float UpwardLiftImpulse = 340f;
    // Short fixed hitstun per tick — long enough to register a clear flinch and recoil, short
    // enough (well under CooldownSeconds) that a player standing on spikes can still jump off.
    public const float HitstunSeconds   = 0.14f;
    // How far (px) outside a body's AABB a spike cell still counts as touching. Covers
    // the standing spring's hover over the floor and the solver's resting skin.
    public const float ContactSlop      = 3f;
    // How far below a GROUNDED player's torso AABB its feet reach: the stand fold's
    // hover (MovementConfig.FoldHoverOffset, ~15 px) plus one slop. Read live so a
    // retuned hover keeps spikes underfoot in reach.
    public static float FootReach => MovementConfig.Current.FoldHoverOffset + ContactSlop;

    private readonly Dictionary<EntityId, int> _lastHitFrame = new();
    private readonly Dictionary<PhysicsBody, Vector2> _preStepVelocity =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<EntityId> _seenThisFrame = new();

    // Fraction of the way from walking contact to a full-speed impact.
    public static float DamageForSpeed(float normalSpeed)
    {
        float t = (normalSpeed - RampStartSpeed) / (FullImpactSpeed - RampStartSpeed);
        t = Math.Clamp(t, 0f, 1f);
        return ContactDamage + (MaxImpactDamage - ContactDamage) * t;
    }

    // Does a spike placed by `spikeTeam` hurt a body on `team`? Every other team, never the
    // placer's own — and in co-op, players never hurt each other (matching CombatSystem and
    // CrystalContactSystem).
    public static bool Opposes(int spikeTeam, int team, bool coop = false)
    {
        if (coop && Teams.IsPlayer(spikeTeam) && Teams.IsPlayer(team)) return false;
        return spikeTeam != team;
    }

    // Record every body's velocity before the physics sweep zeroes the normal component
    // of whatever it hits. Called by Simulation immediately before StepSwept.
    public void CapturePreStep(IReadOnlyList<PhysicsBody> bodies)
    {
        _preStepVelocity.Clear();
        for (int i = 0; i < bodies.Count; i++) _preStepVelocity[bodies[i]] = bodies[i].Velocity;
    }

    // Resolve spike contacts for this frame. Hurtboxes are walked in their canonical
    // (published) order, so the hit-id draw order — and everything downstream — is
    // deterministic. Returns the number of ticks landed (tests/diagnostics).
    public int Apply(ChunkMap chunks, HurtboxWorld hurtboxes,
                     Func<EntityId, IHittable> resolve, Func<EntityId, PhysicsBody> bodyOf,
                     HitIdAllocator hitIds, int frame, bool coop = false)
    {
        int cooldownFrames = SimFrames.FromSeconds(CooldownSeconds, Simulation.FixedDt);
        int landed = 0;
        _seenThisFrame.Clear();
        foreach (var hb in hurtboxes.All)
        {
            // One evaluation per victim, however many hurtboxes it published.
            if (!_seenThisFrame.Add(hb.Target)) continue;
            if (_lastHitFrame.TryGetValue(hb.Target, out int last) && frame - last < cooldownFrames)
                continue;

            var target = resolve(hb.Target);
            var body   = bodyOf(hb.Target);
            if (target == null || body == null || body.IgnoreTiles) continue;
            // Re-check live vitality and spawn protection: hurtboxes were published at
            // frame start, before mid-step combat KOs and respawns.
            if (target is PlayerCharacter liveP && (!liveP.IsAlive || liveP.IsSpawnProtected)) continue;
            if (target is Entity liveE && liveE.IsDead) continue;
            int team = target switch
            {
                PlayerCharacter p => p.Team,
                Entity e          => e.Team,
                _                 => -1,
            };

            // A grounded player's torso hovers over the floor it stands on (the stand fold
            // never physically touches it) — its feet reach FootReach below the AABB.
            float footReach = target is PlayerCharacter pc && pc.IsGrounded ? FootReach : 0f;
            if (!FindContact(chunks, body, footReach, team, coop, out var normal, out int spikeTeam)) continue;

            _preStepVelocity.TryGetValue(body, out var vin);
            float speed  = MathF.Max(0f, -Vector2.Dot(vin, normal));
            float damage = DamageForSpeed(speed);
            var knockback = ComputeKnockbackImpulse(normal);
            var strikeDir = knockback.LengthSquared() > 1e-6f ? Vector2.Normalize(knockback) : normal;

            var hit = new Hitbox(hb.Region, hitIds.Next(), damage: 0f,
                                 knockbackImpulse: knockback,
                                 owner: FactionOfTeam(spikeTeam), source: EntityId.None,
                                 debugColor: Color.OrangeRed, targets: HitTargets.EntitiesOnly,
                                 bodyDamage: damage, hitstunSecondsOverride: HitstunSeconds,
                                 strikeDir: strikeDir);
            target.OnHit(in hit, in hb);
            _lastHitFrame[hb.Target] = frame;
            landed++;
        }
        PruneCooldowns(frame);
        return landed;
    }

    // Small, upward-hitting damage knockback:
    // - Floor spikes (normal.Y < 0): pop upward cleanly above SpringMaxRiseSpeed without
    //   reversing horizontal motion (so a player/bot walking off a spike patch can escape).
    // - Wall spikes (normal.Y == 0): shove away from the wall AND pop upward.
    // - Ceiling spikes (normal.Y > 0): push straight down away from the ceiling.
    public static Vector2 ComputeKnockbackImpulse(Vector2 normal)
    {
        if (normal.Y < -0.5f)
            return new Vector2(0f, -KnockbackImpulse);
        if (MathF.Abs(normal.Y) <= 0.5f)
            return new Vector2(normal.X * WallPushImpulse, -UpwardLiftImpulse);
        return normal * KnockbackImpulse;
    }

    public int LastHitFrameOf(EntityId target)
        => _lastHitFrame.TryGetValue(target, out int f) ? f : -1;

    // The worst (most-opposing-approach) armed, opposing spike cell the body overlaps.
    // Its normal points away from the solid block the spike clings to — up off a floor,
    // out of a wall — which is the direction a spike shoves.
    private bool FindContact(ChunkMap chunks, PhysicsBody body, float footReach, int team, bool coop,
                             out Vector2 normal, out int spikeTeam)
    {
        normal = default; spikeTeam = 0;
        var b = ContactBounds(body, footReach);
        const float T = Chunk.TileSize;
        int gx0 = (int)MathF.Floor((b.Left   - ContactSlop) / T);
        int gx1 = (int)MathF.Floor((b.Right  + ContactSlop) / T);
        int gy0 = (int)MathF.Floor((b.Top    - ContactSlop) / T);
        int gy1 = (int)MathF.Floor((b.Bottom + ContactSlop) / T);
        _preStepVelocity.TryGetValue(body, out var vin);
        var center = new Vector2((b.Left + b.Right) * 0.5f, (b.Top + b.Bottom) * 0.5f);

        bool found = false;
        float bestSpeed = -1f;
        for (int gy = gy0; gy <= gy1; gy++)
        for (int gx = gx0; gx <= gx1; gx++)
        {
            if (!chunks.IsArmedSpike(gx, gy)) continue;
            int st = chunks.GetCellTeam(gx, gy);
            if (!Opposes(st, team, coop)) continue;

            // Away from the supporting face the body is on: of the solid 4-neighbours the
            // spike clings to, the one whose outward normal points most toward the body —
            // so a corner spike (floor + wall) shoves a standing body straight up, not
            // diagonally off the wall. Never unsupported in practice; fall back to up.
            var toBody = center - new Vector2(gx * T + T * 0.5f, gy * T + T * 0.5f);
            var n = new Vector2(0f, -1f);
            float bestDot = float.NegativeInfinity;
            void Face(int sx, int sy, Vector2 outward)
            {
                if (chunks.GetCellState(sx, sy) != TileState.Solid) return;
                float d = Vector2.Dot(outward, toBody);
                if (d > bestDot) { bestDot = d; n = outward; }
            }
            Face(gx, gy + 1, new Vector2(0f, -1f));
            Face(gx, gy - 1, new Vector2(0f,  1f));
            Face(gx + 1, gy, new Vector2(-1f, 0f));
            Face(gx - 1, gy, new Vector2( 1f, 0f));

            float speed = MathF.Max(0f, -Vector2.Dot(vin, n));
            if (speed > bestSpeed) { bestSpeed = speed; normal = n; spikeTeam = st; found = true; }
        }
        return found;
    }

    // The synthesized hit's owner faction, from the placer's team. Downstream rules key
    // on it (PlayerCharacter.OnHit: a player-owned impulse never takes the creature
    // stun rule), so player teams map back to the player factions they had as spike sides.
    private static Faction FactionOfTeam(int team) => team switch
    {
        Teams.Player  => Faction.Player1,
        Teams.Player2 => Faction.Player2,
        _             => Faction.Enemy,
    };

    // The body's AABB, stretched out to the surfaces it is riding rather than touching.
    // A player's collision polygon is the torso, and it never physically rests on what
    // supports it: the stand fold holds it ~FoldHoverOffset above the floor (footReach,
    // passed for a grounded player), and the older spring states hold it off a surface
    // with a FloatingSurfaceDistance (extended to that contact's surface point). Without
    // this, the bare AABB never "touches" the floor a player is standing on. Bodies with
    // neither (entities) use their plain AABB.
    private static BoundingBox ContactBounds(PhysicsBody body, float footReach)
    {
        var b = body.Bounds;
        float l = b.Left, t = b.Top, r = b.Right, btm = b.Bottom + footReach;
        foreach (var c in body.Constraints)
        {
            if (c is not FloatingSurfaceDistance f) continue;
            var n = f.Normal;
            if (MathF.Abs(n.Y) >= MathF.Abs(n.X))
            {
                if (n.Y < 0f) btm = MathF.Max(btm, f.Position.Y);   // floor below
                else          t   = MathF.Min(t,   f.Position.Y);   // ceiling above
            }
            else
            {
                if (n.X < 0f) r = MathF.Max(r, f.Position.X);       // wall to the right
                else          l = MathF.Min(l, f.Position.X);       // wall to the left
            }
        }
        return new BoundingBox(l, t, r, btm);
    }

    private readonly List<EntityId> _pruneScratch = new();
    private void PruneCooldowns(int frame)
    {
        if (_lastHitFrame.Count == 0) return;
        int cooldownFrames = SimFrames.FromSeconds(CooldownSeconds, Simulation.FixedDt);
        _pruneScratch.Clear();
        foreach (var (id, last) in _lastHitFrame)
            if (frame - last >= cooldownFrames) _pruneScratch.Add(id);
        foreach (var id in _pruneScratch) _lastHitFrame.Remove(id);
    }

    // ── Snapshot / restore / checksum ───────────────────────────────────────────
    public Dictionary<EntityId, int> CaptureCooldowns() => _lastHitFrame.Count == 0 ? null : new(_lastHitFrame);

    public void RestoreCooldowns(Dictionary<EntityId, int> src)
    {
        _lastHitFrame.Clear();
        if (src == null) return;
        foreach (var kv in src) _lastHitFrame[kv.Key] = kv.Value;
    }

    public Dictionary<EntityId, int> Cooldowns => _lastHitFrame;
}
