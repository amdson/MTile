using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

public static class PhysicsWorld
{
    public const float Epsilon = 0.5f;

    [ThreadStatic] private static List<SolidShapeRef> _shapesScratch;
    [ThreadStatic] private static List<SolidShapeRef> _probeShapesScratch;
    private static List<SolidShapeRef> ShapesScratch      => _shapesScratch      ??= new List<SolidShapeRef>(32);
    private static List<SolidShapeRef> ProbeShapesScratch => _probeShapesScratch ??= new List<SolidShapeRef>(32);

    private static Vector2 ResolveChunkCollisions(PhysicsBody body, ChunkMap chunks, Vector2 nextPos, Vector2 savedForce, float dt)
    {
        const int maxIterations = 12;
        var shapes = ShapesScratch;
        var startPos = nextPos;
        bool sawExternal = false;
        bool sawSprout   = false;
        bool ignoreExternal = false;
        float firstDepth = 0f;
        int itersUsed = 0;

        for (int iter = 0; iter < maxIterations; iter++)
        {
            var bounds = body.Polygon.GetBoundingBox(nextPos).Union(body.Polygon.GetBoundingBox(body.Position));

            // Resolve the SINGLE deepest-penetrating shape this iteration, then re-evaluate.
            bool found = false;
            float bestDepth = 0f;
            Vector2 bestMtv = Vector2.Zero;
            Vector2 bestShapeVel = Vector2.Zero;
            SolidShapeSource bestSrc = SolidShapeSource.External;
            int bestGx = 0, bestGy = 0;

            WorldQuery.FillSolidShapesInRect(chunks, bounds, shapes);
            for (int i = 0; i < shapes.Count; i++)
            {
                var shape = shapes[i];
                if (ignoreExternal && shape.Source == SolidShapeSource.External) continue;
                var hit = Collision.Check(body.Polygon, nextPos, 0f, shape.Polygon, shape.Position, 0f);
                if (!hit.Intersects) continue;
                if (shape.Source == SolidShapeSource.External) sawExternal = true;
                else if (shape.Source == SolidShapeSource.Sprout) sawSprout = true;
                if (!found || hit.Depth > bestDepth + 1e-5f
                    || (MathF.Abs(hit.Depth - bestDepth) <= 1e-5f
                        && MathF.Max(MathF.Abs(hit.MTV.X), MathF.Abs(hit.MTV.Y))
                         > MathF.Max(MathF.Abs(bestMtv.X), MathF.Abs(bestMtv.Y)) + 1e-5f))
                {
                    found = true;
                    bestDepth = hit.Depth;
                    bestMtv = hit.MTV;
                    bestShapeVel = shape.Velocity;
                    bestSrc = shape.Source; bestGx = shape.Gtx; bestGy = shape.Gty;
                }
            }

            if (!found)
            {
                // Multi-tile static ejection sanity check (PH-4): greedy single-tile MTV
                // can walk straight through a thick slab when an embedded body sits past a
                // tile midpoint. If we took >= 2 steps on purely static committed tiles and
                // travelled significantly further than the initial overlap, prefer the true
                // nearest free space from `startPos` so shallow embeddings exit the near face.
                if (itersUsed >= 2 && !sawExternal && !sawSprout)
                {
                    float moved = Vector2.Distance(startPos, nextPos);
                    if (moved > firstDepth + 2f * Epsilon + 1f
                        && TryFindNearestFreePosition(body, chunks, startPos, savedForce, moved - 0.5f, out var closer))
                    {
                        var esc = closer - startPos;
                        if (esc.LengthSquared() > 1e-6f)
                        {
                            var n = Vector2.Normalize(esc);
                            float vn = Vector2.Dot(body.Velocity, n);
                            if (vn < 0f) body.Velocity -= vn * n;
                            UpdateSurfaceConstraint(body, closer, n, Vector2.Zero);
                        }
                        return closer;
                    }
                }
                return nextPos;   // fully resolved — no residual overlap to crush out of
            }

            if (itersUsed == 0) firstDepth = bestDepth;
            itersUsed++;

            var normal = Vector2.Normalize(bestMtv);

            // Moving external platform vs static committed tile pinch guard (PH-5 / MV-7):
            // static terrain is impassable — never let a moving platform push a body into
            // or across a committed ceiling/wall. When pushing out of an external shape
            // drives into a static tile with an opposing normal, drop external push-out
            // and keep the body cleanly on the static side of the wall/ceiling.
            if (bestSrc == SolidShapeSource.External && !ignoreExternal
                && OverlapsOpposingStaticTile(body, chunks, nextPos + bestMtv + normal * Epsilon, normal))
            {
                ignoreExternal = true;
                body.LastCrushMovingSurface = true;
                ClearSurfaceConstraint(body, normal);
                float vnTowardStatic = Vector2.Dot(body.Velocity, normal);
                if (vnTowardStatic > 0f) body.Velocity -= vnTowardStatic * normal;
                // Re-resolve from startPos against non-external shapes only so any prior
                // partial push into the static tile is cleanly undone.
                nextPos = startPos;
                continue;
            }

            nextPos += bestMtv + normal * Epsilon;
            NotePinContact(body, chunks, normal, bestShapeVel, bestSrc, bestGx, bestGy);

            // Zero the *relative* normal velocity so a body landing on a moving
            // surface emerges moving with it along the contact normal
            // For static tiles shape.Velocity is zero and this collapses to absolute.
            float vnRel = Vector2.Dot(body.Velocity - bestShapeVel, normal);
            Vector2 frictionDv = Vector2.Zero;
            bool bounced = false;
            if (vnRel < 0f)
            {
                body.Velocity -= vnRel * normal;
                float mag = MathF.Abs(vnRel);
                RecordImpulse(body, mag, mag, normal);
                bounced = TryBounce(body, mag, out float e);
                if (bounced)
                {
                    // Carry-zero already applied above (relative normal V = 0). Stack
                    // the rebound on top: net Δv = -(1+e)·vnRel·normal, i.e. body
                    // emerges moving away from the surface at e·|vnRel|.
                    body.Velocity -= vnRel * e * normal;
                }
                else
                {
                    frictionDv = ApplyFrictionAtImpact(body, normal, bestShapeVel, ComputeFrictionForNormal(body, normal), savedForce, dt);
                }
                if (bestShapeVel.LengthSquared() > 1f) body.LastCrushMovingSurface = true;
                body.ContactEvents.Add(new ContactEvent(normal, bestShapeVel, vnRel,
                    bounced ? ContactOutcome.Bounce : ContactOutcome.Stop,
                    bounced ? e : 0f));
                // Damage is no longer fired here — see ApplyContactDamage, which
                // walks body.Constraints once per StepSwept after all impulses
                // have been delivered to their per-contact LastImpulse fields.
            }

            if (bounced)
            {
                ClearSurfaceConstraint(body, normal);
            }
            else
            {
                var sd = UpdateSurfaceConstraint(body, nextPos, normal, bestShapeVel);
                // Accumulate impulse delivered TO the body through this contact: the
                // normal-resolve component (-vnRel*normal — sign matches "force on
                // body") plus any tangential friction delta.
                if (vnRel < 0f) sd.LastImpulse += -vnRel * normal;
                sd.LastImpulse += frictionDv;
            }
        }

        // Budget exhausted and the body is STILL overlapping — the loop only falls
        // through here, the resolved path returns above.
        //
        // Sprouts are the first escape hatch: a block that grew into the body loses and
        // bills SproutCrushCount. Committed tiles are never destroyed here.
        int crushedBefore = body.SproutCrushCount;
        CrushOverlappingSprouts(body, chunks, nextPos);
        if (body.SproutCrushCount > crushedBefore) return nextPos;

        // Committed-tile wedge escape (PH-3, FZ-2): greedy single-tile MTV oscillated
        // between opposing tiles (e.g. a block committed above a standing head with open
        // air to the side, or a body embedded inside a rock slab). Find the nearest
        // collision-free pocket around `startPos` rather than leaving the body entombed.
        const float MaxEscapeRadius = 56f;
        if (TryFindNearestFreePosition(body, chunks, startPos, savedForce, MaxEscapeRadius, out var escaped))
        {
            var esc = escaped - startPos;
            if (esc.LengthSquared() > 1e-6f)
            {
                var n = Vector2.Normalize(esc);
                float vn = Vector2.Dot(body.Velocity, n);
                if (vn < 0f) body.Velocity -= vn * n;
                UpdateSurfaceConstraint(body, escaped, n, Vector2.Zero);
            }
            return escaped;
        }

        return startPos;
    }

    // True when `body` at `pos` overlaps any non-External static tile whose MTV pushes
    // back against `pushDir` (opposing normal). Used to prevent moving external platforms
    // from carrying a body into or through committed terrain (PH-5 / MV-7).
    private static bool OverlapsOpposingStaticTile(PhysicsBody body, ChunkMap chunks, Vector2 pos, Vector2 pushDir)
    {
        var shapes = ProbeShapesScratch;
        WorldQuery.FillSolidShapesInRect(chunks, body.Polygon.GetBoundingBox(pos), shapes);
        for (int i = 0; i < shapes.Count; i++)
        {
            var s = shapes[i];
            if (s.Source != SolidShapeSource.Tile) continue;
            var hit = Collision.Check(body.Polygon, pos, 0f, s.Polygon, s.Position, 0f);
            if (!hit.Intersects) continue;
            if (Vector2.Dot(Vector2.Normalize(hit.MTV), pushDir) < -0.5f) return true;
        }
        return false;
    }

    private static bool HasAnyOverlap(PhysicsBody body, ChunkMap chunks, Vector2 pos, bool includeExternal = true)
    {
        var shapes = ProbeShapesScratch;
        WorldQuery.FillSolidShapesInRect(chunks, body.Polygon.GetBoundingBox(pos), shapes);
        for (int i = 0; i < shapes.Count; i++)
        {
            var s = shapes[i];
            if (!includeExternal && s.Source == SolidShapeSource.External) continue;
            if (Collision.Check(body.Polygon, pos, 0f, s.Polygon, s.Position, 0f).Intersects)
                return true;
        }
        return false;
    }

    // Expanding-ring nearest-free-space search around `origin` (PH-3, PH-4, FZ-2).
    // Only invoked when greedy single-tile MTV fails or walks past adjacent tiles, so
    // normal gameplay pays zero cost. Coarse 2 px expanding square rings find the nearest
    // free pocket (stopping once the current ring exceeds the best distance), then binary
    // refinement along the escape ray pulls the body snugly onto the surface + Epsilon.
    // Tie-breaks are mirror-symmetric: prefer strictly closer, then higher (smaller Y),
    // then along horizontal velocity/force if non-zero.
    private static bool TryFindNearestFreePosition(
        PhysicsBody body, ChunkMap chunks, Vector2 origin, Vector2 savedForce,
        float maxRadius, out Vector2 bestPos)
    {
        bestPos = origin;
        if (maxRadius <= 0f) return false;

        const float Step = 2f;
        int maxRing = (int)MathF.Ceiling(maxRadius / Step);
        float bestD2 = maxRadius * maxRadius;
        bool found = false;
        Vector2 bestCoarse = origin;
        float prefX = MathF.Abs(body.Velocity.X) > 1e-3f ? body.Velocity.X : savedForce.X;

        // First probe exact cardinal rays at fine 0.5 px intervals up to maxRadius — handles
        // straight-up slab escapes and horizontal head-block escapes with minimal probes and
        // gives an immediate tight upper bound `bestD2` that prunes the 2D ring scan.
        const float RayStep = 0.5f;
        int raySteps = (int)MathF.Ceiling(maxRadius / RayStep);
        Span<Vector2> dirs = stackalloc Vector2[4]
        {
            new Vector2(0f, -1f),
            new Vector2(-1f, 0f),
            new Vector2(1f, 0f),
            new Vector2(0f, 1f),
        };
        for (int d = 0; d < 4; d++)
        {
            var dir = dirs[d];
            for (int k = 1; k <= raySteps; k++)
            {
                float dist = k * RayStep;
                float d2 = dist * dist;
                if (d2 > bestD2 + 1e-4f) break;
                var q = origin + dir * dist;
                if (HasAnyOverlap(body, chunks, q)) continue;
                if (IsBetterEscape(q, origin, d2, bestCoarse, bestD2, found, prefX))
                {
                    found = true;
                    bestD2 = d2;
                    bestCoarse = q;
                }
                break;
            }
        }

        // Expanding 2D rings to catch diagonal free pockets (corners / L-shapes).
        int ringLimit = found ? Math.Min(maxRing, (int)MathF.Ceiling(MathF.Sqrt(bestD2) / Step)) : maxRing;
        for (int r = 1; r <= ringLimit; r++)
        {
            float minPossible = r * Step;
            if (found && minPossible * minPossible > bestD2 + 1e-4f) break;

            for (int ix = -r; ix <= r; ix++)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    int iy = side * r;
                    TestCandidate(ix, iy);
                }
            }
            for (int iy = -r + 1; iy <= r - 1; iy++)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    int ix = side * r;
                    TestCandidate(ix, iy);
                }
            }

            if (found)
                ringLimit = Math.Min(ringLimit, (int)MathF.Ceiling(MathF.Sqrt(bestD2) / Step));

            void TestCandidate(int ix, int iy)
            {
                float dx = ix * Step, dy = iy * Step;
                float d2 = dx * dx + dy * dy;
                if (d2 > bestD2 + 1e-4f) return;
                var q = new Vector2(origin.X + dx, origin.Y + dy);
                if (HasAnyOverlap(body, chunks, q)) return;
                if (IsBetterEscape(q, origin, d2, bestCoarse, bestD2, found, prefX))
                {
                    found = true;
                    bestD2 = d2;
                    bestCoarse = q;
                }
            }
        }

        if (!found) return false;

        // Refine along origin → bestCoarse to land snugly at surface clearance + Epsilon
        // without overshooting by a coarse grid step.
        float lo = 0f, hi = 1f;
        for (int it = 0; it < 6; it++)
        {
            float mid = 0.5f * (lo + hi);
            var q = Vector2.Lerp(origin, bestCoarse, mid);
            if (HasAnyOverlap(body, chunks, q)) lo = mid;
            else hi = mid;
        }
        var refined = Vector2.Lerp(origin, bestCoarse, hi);
        var escDir = refined - origin;
        if (escDir.LengthSquared() > 1e-6f)
        {
            var backed = refined + Vector2.Normalize(escDir) * Epsilon;
            if (!HasAnyOverlap(body, chunks, backed)) refined = backed;
        }
        bestPos = refined;
        return true;
    }

    private static bool IsBetterEscape(Vector2 cand, Vector2 origin, float candD2,
                                       Vector2 cur, float curD2, bool hasCur, float prefX)
    {
        if (!hasCur) return true;
        if (candD2 < curD2 - 1e-3f) return true;
        if (candD2 > curD2 + 1e-3f) return false;
        // Tied distance: prefer escaping UPWARD (smaller Y).
        if (cand.Y < cur.Y - 1e-3f) return true;
        if (cand.Y > cur.Y + 1e-3f) return false;
        // Horizontal mirror tie: follow velocity/force direction if non-zero.
        if (MathF.Abs(prefX) > 1e-3f)
        {
            float cDot = (cand.X - origin.X) * prefX;
            float bDot = (cur.X  - origin.X) * prefX;
            if (cDot > bDot + 1e-3f) return true;
            if (cDot < bDot - 1e-3f) return false;
        }
        return false;
    }

    // Destroy every growing sprout whose face volume overlaps the body at `pos`, and
    // count them on the body so PlayerCharacter can turn it into HP loss. Called only
    // from the give-up path above, so the common case pays nothing.
    private static void CrushOverlappingSprouts(PhysicsBody body, ChunkMap chunks, Vector2 pos)
    {
        if (chunks.Graph.Growing.Count == 0) return;
        var bounds = body.Polygon.GetBoundingBox(pos);
        List<(int gtx, int gty)> doomed = null;
        var shapes = ShapesScratch;
        WorldQuery.FillSolidShapesInRect(chunks, bounds, shapes);
        for (int i = 0; i < shapes.Count; i++)
        {
            var shape = shapes[i];
            if (shape.Source != SolidShapeSource.Sprout) continue;
            var hit = Collision.Check(body.Polygon, pos, 0f, shape.Polygon, shape.Position, 0f);
            if (!hit.Intersects) continue;
            // A multi-face sprout emits one volume per face, so the same cell can show up
            // several times; break it once.
            (doomed ??= new List<(int, int)>()).Add((shape.Gtx, shape.Gty));
        }
        if (doomed == null) return;

        // Materialize the list before breaking: BreakCell mutates the graph the query
        // above iterates, and it cancels neighbouring sprouts via DropSupportFor.
        for (int i = 0; i < doomed.Count; i++)
        {
            bool dup = false;
            for (int j = 0; j < i; j++)
                if (doomed[j] == doomed[i]) { dup = true; break; }
            if (dup) continue;
            int weight = 1;
            if (chunks.Graph.TryGet(doomed[i].gtx, doomed[i].gty, out var node)
                && node.Source == SproutSource.Boss && node.Type == TileType.Foam)
                weight = BossCrushWeight;
            if (chunks.BreakCell(doomed[i].gtx, doomed[i].gty)) body.SproutCrushCount += weight;
        }
    }

    // Crush counts one boss-foam sprout bills (SproutSource.Boss + Foam: the hand boss's
    // crushing waves). PlayerCharacter turns each count into SproutCrushDamage HP, so a
    // boss wave squeezes several times harder than the player's own foam.
    public const int BossCrushWeight = 2;

    // dv/dt = −k|v|v, integrated semi-implicitly (v ← v / (1 + k|v|dt)): exact in
    // direction, never overshoots zero or reverses however large k·|v|·dt gets.
    // Public form is for predictors that mirror the step (BallisticPredictor).
    // Fold one collision's impulse into the body's per-step accumulators. `crush` is the
    // hard-stop share of `raw` (see PhysicsBody.LastCrushImpulse); paths with no
    // material to cushion them pass the same value twice.
    //
    // Raw is a max over hits, crush a VECTOR SUM. One stop is routinely delivered as
    // several hits in a step — a hex body landing on a tile seam meets a bevel first and
    // the flat face after, each taking a slice of the Δv — and the max of the slices
    // under-billed a 475 px/s landing as 350. The sum puts the slices back together
    // without double-counting: each hit only removes velocity the previous ones left.
    // A launched body bounces at its launch's restitution above this approach speed,
    // whatever its Impact profile says (a slammed body pops back up for the follow-up).
    // Velocity-gated Coulomb impact friction, applied ONCE at the end of
    // ResolveChunkCollisionsSwept perpendicular to the step's net normal impulse
    // J_n = Σ Δv_n. Below ImpactFrictionMinSpeed (220 px/s — above walk/air/walljump/dash)
    // this stays completely off; above it, ramps smoothly to full μ over RampWidth so
    // hard bevel/stair impacts scrub violent sideways/upward slingshots without creating
    // order-dependent asymmetry inside concave step pockets.
    public const float ImpactFrictionMinSpeed  = 220f;
    public const float ImpactFrictionRampWidth = 80f;
    public const float ImpactFrictionMu        = 0.5f;

    private const float LaunchBounceMinSpeed = 150f;

    // Whether a hard stop at approach speed `vnAbs` rebounds, and with what restitution:
    // the body's Impact profile (above its own threshold), or the live launch's Bounce
    // (Launch.Bounce via body.LaunchBounce) when that is higher.
    private static bool TryBounce(PhysicsBody body, float vnAbs, out float e)
    {
        e = 0f;
        if (body.Impact != null && body.Impact.BounceRestitution > 0f && vnAbs >= body.Impact.BounceImpulseThreshold)
            e = body.Impact.BounceRestitution;
        float lb = MathF.Max(body.LaunchBounce, body.HeldBounce);
        if (lb > e && vnAbs >= LaunchBounceMinSpeed)
            e = lb;
        return e > 0f;
    }

    private static void RecordImpulse(PhysicsBody body, float raw, float crush, Vector2 normal)
    {
        if (raw > body.LastImpulseMagnitude) body.LastImpulseMagnitude = raw;
        body.CrushDvThisStep += crush * normal;
        float sum = body.CrushDvThisStep.Length();
        if (sum > body.LastCrushImpulse) body.LastCrushImpulse = sum;
    }

    private static void ApplyQuadraticDrag(PhysicsBody body, float dt)
        => body.Velocity = QuadraticDrag(body.Velocity, body.QuadraticDrag, dt);

    public static Vector2 QuadraticDrag(Vector2 v, float k, float dt)
    {
        if (k <= 0f) return v;
        float speed = v.Length();
        return speed > 0f ? v / (1f + k * speed * dt) : v;
    }

    public static void StepSwept(
        IReadOnlyList<PhysicsBody> bodies,
        ChunkMap chunks,
        float dt,
        Vector2 gravity)
    {
        foreach (var body in bodies)
        {
            body.ContactEvents.Clear();
            Vector2 savedForce = body.AppliedForce;
            body.Velocity += body.AppliedForce * dt;
            body.AppliedForce = Vector2.Zero;
            body.Velocity += gravity * dt;
            ApplyQuadraticDrag(body, dt);
            // Reset per-step impulse accumulator. Resolve* paths max this against
            // each collision's |vnRel|; the largest one is what callers (e.g.
            // PlayerCharacter.Update) read post-step for crush-damage dispatch.
            body.LastImpulseMagnitude = 0f;
            body.LastCrushImpulse = 0f;
            body.LastCrushMovingSurface = false;
            body.CrushDvThisStep = Vector2.Zero;
            body.SproutCrushCount = 0;
            body.WavePinned = false;
            body.PinPushNormals.Clear();
            body.PinStaticNormals.Clear();

            // Terrain-transparent bodies just integrate (see PhysicsBody.IgnoreTiles).
            if (body.IgnoreTiles)
            {
                body.PrevNormalDv = Vector2.Zero;
                body.Position += body.Velocity * dt;
                continue;
            }
            // Zero per-contact LastImpulse so accumulation below reflects only this
            // step. Both Maintained (solver-owned) and soft (state-owned) contacts
            // get reset — readers expect "impulse during the most recent StepSwept".
            foreach (var c in body.Constraints) c.LastImpulse = Vector2.Zero;

            // Advect each solver-owned contact's anchor with its surface: the plane
            // it represents is MOVING, and both the carry-zero distance check below
            // and the end-of-step separation prune measure against this point. Left
            // static, a body riding a moving surface (a growing sprout's push)
            // "separates" from the stale stamp by surfaceSpeed·dt every frame and
            // the contact is pruned mid-push — which is why moving-surface contacts
            // never survived to be seen by the movement layer. Static surfaces have
            // zero velocity and are untouched; the query-driven refresh at the
            // bottom of the step re-trues both position drift and velocity.
            foreach (var c in body.Constraints)
                if (c is SurfaceDistance msd) msd.Position += msd.SurfaceVelocity * dt;

            foreach (var c in body.Constraints)
            {
                if (c is not SurfaceContact sc) continue;
                float dist = Vector2.Dot(body.Position - sc.Position, sc.Normal);
                if (dist < sc.MinDistance)
                {
                    // Zero the *relative* normal velocity (body − surface) so a body
                    // resting on a moving surface inherits its motion. For a static
                    // surface SurfaceVelocity is zero and this collapses to the old form.
                    float vnRel = Vector2.Dot(body.Velocity - sc.SurfaceVelocity, sc.Normal);
                    if (vnRel < 0f)
                    {
                        body.Velocity -= vnRel * sc.Normal;
                        sc.LastImpulse += -vnRel * sc.Normal;
                        float mag = MathF.Abs(vnRel);
                        RecordImpulse(body, mag, mag, sc.Normal);
                    }
                }
                // See the matching note in Step(): friction is gated on contact
                // presence, not on the impulse condition, so soft spring contacts
                // still brake tangential motion in steady state. Skip friction on
                // hard tile constraints when the body is already separating cleanly
                // away (e.g. rebounding or launched off the surface).
                if (c is FloatingSurfaceDistance
                    || Vector2.Dot(body.Velocity - sc.SurfaceVelocity, sc.Normal) <= 10f)
                {
                    ApplyContactFriction(body, sc, savedForce, dt);
                }
            }

            // Depenetration pre-pass. The swept solver only ejects by Epsilon per bounce
            // when the body starts overlapping a shape — fine for static tiles the body
            // never enters, but a TileSprout that flipped to Solid mid-overlap can leave
            // the body wedged by several px, and 4 bounces × 0.5 px isn't enough. Discrete
            // ResolveChunkCollisions applies the full MTV per iter (cap 8), so it cleanly
            // ejects from any starting overlap before the sweep begins.
            body.Position = ResolveChunkCollisions(body, chunks, body.Position, savedForce, dt);

            body.Position = ResolveChunkCollisionsSwept(body, chunks, body.Position, body.Position + body.Velocity * dt, savedForce, dt);

            var cons = body.Constraints;
            int write = 0;
            for (int ci = 0; ci < cons.Count; ci++)
            {
                var c = cons[ci];
                if (c is SurfaceDistance sd)
                {
                    float allow = 2f * Epsilon
                        + MathF.Max(0f, Vector2.Dot(sd.SurfaceVelocity, sd.Normal)) * dt;
                    float sep = Vector2.Dot(body.Position - sd.Position, sd.Normal);
                    if (sep > allow || sep < -allow) continue;
                    if (!TryFindContactSurface(chunks, body, sd.Normal, out var surfaceVel)) continue;
                    sd.SurfaceVelocity = surfaceVel;
                }
                cons[write++] = c;
            }
            if (write < cons.Count) cons.RemoveRange(write, cons.Count - write);

            body.WavePinned = ProbeWavePin(body, chunks);
        }
    }

    // Wall pin (todo #2, see PhysicsBody.WavePinned): among the body's surviving solver
    // contacts, is there one whose surface is advancing on the body (a growing sprout,
    // SurfaceVelocity·Normal > MinPinPush) and belongs to an AVALANCHE (wave-tagged
    // node), opposed by a STATIC contact (normals more than ~120° apart) — the wall or
    // roof it is driving the body into? Avalanche-only on purpose: ordinary building
    // beside yourself in a corridor is not an attack. No owner filter, matching the
    // sprout crush path (a launcher can pin themselves). Pure query, no allocation.
    private const float MinPinPush    = 20f;
    private const float PinOpposeDot  = -0.5f;
    private static bool ProbeWavePin(PhysicsBody body, ChunkMap chunks)
    {
        // Contacts resolved during this step (NotePinContact). The surviving solver
        // contacts alone miss most pins: a sprout's push hands the body the face's
        // velocity, so the sandwich usually lasts only the step it happened in.
        foreach (var p in body.PinPushNormals)
        foreach (var w in body.PinStaticNormals)
            if (Vector2.Dot(p, w) < PinOpposeDot) return true;

        var cons = body.Constraints;
        for (int i = 0; i < cons.Count; i++)
        {
            if (cons[i] is not SurfaceDistance push) continue;
            if (Vector2.Dot(push.SurfaceVelocity, push.Normal) <= MinPinPush) continue;
            bool opposed = false;
            for (int j = 0; j < cons.Count && !opposed; j++)
                opposed = j != i && cons[j] is SurfaceDistance wall
                       && wall.SurfaceVelocity == Vector2.Zero
                       && Vector2.Dot(wall.Normal, push.Normal) < PinOpposeDot;
            if (!opposed) continue;
            if (IsWaveSproutBehind(chunks, body, push.Normal)) return true;
            foreach (var w in body.PinStaticNormals)
                if (Vector2.Dot(push.Normal, w) < PinOpposeDot && IsWaveSproutBehind(chunks, body, push.Normal)) return true;
        }
        foreach (var p in body.PinPushNormals)
            for (int j = 0; j < cons.Count; j++)
                if (cons[j] is SurfaceDistance wall && wall.SurfaceVelocity == Vector2.Zero
                    && Vector2.Dot(wall.Normal, p) < PinOpposeDot) return true;
        return false;
    }

    // One resolved contact this step: a wave-tagged growing sprout advancing on the body
    // along `normal`, or a static surface. Bounded (a step resolves at most 12 + 4).
    private static void NotePinContact(PhysicsBody body, ChunkMap chunks, Vector2 normal,
                                       Vector2 shapeVel, SolidShapeSource src, int gtx, int gty)
    {
        if (shapeVel == Vector2.Zero)
        {
            if (body.PinStaticNormals.Count < 16) body.PinStaticNormals.Add(normal);
            return;
        }
        if (src != SolidShapeSource.Sprout || Vector2.Dot(shapeVel, normal) <= MinPinPush) return;
        if (!chunks.Graph.TryGet(gtx, gty, out var node) || node.WaveId.IsNone) return;
        if (body.PinPushNormals.Count < 16) body.PinPushNormals.Add(normal);
    }

    // Same face strip TryFindContactSurface uses: is a wave-tagged growing sprout behind
    // the body's face along −normal, advancing on it?
    private static bool IsWaveSproutBehind(ChunkMap chunks, PhysicsBody body, Vector2 normal)
    {
        const float probe = 2f;
        var bounds = body.Polygon.GetBounds(body.Position);
        BoundingBox strip;
        if (MathF.Abs(normal.Y) >= MathF.Abs(normal.X))
            strip = normal.Y < 0
                ? new BoundingBox(bounds.Left, bounds.Bottom,         bounds.Right, bounds.Bottom + probe)
                : new BoundingBox(bounds.Left, bounds.Top - probe,    bounds.Right, bounds.Top);
        else
            strip = normal.X < 0
                ? new BoundingBox(bounds.Right,         bounds.Top, bounds.Right + probe, bounds.Bottom)
                : new BoundingBox(bounds.Left - probe,  bounds.Top, bounds.Left,          bounds.Bottom);
        if (chunks.Graph.Growing.Count == 0) return false;
        const float half = Chunk.TileSize * 0.5f;
        foreach (var s in chunks.Graph.Growing)
        {
            if (s.WaveId.IsNone || s.Layer != TileZLayer.Mid) continue;
            foreach (var face in TileSproutNode.FaceOrder)
            {
                if ((s.Faces & face) == 0) continue;
                var c = s.VolumeCenter(face);
                if (c.X + half <= strip.Left || c.X - half >= strip.Right) continue;
                if (c.Y + half <= strip.Top  || c.Y - half >= strip.Bottom) continue;
                if (Vector2.Dot(s.VolumeVelocity(face), normal) > 0f) return true;
            }
        }
        return false;
    }

    private static Vector2 ResolveChunkCollisionsSwept(PhysicsBody body, ChunkMap chunks, Vector2 pos, Vector2 targetPos, Vector2 savedForce, float dt)
    {
        const int maxBounces = 4;
        var shapes = ShapesScratch;

        var displacement = targetPos - pos;
        float remainingDt = dt;
        Vector2 prevNormalDv = body.PrevNormalDv;
        Vector2 netNormalDv = Vector2.Zero;
        Vector2 weightedSurfVel = Vector2.Zero;
        float netNormalWeight = 0f;

        int bounce = 0;
        for (; bounce < maxBounces; bounce++)
        {
            if (displacement.LengthSquared() < 0.001f) break;

            var sweptBounds = GetSweptBounds(body.Polygon, pos, displacement);
            bool anyHit = false;
            float minT = 1f;
            Vector2 hitNormal = Vector2.Zero;
            Vector2 hitSurfaceVel = Vector2.Zero;
            SolidShapeSource hitSrc = SolidShapeSource.External;
            int hitGx = 0, hitGy = 0;
            float hitFriction = 0f;
            bool hitFromFloating = false;
            FloatingSurfaceDistance hitFsd = null;

            WorldQuery.FillSolidShapesInRect(chunks, sweptBounds, shapes);
            for (int i = 0; i < shapes.Count; i++)
            {
                var shape = shapes[i];
                var swept = Collision.Swept(body.Polygon, pos, 0f, displacement, shape.Polygon, shape.Position, 0f);
                if (!swept.Hit) continue;
                // Skip a moving external platform that is already overlapping because a
                // static wall/ceiling prevented pushing out of it (PH-5): let gravity and
                // static tiles govern the body while the platform passes through.
                if (shape.Source == SolidShapeSource.External && swept.T == 0f && swept.Normal == Vector2.Zero)
                {
                    var ov = Collision.Check(body.Polygon, pos, 0f, shape.Polygon, shape.Position, 0f);
                    if (ov.Intersects && OverlapsOpposingStaticTile(body, chunks, pos + ov.MTV + Vector2.Normalize(ov.MTV) * Epsilon, Vector2.Normalize(ov.MTV)))
                        continue;
                }

                const float TieEps = 1e-5f;
                bool better;
                if (!anyHit || swept.T < minT - TieEps)
                    better = true;
                else if (swept.T <= minT + TieEps)
                {
                    // Existing overlap (Normal == Zero at T == 0) always takes priority over
                    // grazing touches; otherwise prefer the normal most directly opposing
                    // displacement (mirror-symmetric at flat floor seams, PH-2 / EN-6).
                    if (swept.Normal == Vector2.Zero && hitNormal != Vector2.Zero)
                        better = true;
                    else if (hitNormal == Vector2.Zero && swept.Normal != Vector2.Zero)
                        better = false;
                    else
                    {
                        float newOpp = -Vector2.Dot(swept.Normal, displacement);
                        float curOpp = -Vector2.Dot(hitNormal, displacement);
                        better = newOpp > curOpp + TieEps;
                    }
                }
                else
                    better = false;

                if (!better) continue;

                minT = swept.T;
                hitNormal = swept.Normal;
                hitSurfaceVel = shape.Velocity;
                hitSrc = shape.Source; hitGx = shape.Gtx; hitGy = shape.Gty;
                hitFriction = ComputeFrictionForNormal(body, swept.Normal);
                anyHit = true;
                hitFromFloating = false;
                hitFsd = null;
            }

            // Treat each FloatingSurfaceDistance as a plane the body sweeps against.
            foreach (var c in body.Constraints)
            {
                if (c is not FloatingSurfaceDistance fsd) continue;
                float dn = Vector2.Dot(displacement, fsd.Normal);
                if (dn >= 0f) continue;
                float distNow = Vector2.Dot(pos - fsd.Position, fsd.Normal);
                float t = (fsd.MinDistance - distNow) / dn;
                if (t < 0f || t > minT) continue;
                minT = t;
                hitNormal = fsd.Normal;
                hitSurfaceVel = fsd.SurfaceVelocity;
                hitFriction = fsd.Friction;
                anyHit = true;
                hitFromFloating = true;
                hitFsd = fsd;
            }

            if (!anyHit) break;

            // Already overlapping at start of step: resolve at `pos` without advancing into
            // solid terrain along `displacement` (FZ-2: a deeply buried body must never
            // free-fall through intact rock). If still buried, kill velocity.
            if (hitNormal == Vector2.Zero)
            {
                pos = ResolveChunkCollisions(body, chunks, pos, savedForce, dt);
                if (HasAnyOverlap(body, chunks, pos, includeExternal: false))
                    body.Velocity = Vector2.Zero;
                displacement = Vector2.Zero;
                break;
            }

            pos += displacement * minT + hitNormal * Epsilon;
            if (!hitFromFloating) NotePinContact(body, chunks, hitNormal, hitSurfaceVel, hitSrc, hitGx, hitGy);
            displacement *= 1f - minT;
            remainingDt  *= 1f - minT;

            // Carry-zero with absorption cap: the body would ideally lose
            // |vnRel| of inbound normal velocity (full stop along normal). But
            // the impacted tile face can only absorb so much impulse before it
            // breaks; beyond that the body keeps the surplus as continued
            // inbound velocity, which the NEXT sweep iteration sees against
            // the layer behind. Per cell, absorption capacity = impulse
            // required to (a) cross body.Impact.ImpulseThreshold and (b) drive
            // remaining HP to zero given DamagePerUnitImpulse. Summed across
            // the cells in the impact strip, that's the cap on impulse
            // delivered through this contact. If idealImpulse ≤ totalCap the
            // body absorbs fully (carry-zero, same as before); if it exceeds
            // the cap the cells break and the body plows on.
            float vnRel = Vector2.Dot(body.Velocity - hitSurfaceVel, hitNormal);
            Vector2 frictionDv = Vector2.Zero;
            float dvNormalMag = 0f;
            bool brokeThrough = false;
            bool bounced = false;
            if (vnRel < 0f)
            {
                float vnAbs = MathF.Abs(vnRel);
                float dvCapMag = vnAbs;
                // Speed the body would have arrived with had the material it destroyed
                // not cushioned the hit — what the crush Δv is measured from. Stays vnAbs
                // when nothing broke.
                float vnHard = vnAbs;

                if (!hitFromFloating && body.Impact != null)
                {
                    // Two questions that used to share one answer, now asked separately.
                    //
                    // WHAT BREAKS is a field problem: the impact's kinetic energy spreads
                    // through the surrounding rock and takes out everything it can afford,
                    // which is what opens a crater instead of a body-width hole. See
                    // ImpactSpringField.
                    //
                    // WHETHER THE BODY CARRIES ON is a much narrower question about the
                    // cells directly in its way. Conflating the two is why widening the
                    // damaged region used to be dangerous: the old absorption cap summed
                    // over every damaged cell, so a wider region made break-through
                    // proportionally harder and the body simply bounced off everything.
                    var pathCells = _impactCellsScratch ??= new(4);
                    ComputeImpactCells(body, pos, hitNormal, hitSrc, hitGx, hitGy, chunks, pathCells);
                    if (pathCells.Count > 0)
                    {
                        float mass = MathF.Max(body.Impact.Mass * body.ImpactMassScale, 1e-6f);
                        float ke = 0.5f * mass * vnAbs * vnAbs;
                        var seed = pathCells[0];

                        var impact = ImpactSpringField.Apply(
                            chunks, seed.gtx, seed.gty, -hitNormal,
                            ImpactSpringField.HpForEnergy(ke), pathCells);

                        // Rock that gave way took its share of the impact as it crumbled
                        // instead of handing it straight back to the body, so that energy
                        // is a soft stop. Only BROKEN cells count: energy a material shrugged
                        // off elastically or as a chip (all of it, for Hardened) came back
                        // as a hard stop, and bills as one.
                        float cushion = ImpactSpringField.EnergyForHp(impact.HpBroken);
                        vnHard = MathF.Sqrt(2f * MathF.Max(0f, ke - cushion) / mass);

                        if (impact.PathCleared)
                        {
                            // Kinetic energy is spent on the HP it destroyed; whatever is
                            // left keeps the body moving into the gap. Energy rather than
                            // impulse is the right currency for breaking material, and it
                            // makes the deceleration fall out of the same accounting that
                            // decided what broke.
                            float spent = ImpactSpringField.EnergyForHp(impact.HpConsumed);
                            float remainingKe = MathF.Max(0f, ke - spent);
                            if (remainingKe <= ke * 1e-5f) remainingKe = 0f;
                            float vnAfter = MathF.Sqrt(2f * remainingKe / mass);
                            if (vnAfter < vnAbs)
                            {
                                dvCapMag = vnAbs - vnAfter;
                                brokeThrough = true;
                            }
                        }
                        // Path still blocked ⇒ dvCapMag stays at vnAbs: the body stops dead
                        // even though it may have cratered the rock to either side.
                    }
                }

                dvNormalMag = dvCapMag;
                body.Velocity += dvCapMag * hitNormal;
                // The hard part of the stop: the Δv from the cushioned arrival speed down
                // to whatever the body keeps moving at (vnAbs − dvCapMag after a break-
                // through, 0 after a dead stop).
                float crushMag = MathF.Min(dvCapMag, MathF.Max(0f, vnHard - (vnAbs - dvCapMag)));
                RecordImpulse(body, dvCapMag, crushMag, hitNormal);

                // Bounce only on hard-stop (no break-through). A break-through
                // body is already carrying inbound momentum into the empty
                // space behind the broken cells — restitution on top would
                // double-count the redirect.
                float e = 0f;
                bounced = !brokeThrough && TryBounce(body, vnAbs, out e);
                if (bounced)
                {
                    body.Velocity -= vnRel * e * hitNormal;
                }
                else if (hitFromFloating || vnAbs < ImpactFrictionMinSpeed)
                {
                    // Resting/sliding friction only on low-speed or floating contacts;
                    // hard tile impacts defer to end-of-step net-normal Coulomb friction
                    // so multi-face corners resolve order-independently.
                    frictionDv = ApplyFrictionAtImpact(body, hitNormal, hitSurfaceVel, hitFriction, savedForce, dt);
                }
                if (!hitFromFloating)
                {
                    float dvN = bounced ? dvNormalMag - vnRel * e : dvNormalMag;
                    netNormalDv     += dvN * hitNormal;
                    weightedSurfVel += dvN * hitSurfaceVel;
                    netNormalWeight += dvN;
                }
                if (hitSurfaceVel.LengthSquared() > 1f) body.LastCrushMovingSurface = true;
                body.ContactEvents.Add(new ContactEvent(hitNormal, hitSurfaceVel, vnRel,
                    brokeThrough ? ContactOutcome.BreakThrough
                                 : bounced ? ContactOutcome.Bounce : ContactOutcome.Stop,
                    bounced ? e : 0f));
            }

            if (bounced)
            {
                // Advance the remaining fraction of the step along the post-bounce
                // velocity instead of sliding along the struck face into neighbouring steps.
                displacement = body.Velocity * remainingDt;
            }
            else
            {
                float dn2 = Vector2.Dot(displacement, hitNormal);
                if (dn2 < 0f)
                {
                    if (brokeThrough)
                    {
                        // Body retains (vnRel + dvCapMag) of inbound normal velocity
                        // (still negative — going INTO surface). Match that fraction
                        // in the displacement so the next iteration's sweep starts
                        // from a consistent position/velocity pair.
                        float retainRatio = (vnRel + dvNormalMag) / vnRel;  // ∈ (0, 1]
                        displacement -= dn2 * (1f - retainRatio) * hitNormal;
                    }
                    else
                    {
                        displacement -= dn2 * hitNormal;
                    }
                }
            }

            // The contact this impulse is delivered through: tile-hit creates/refreshes
            // a solver-owned SurfaceDistance; FSD-hit already has the state-owned
            // contact. LastImpulse reflects the impulse actually delivered (clipped
            // by the absorption cap), not the would-be impulse. Skip stamping a sticky
            // SurfaceDistance on a bounce so next step doesn't brake the rebounding body.
            if (bounced && !hitFromFloating)
            {
                ClearSurfaceConstraint(body, hitNormal);
            }
            else
            {
                SurfaceContact contact = hitFromFloating
                    ? hitFsd
                    : UpdateSurfaceConstraint(body, pos, hitNormal, hitSurfaceVel);
                if (contact != null)
                {
                    if (vnRel < 0f) contact.LastImpulse += dvNormalMag * hitNormal;
                    contact.LastImpulse += frictionDv;
                }
            }
        }

        // Every other way out of the loop leaves `displacement` safe to apply as-is: the
        // `!anyHit` break has just proven the path is clear, and the remaining breaks
        // zero it. Falling out the bottom is the one exit that does not — a fast body
        // plowing through terrain spends one bounce per broken layer, so four layers in
        // it runs out of budget mid-swing with travel still owed. `pos` is collision-
        // valid (every iteration leaves it at a contact point pushed out along its
        // normal), but `pos + displacement` has never been tested against anything.
        // Applying it unchecked deposits the body wherever the remainder ends up — at
        // dive speed, tens of pixels past the face it should have stopped at, and
        // routinely inside tiles it never broke. Nothing recovers it from there: the
        // discrete push-out cannot escape a body enclosed on several sides, and the
        // give-up path only crushes sprouts, deliberately sparing committed tiles.
        // Advance as far as the next surface allows and stop there instead. Gated on
        // exhaustion so the common path pays nothing.
        if (bounce >= maxBounces)
            displacement = ClipToFirstContact(body, chunks, pos, displacement);

        body.PrevNormalDv = netNormalDv;
        ApplyDelayedImpactFriction(body, netNormalDv, prevNormalDv, weightedSurfVel, netNormalWeight);

        return pos + displacement;
    }

    // Delayed Coulomb impact friction: applied once after the sweep resolves using the
    // step's net normal impulse J_n = Σ Δv_n. Because multi-face corners sum their
    // orthogonal normal impulses into one effective normal before scrubbing tangential
    // velocity, tread→riser and riser→tread produce the same rebound. When this step is
    // a floor/bevel hit immediately following an orthogonal hard hit on the previous
    // frame (2-frame riser→tread corner), combines both normals so frame N's rebound is
    // preserved. Vertical walls and ceilings stay frictionless (rawNormal.Y < -0.5).
    private static void ApplyDelayedImpactFriction(
        PhysicsBody body, Vector2 netNormalDv, Vector2 prevNormalDv,
        Vector2 weightedSurfVel, float netNormalWeight)
    {
        if (body.FrictionScale <= 0f) return;
        float jnMag = netNormalDv.Length();
        if (jnMag <= ImpactFrictionMinSpeed) return;

        Vector2 rawNormal = netNormalDv / jnMag;
        if (rawNormal.Y >= -0.5f) return;

        Vector2 effNormal = rawNormal;
        if (prevNormalDv.LengthSquared() > ImpactFrictionMinSpeed * ImpactFrictionMinSpeed)
        {
            Vector2 prevDir = Vector2.Normalize(prevNormalDv);
            if (MathF.Abs(Vector2.Dot(rawNormal, prevDir)) < 0.35f)
            {
                Vector2 combined = netNormalDv + prevNormalDv;
                if (combined.LengthSquared() > 1e-6f)
                    effNormal = Vector2.Normalize(combined);
            }
        }

        float ramp = Math.Clamp((jnMag - ImpactFrictionMinSpeed) / ImpactFrictionRampWidth, 0f, 1f);
        float maxDv = ImpactFrictionMu * body.FrictionScale * ramp * jnMag;
        if (maxDv <= 0f) return;

        Vector2 avgSurfVel = netNormalWeight > 0f ? weightedSurfVel / netNormalWeight : Vector2.Zero;
        Vector2 vRel = body.Velocity - avgSurfVel;
        Vector2 vTan = vRel - Vector2.Dot(vRel, effNormal) * effNormal;
        float vTanMag = vTan.Length();
        if (vTanMag < 0.001f) return;

        float dvMag = MathF.Min(vTanMag, maxDv);
        body.Velocity -= (vTan / vTanMag) * dvMag;
    }

    // How far the body can travel along `displacement` from `pos` before it touches
    // something: the whole vector when the path is clear, a shortened one when a surface
    // blocks it, zero when the body already overlaps. Pure query — no impulses, no tile
    // damage, no constraints. This is the safety net on the sweep's exit path, not a
    // collision response; the response already ran inside the loop.
    private static Vector2 ClipToFirstContact(PhysicsBody body, ChunkMap chunks, Vector2 pos, Vector2 displacement)
    {
        float lenSq = displacement.LengthSquared();
        if (lenSq < 0.001f) return Vector2.Zero;

        float minT = 1f;
        bool anyHit = false;
        var shapes = ShapesScratch;
        WorldQuery.FillSolidShapesInRect(chunks, GetSweptBounds(body.Polygon, pos, displacement), shapes);
        for (int i = 0; i < shapes.Count; i++)
        {
            var shape = shapes[i];
            var swept = Collision.Swept(body.Polygon, pos, 0f, displacement, shape.Polygon, shape.Position, 0f);
            if (!swept.Hit || swept.T > minT) continue;
            minT = swept.T;
            anyHit = true;
        }
        if (!anyHit) return displacement;

        // Stop just short of the surface rather than exactly on it, matching the Epsilon
        // back-off every in-loop contact applies.
        float backOff = Epsilon / MathF.Sqrt(lenSq);
        return displacement * MathF.Max(0f, minT - backOff);
    }

    // Scratch list reused across ResolveChunkCollisionsSwept iterations; the
    // method is static so a per-thread buffer keeps allocations off the hot path.
    // [ThreadStatic] rather than plain static: the game steps on one thread (and
    // sees a single instance, same as before), but the test runner steps
    // independent sims on parallel threads — a shared list corrupts impact
    // results and throws "collection was modified" mid-enumeration.
    [ThreadStatic] private static List<(int gtx, int gty)> _impactCellsScratch;

    // Cells directly in the body's impact path along -normal: always seeds with the
    // swept tile (hitGx, hitGy) first so ImpactSpringField centers on the actual struck
    // cell (including diagonal hex-bevel corner hits where an AABB face strip misses),
    // then adds any other solid tile overlapped when the body polygon is nudged
    // (Epsilon + probe) past its backed-off position along -normal.
    private static void ComputeImpactCells(
        PhysicsBody body, Vector2 pos, Vector2 normal,
        SolidShapeSource hitSrc, int hitGx, int hitGy,
        ChunkMap chunks, List<(int gtx, int gty)> cells)
    {
        cells.Clear();
        if (hitSrc == SolidShapeSource.Tile && chunks.GetCellState(hitGx, hitGy) == TileState.Solid)
            cells.Add((hitGx, hitGy));

        const float probe = 0.5f;
        var probePos = pos - normal * (Epsilon + probe);
        var bounds = body.Polygon.GetBoundingBox(probePos);
        var shapes = ShapesScratch;
        WorldQuery.FillSolidShapesInRect(chunks, bounds, shapes);
        for (int i = 0; i < shapes.Count; i++)
        {
            var shape = shapes[i];
            if (shape.Source != SolidShapeSource.Tile) continue;
            if (chunks.GetCellState(shape.Gtx, shape.Gty) != TileState.Solid) continue;
            if (!Collision.Check(body.Polygon, probePos, 0f, shape.Polygon, shape.Position, 0f).Intersects)
                continue;
            bool dup = false;
            for (int j = 0; j < cells.Count; j++)
                if (cells[j].gtx == shape.Gtx && cells[j].gty == shape.Gty) { dup = true; break; }
            if (!dup) cells.Add((shape.Gtx, shape.Gty));
        }
        // Pick the impact seed closest to the body center (mirror-symmetric across
        // x ↦ -x when two adjacent tiles tie at the exact same contact TOI).
        if (cells.Count > 1)
        {
            int best = 0;
            float bestD2 = float.MaxValue;
            float half = Chunk.TileSize * 0.5f;
            for (int i = 0; i < cells.Count; i++)
            {
                float cx = cells[i].gtx * Chunk.TileSize + half;
                float cy = cells[i].gty * Chunk.TileSize + half;
                float dx = cx - pos.X, dy = cy - pos.Y;
                float d2 = dx * dx + dy * dy;
                if (d2 < bestD2) { bestD2 = d2; best = i; }
            }
            if (best != 0) (cells[0], cells[best]) = (cells[best], cells[0]);
        }
    }

    private static BoundingBox GetSweptBounds(Polygon polygon, Vector2 pos, Vector2 displacement)
    {
        const float Pad = 0.05f;
        var b0 = polygon.GetBoundingBox(pos);
        var b1 = polygon.GetBoundingBox(pos + displacement);
        return new BoundingBox(
            MathF.Min(b0.Left,   b1.Left)   - Pad,
            MathF.Min(b0.Top,    b1.Top)    - Pad,
            MathF.Max(b0.Right,  b1.Right)  + Pad,
            MathF.Max(b0.Bottom, b1.Bottom) + Pad);
    }

    private static void ClearSurfaceConstraint(PhysicsBody body, Vector2 normal)
    {
        var cons = body.Constraints;
        for (int i = cons.Count - 1; i >= 0; i--)
        {
            if (cons[i] is SurfaceDistance sd && Vector2.Dot(sd.Normal, normal) > 0.9f)
                cons.RemoveAt(i);
        }
    }

    // Returns the SurfaceDistance that represents this collision contact — either the
    // existing constraint refreshed in place, or a freshly-added one. Callers use the
    // return value to accumulate per-step impulse onto the same contact instance.
    private static SurfaceDistance UpdateSurfaceConstraint(PhysicsBody body, Vector2 resolvedPos, Vector2 normal, Vector2 surfaceVelocity)
    {
        // Floor-pointing normals (within ~45° of straight up) get the ground-friction
        // default; walls and ceilings stay frictionless so wall-slides and head-bumps
        // don't pick up a spurious tangential coupling. Scaled per body so enemies
        // can be made slippery (slide visibly when slashed).
        float friction = (normal.Y < -0.7f ? MovementConfig.Current.GroundFriction : 0f) * body.FrictionScale;

        foreach (var c in body.Constraints)
        {
            if (c is SurfaceDistance sd && Vector2.Dot(sd.Normal, normal) > 0.9f)
            {
                sd.Position = resolvedPos;
                sd.Normal = normal;
                sd.MinDistance = Epsilon;
                sd.SurfaceVelocity = surfaceVelocity;
                sd.Friction = friction;
                return sd;
            }
        }
        // Maintained: these solver-owned resting contacts persist across frames and
        // are the only constraints a snapshot needs to capture (see PhysicsContact).
        var fresh = new SurfaceDistance(resolvedPos, normal, Epsilon)
        {
            SurfaceVelocity = surfaceVelocity,
            Friction = friction,
            Maintained = true,
        };
        body.Constraints.Add(fresh);
        return fresh;
    }

    // Apply friction at a single contact, capping the body's *relative* tangential
    // velocity reduction per step at Friction · dt. 
    private static void ApplyContactFriction(PhysicsBody body, SurfaceContact sc, Vector2 savedForce, float dt)
    {
        Vector2 dv = ApplyFrictionAtImpact(body, sc.Normal, sc.SurfaceVelocity, sc.Friction, savedForce, dt);
        sc.LastImpulse += dv;
    }

    // Same logic, callable at sweep-intercept sites where the caller has the raw
    // normal/surface-velocity/friction rather than a SurfaceContact instance.
    // Returns the velocity delta applied to the body (the tangential impulse
    // delivered through this surface, with sign matching "force on body"), so
    // callers can accumulate it onto the matching contact's LastImpulse.
    private static Vector2 ApplyFrictionAtImpact(PhysicsBody body, Vector2 normal, Vector2 surfaceVelocity, float friction, Vector2 savedForce, float dt)
    {
        if (friction <= 0f) return Vector2.Zero;

        Vector2 vRel = body.Velocity - surfaceVelocity;
        Vector2 vTangent = vRel - Vector2.Dot(vRel, normal) * normal;
        float vTangentMag = vTangent.Length();
        if (vTangentMag < 0.001f) return Vector2.Zero;

        Vector2 tangentDir = vTangent / vTangentMag;
        // If the state pushed along this tangent, leave friction off. Threshold is
        // generous (~1 N/kg) so micro-noise in AppliedForce doesn't keep friction
        // suppressed when the state is effectively idle.
        if (MathF.Abs(Vector2.Dot(savedForce, tangentDir)) > 1f) return Vector2.Zero;

        float deltaMag = MathF.Min(vTangentMag, friction * dt);
        Vector2 dv = -tangentDir * deltaMag;
        body.Velocity += dv;
        return dv;
    }

    // Floor-pointing normals (within ~45° of straight up) get the configured
    // ground-friction coefficient; walls and ceilings stay frictionless so
    // wall-slides and head-bumps don't pick up a spurious tangential coupling.
    // Scaled by the body's per-body FrictionScale (enemies use < 1 to be slippery).
    private static float ComputeFrictionForNormal(PhysicsBody body, Vector2 normal)
        => (normal.Y < -0.7f ? MovementConfig.Current.GroundFriction : 0f) * body.FrictionScale;

    // Probe the strip just beyond the body's face along -normal for any solid shape.
    // Returns the first shape's velocity if one is found (zero for tiles), or false
    // if the strip is empty. Used both to prune constraints whose source surface is
    // gone and to refresh kept constraints' SurfaceVelocity each frame — without
    // that refresh, a sinusoidal platform's constraint clamps the body to its
    // collision-time velocity even as the platform decelerates, sending the body
    // ballistic on direction reversals.
    private static bool TryFindContactSurface(ChunkMap chunks, PhysicsBody body, Vector2 normal, out Vector2 surfaceVelocity)
    {
        const float probe = 2f;

        // "Is the surface still there?" asked exactly for static surfaces: nudge the
        // body `probe` px toward the contact (−normal) and keep the contact only if
        // the nudged polygon overlaps a solid shape. The old test — any shape in a strip under
        // the bounding-box face — was wrong for the pointed hex: over a 1-wide hole
        // (11 px vs the 10.08 px body) the box overlapped the floor tiles on both
        // sides almost everywhere, so a flat floor contact stamped before the body
        // crawled out over the hole never expired; its plane held the body up over
        // the gap and its friction pinned it there. The face strip stays as the
        // broad phase — it is also what keeps shapes beside the body out of a floor
        // contact's surface-velocity pick — and the polygon test decides, so a short
        // surface pressing a slanted edge (a growing sprout) still counts.
        var bounds = body.Polygon.GetBounds(body.Position);
        BoundingBox strip;
        if (MathF.Abs(normal.Y) >= MathF.Abs(normal.X))
            strip = normal.Y < 0
                ? new BoundingBox(bounds.Left, bounds.Bottom,         bounds.Right, bounds.Bottom + probe)
                : new BoundingBox(bounds.Left, bounds.Top - probe,    bounds.Right, bounds.Top);
        else
            strip = normal.X < 0
                ? new BoundingBox(bounds.Right,         bounds.Top, bounds.Right + probe, bounds.Bottom)
                : new BoundingBox(bounds.Left - probe,  bounds.Top, bounds.Left,          bounds.Bottom);

        // Among the shapes behind the face, refresh from the one advancing on the
        // body fastest along the contact normal. First-found was wrong whenever a
        // moving shape shares the strip with static terrain — a sprout growing out
        // of a wall has the edge-flush wall tile enumerate first, which zeroed the
        // contact's velocity every frame and erased the push from every reader
        // (the carry aggregation included). All-static strips still return zero.
        bool found = false;
        float bestVn = float.MinValue;
        surfaceVelocity = Vector2.Zero;
        var shapes = ShapesScratch;
        WorldQuery.FillSolidShapesInRect(chunks, strip, shapes);
        for (int i = 0; i < shapes.Count; i++)
        {
            var shape = shapes[i];
            // Static surfaces only: a moving one (a sprout) lags the body it
            // carries by its own advance and keeps the box test — the carry
            // classification reads those contacts (SproutLiftJumpTests).
            if (shape.Velocity == Vector2.Zero && !Collision.Check(body.Polygon, body.Position - normal * probe, 0f,
                                 shape.Polygon, shape.Position, 0f).Intersects) continue;
            float vn = Vector2.Dot(shape.Velocity, normal);
            if (!found || vn > bestVn)
            {
                found = true;
                bestVn = vn;
                surfaceVelocity = shape.Velocity;
            }
        }
        return found;
    }

}
