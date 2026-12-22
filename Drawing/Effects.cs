using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Preset particle bursts. Each helper writes N particles into the supplied system —
// callers don't deal with the Particle struct directly. Tune values here, not at
// the call site.
public static class Effects
{
    private static readonly Random _rng = new();

    // Minimum break intensity that triggers big-hit shockwave VFX (finishers, heavies,
    // bursts, pulses, craters, explosions). Light slashes stay below this for snappy feedback.
    public const float BigHitThreshold = 0.68f;

    // Distance within which a simultaneous body hit takes visual priority over a
    // nearby terrain break's secondary flash and dust plume (§5B).
    public const float BodyOverlapRadius = 56f;

    public static bool IsNearAny(Vector2 pos, IReadOnlyList<Vector2> points, float radius)
    {
        if (points == null || points.Count == 0 || radius <= 0f) return false;
        float rSq = radius * radius;
        for (int i = 0; i < points.Count; i++)
            if (Vector2.DistanceSquared(pos, points[i]) <= rSq) return true;
        return false;
    }

    // Tile shatter: chunky squares burst outward and arc down under gravity. Color
    // is the tile's material color so a sand break reads sandy, stone reads gray.
    // Backwards-compatible default overload: omnidirectional gentle crumble.
    public static void TileBreak(ParticleSystem ps, Vector2 pos, Color color, int count = 8)
        => TileBreak(ps, pos, color, Vector2.Zero, 0f, count, emitShockwave: false);

    // Directional tile shatter: biases debris velocity along `dir` (normalized attack/blast
    // vector, or Zero for omnidirectional breaks) and scales launch speed, scatter, dust,
    // streaks, and big-hit shockwaves with `intensity`.
    public static void TileBreak(ParticleSystem ps, Vector2 pos, Color color,
                                 Vector2 dir, float intensity, int count = 8,
                                 bool emitShockwave = true, bool attenuateOverlap = false,
                                 bool reducedFlashes = false)
    {
        float dirLenSq = dir.LengthSquared();
        bool hasDir = float.IsFinite(dirLenSq) && dirLenSq > 1e-4f;
        if (hasDir) dir /= MathF.Sqrt(dirLenSq);
        else dir = Vector2.Zero;

        float s = float.IsFinite(intensity) ? MathHelper.Clamp(intensity, 0f, 1.35f) : 0f;

        // Gentle / non-directional breaks (decay, rot, harvest, default 4-arg call):
        // preserve the classic omnidirectional crumble.
        if (!hasDir && s < 0.05f)
        {
            for (int i = 0; i < count; i++)
            {
                ref var p = ref ps.Spawn();
                float ang = (float)(_rng.NextDouble() * MathHelper.TwoPi);
                float spd = 30f + (float)_rng.NextDouble() * 60f;
                p.Position        = pos;
                p.Velocity        = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * spd;
                p.Acceleration    = new Vector2(0f, 200f);
                p.MaxLife         = 0.4f + (float)_rng.NextDouble() * 0.3f;
                p.Life            = p.MaxLife;
                p.StartColor      = color;
                p.EndColor        = color * 0f;
                p.StartSize       = 3f;
                p.EndSize         = 1f;
                p.AngularVelocity = (float)(_rng.NextDouble() - 0.5) * 8f;
                p.Kind            = ParticleKind.Square;
            }
            return;
        }

        float normS = MathHelper.Clamp(s, 0f, 1f);
        int chunkCount = count + (emitShockwave && s >= BigHitThreshold ? 3 : 0);
        int coreCount = Math.Max(1, (int)MathF.Ceiling(chunkCount * 0.75f));
        var perp = hasDir ? new Vector2(-dir.Y, dir.X) : Vector2.Zero;

        for (int i = 0; i < chunkCount; i++)
        {
            ref var p = ref ps.Spawn();
            Vector2 vDir;
            float spd;
            if (hasDir)
            {
                if (i < coreCount)
                {
                    // Main directional blast cone along the strike/blast axis.
                    float spread = MathHelper.Lerp(0.82f, 0.44f, normS);
                    vDir = Rotate(dir, Rs() * spread);
                    spd  = MathHelper.Lerp(75f, 240f, normS) * (0.68f + R() * 0.68f);
                }
                else
                {
                    // Wider spall chunks kicking off the sides of the broken block.
                    float side = (i & 1) == 0 ? 1f : -1f;
                    vDir = Rotate(dir, side * (0.52f + R() * 0.62f));
                    spd  = MathHelper.Lerp(48f, 155f, normS) * (0.60f + R() * 0.60f);
                }
                p.Position = pos + perp * (Rs() * 3.5f) + dir * (Rs() * 2f);
            }
            else
            {
                float ang = R() * MathHelper.TwoPi;
                vDir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                spd  = MathHelper.Lerp(65f, 210f, normS) * (0.65f + R() * 0.70f);
                p.Position = pos + vDir * (R() * 2.5f);
            }

            var v = vDir * spd;
            Color shade = R() < 0.5f
                ? Color.Lerp(color, Color.White, R() * (0.12f + 0.18f * normS))
                : Color.Lerp(color, Color.Black, R() * 0.18f);

            p.Velocity        = v;
            p.Acceleration    = -v * (0.55f + 0.85f * normS) + new Vector2(0f, 235f);
            p.MaxLife         = MathHelper.Lerp(0.38f, 0.56f, normS) + R() * 0.28f;
            p.Life            = p.MaxLife;
            p.StartColor      = shade;
            p.EndColor        = shade * 0f;
            p.StartSize       = 2.6f + R() * (1.1f + 1.4f * normS);
            p.EndSize         = 0.9f;
            p.AngularVelocity = Rs() * (7f + 10f * normS);
            p.Kind            = ParticleKind.Square;
        }

        // High-speed motion streaks for medium/heavy strikes (suppressed when a nearby
        // simultaneous body hit takes visual priority).
        if (!attenuateOverlap && s >= 0.35f)
        {
            int streaks = s >= BigHitThreshold ? 2 : 1;
            var streakCol = Color.Lerp(color, Color.White, 0.58f);
            float streakBright = reducedFlashes ? 0.60f : 1f;
            for (int i = 0; i < streaks; i++)
            {
                ref var p = ref ps.Spawn();
                Vector2 vDir;
                if (hasDir)
                {
                    vDir = Rotate(dir, Rs() * 0.36f);
                    p.Position = pos + perp * (Rs() * 3.5f);
                }
                else
                {
                    float a = R() * MathHelper.TwoPi;
                    vDir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    p.Position = pos;
                }
                float spd = MathHelper.Lerp(145f, 325f, normS) * (0.78f + R() * 0.44f);
                p.Velocity     = vDir * spd;
                p.Acceleration = -p.Velocity * 4.4f;
                p.MaxLife      = p.Life = 0.09f + R() * 0.06f;
                p.StartColor   = Add(streakCol) * ((0.65f + 0.35f * normS) * streakBright);
                p.EndColor     = Color.Transparent;
                p.StartSize    = 6.5f + 6.5f * normS + R() * 3f;
                p.EndSize      = 1.5f;
                p.Thickness    = 1.2f + 0.6f * normS;
                p.Kind         = ParticleKind.Line;
            }
        }

        // Pulverized rock/earth dust kicked forward on harder breaks (suppressed on
        // overlapping body+terrain hits so the character silhouette stays clean).
        if (!attenuateOverlap && s >= 0.50f)
        {
            Vector2 dustDir;
            if (hasDir) dustDir = Rotate(dir, Rs() * 0.55f);
            else
            {
                float a = R() * MathHelper.TwoPi;
                dustDir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            }
            Cloud(ps, pos + (hasDir ? perp * (Rs() * 3f) : Vector2.Zero),
                  dustDir * (55f + 75f * normS),
                  Color.Lerp(DustColor, color, 0.45f),
                  4.8f + 2.8f * normS, 0.30f + 0.14f * normS, drag: 3.8f);
        }

        if (emitShockwave && s >= BigHitThreshold)
            TileBreakShockwave(ps, pos, dir, color, s, clusterRadius: Chunk.TileSize * 0.6f,
                               radial: !hasDir, attenuateOverlap: attenuateOverlap,
                               reducedFlashes: reducedFlashes);
    }

    // Big-hit terrain destruction shockwave: expanding pressure ring(s), core flash,
    // fast directional shock cone (or radial wave for explosions), and dust plume.
    public static void TileBreakShockwave(ParticleSystem ps, Vector2 pos, Vector2 dir, Color tint,
                                          float intensity, float clusterRadius = 8f, bool radial = false,
                                          bool attenuateOverlap = false, bool reducedFlashes = false)
    {
        float s = float.IsFinite(intensity) ? MathHelper.Clamp(intensity, BigHitThreshold, 1.35f) : BigHitThreshold;
        float t = MathHelper.Clamp((s - BigHitThreshold) / (1.20f - BigHitThreshold), 0f, 1f);

        float dirLenSq = dir.LengthSquared();
        bool hasDir = !radial && float.IsFinite(dirLenSq) && dirLenSq > 1e-4f;
        if (hasDir) dir /= MathF.Sqrt(dirLenSq);
        else dir = Vector2.Zero;

        var warmCore = Color.Lerp(tint, new Color(255, 245, 220), 0.72f);
        var waveTint = Color.Lerp(tint, AirColor, 0.68f);
        float baseRadius = MathHelper.Clamp(16f + clusterRadius * 0.85f + 22f * t, 18f, 64f);
        float overlapScale = attenuateOverlap ? 0.70f : 1f;
        float brightScale  = (attenuateOverlap ? 0.45f : 1f) * (reducedFlashes ? 0.65f : 1f);

        // 1. Primary crisp shockwave ring (drifts forward along `dir` on directional smashes).
        {
            ref var r = ref ps.Spawn();
            r.Position     = hasDir ? pos + dir * 3f : pos;
            r.Velocity     = hasDir ? dir * (55f + 75f * t) : Vector2.Zero;
            r.Acceleration = -r.Velocity * 5.0f;
            r.MaxLife      = r.Life = (0.16f + 0.10f * t) * (attenuateOverlap ? 0.75f : 1f);
            r.StartColor   = Add(waveTint) * ((0.85f + 0.15f * t) * brightScale);
            r.EndColor     = Color.Transparent;
            r.StartSize    = MathF.Max(8f, baseRadius * 0.35f * overlapScale);
            r.EndSize      = baseRadius * 2.2f * overlapScale;
            r.Thickness    = (2.2f + 1.6f * t) * (attenuateOverlap ? 0.75f : 1f);
            r.Kind         = ParticleKind.Ring;
        }

        // 2. Secondary pressure-dust ring for heavy craters / sweet spots / explosions
        // (omitted when overlapping a simultaneous body hit).
        if (!attenuateOverlap && t >= 0.25f)
        {
            ref var r2 = ref ps.Spawn();
            r2.Position     = hasDir ? pos + dir * 5f : pos;
            r2.Velocity     = hasDir ? dir * (95f + 90f * t) : Vector2.Zero;
            r2.Acceleration = -r2.Velocity * 4.5f;
            r2.MaxLife      = r2.Life = 0.22f + 0.10f * t;
            r2.StartColor   = Color.Lerp(tint, AirColor, 0.50f) * 0.58f;
            r2.EndColor     = Color.Transparent;
            r2.StartSize    = MathF.Max(6f, baseRadius * 0.22f);
            r2.EndSize      = baseRadius * 2.75f;
            r2.Thickness    = 1.4f + 0.8f * t;
            r2.Kind         = ParticleKind.Ring;
        }

        // 3. Hot core flash at the break focal point. Omitted when a body hit overlaps
        // nearby so the body contact owns the bright impact core (§5B.4).
        if (!attenuateOverlap)
        {
            float flashSize = (24f + 24f * t + MathF.Min(clusterRadius * 0.4f, 14f))
                            * (reducedFlashes ? 0.62f : 1f);
            Flash(ps, hasDir ? pos - dir * 3f : pos, flashSize, warmCore, 0.08f + 0.04f * t,
                  intensity: reducedFlashes ? 0.45f : 1f);
        }

        // 4. Structured pressure streaks: directional V-cone or full radial blast front.
        int fullStreaks = (hasDir ? 7 : 10) + (int)(6f * t);
        int streakCount = attenuateOverlap ? Math.Max(2, fullStreaks / 3) : fullStreaks;
        if (hasDir)
        {
            const float ConeHalf = 1.02f; // ≈ ±58° shockwave fan
            for (int i = 0; i < streakCount; i++)
            {
                ref var p = ref ps.Spawn();
                float frac = streakCount > 1 ? (2f * i / (streakCount - 1) - 1f) : 0f;
                float off  = frac * ConeHalf + Rs() * 0.12f;
                var vDir   = Rotate(dir, off);
                float axisWeight = 0.65f + 0.35f * MathF.Cos(off);
                float spd  = (210f + 190f * t) * axisWeight * (0.85f + 0.30f * R());
                p.Position     = pos + vDir * (3f + R() * 5f);
                p.Velocity     = vDir * spd;
                p.Acceleration = -p.Velocity * 4.2f;
                p.MaxLife      = p.Life = (0.13f + 0.07f * t + R() * 0.05f) * (attenuateOverlap ? 0.65f : 1f);
                p.StartColor   = Add(warmCore) * brightScale;
                p.EndColor     = Color.Transparent;
                p.StartSize    = (10f + 10f * t + R() * 4f) * overlapScale;
                p.EndSize      = 1.5f;
                p.Thickness    = 1.5f + 0.7f * t;
                p.Kind         = ParticleKind.Line;
            }
        }
        else
        {
            for (int i = 0; i < streakCount; i++)
            {
                ref var p = ref ps.Spawn();
                float a   = (i / (float)streakCount) * MathHelper.TwoPi + Rs() * 0.16f;
                var vDir  = new Vector2(MathF.Cos(a), MathF.Sin(a));
                float spd = (190f + 180f * t) * (0.80f + 0.40f * R());
                p.Position     = pos + vDir * (3f + R() * 5f);
                p.Velocity     = vDir * spd;
                p.Acceleration = -p.Velocity * 4.0f;
                p.MaxLife      = p.Life = (0.14f + 0.07f * t + R() * 0.05f) * (attenuateOverlap ? 0.65f : 1f);
                p.StartColor   = Add(warmCore) * brightScale;
                p.EndColor     = Color.Transparent;
                p.StartSize    = (9f + 9f * t + R() * 4f) * overlapScale;
                p.EndSize      = 1.5f;
                p.Thickness    = 1.5f + 0.6f * t;
                p.Kind         = ParticleKind.Line;
            }
        }

        // 5. Shockwave dust plume grounding the flash in pulverized material (thinned and
        // shrunk when overlapping a body hit so it does not bury the character).
        int dustCount = attenuateOverlap ? Math.Max(1, 1 + (int)(t > 0.5f ? 1 : 0)) : (4 + (int)(3f * t));
        float dustScale = attenuateOverlap ? 0.60f : 1f;
        var dustCol = Color.Lerp(DustColor, tint, 0.45f);
        for (int i = 0; i < dustCount; i++)
        {
            Vector2 vDir;
            if (hasDir)
            {
                float frac = dustCount > 1 ? (2f * i / (dustCount - 1) - 1f) : 0f;
                vDir = Rotate(dir, frac * 0.95f + Rs() * 0.18f);
            }
            else
            {
                float a = (i / (float)dustCount) * MathHelper.TwoPi + Rs() * 0.3f;
                vDir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            }
            Cloud(ps, pos + vDir * (3f + R() * 4f),
                  vDir * (85f + 105f * t) * (0.7f + R() * 0.5f),
                  dustCol, (6.0f + 4.0f * t) * dustScale, (0.34f + 0.14f * t) * dustScale, drag: 4.2f);
        }
    }

    private struct BreakCluster
    {
        public Vector2 WeightedPos;
        public Vector2 DirSum;
        public Vector2 MinPos;
        public Vector2 MaxPos;
        public float   WeightSum;
        public float   MaxIntensity;
        public int     Count;
        public int     DirectedCount;
        public float   R, G, B;
    }

    // Batch-present all TileBreak events from a rendered frame: scales per-tile debris
    // cleanly so multi-tile explosions don't flood the particle pool, and aggregates
    // nearby big-hit breaks into crisp directional or radial shockwave effects.
    // When `bodyHits` is supplied, any terrain break/cluster within BodyOverlapRadius of a
    // simultaneous body contact attenuates ONLY its overlapping flash/plume so body contact
    // reads clearly while distant breaks stay untouched (§5B.4).
    // `skip`: breaks somebody else draws (AbsorbRenderer.Ate).
    public static void PresentTileBreaks(ParticleSystem ps, IReadOnlyList<PresentationEvent> events,
                                         IReadOnlyList<Vector2> bodyHits = null,
                                         bool reducedFlashes = false,
                                         Func<Vector2, bool> skip = null)
    {
        int tileBreakCount = 0;
        for (int i = 0; i < events.Count; i++)
            if (events[i].Id.Kind == PresentationKind.TileBreak && skip?.Invoke(events[i].Position) != true) tileBreakCount++;
        if (tileBreakCount == 0) return;

        // Throttle per-tile chunks and long-lived decals gracefully when an explosion
        // or crater breaks many cells on the same frame.
        int chunksPerTile = tileBreakCount <= 8 ? 8 : Math.Clamp(72 / tileBreakCount, 3, 7);
        int decalsPerTile = tileBreakCount <= 4 ? 3 : tileBreakCount <= 10 ? 2 : 1;
        int decalStride   = tileBreakCount <= 16 ? 1 : (tileBreakCount + 15) / 16;

        const int MaxClusters = 8;
        const float ClusterMergeRadiusSq = 72f * 72f;
        Span<BreakCluster> clusters = stackalloc BreakCluster[MaxClusters];
        int clusterCount = 0;
        int seenTile = 0;

        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            if (e.Id.Kind != PresentationKind.TileBreak || skip?.Invoke(e.Position) == true) continue;

            var color = TilePalette.BaseColor((TileType)e.Payload);
            bool nearBody = IsNearAny(e.Position, bodyHits, BodyOverlapRadius);
            TileBreak(ps, e.Position, color, e.Direction, e.Intensity, chunksPerTile,
                      emitShockwave: false, attenuateOverlap: nearBody, reducedFlashes: reducedFlashes);

            if ((seenTile % decalStride) == 0)
                Decal(ps, e.Position, color, decalsPerTile);
            seenTile++;

            if (e.Intensity < BigHitThreshold) continue;

            // Merge into the nearest spatially adjacent big-hit cluster so a 20-tile
            // crater or blast emits one crisp shockwave instead of 20 overlapping rings.
            int target = -1;
            float bestDistSq = ClusterMergeRadiusSq;
            for (int c = 0; c < clusterCount; c++)
            {
                var center = clusters[c].WeightedPos / clusters[c].WeightSum;
                float d2 = Vector2.DistanceSquared(center, e.Position);
                if (d2 < bestDistSq) { bestDistSq = d2; target = c; }
            }

            float w = MathF.Max(e.Intensity, 0.5f);
            bool hasDir = e.Direction.LengthSquared() > 1e-4f;
            var uDir = hasDir ? Vector2.Normalize(e.Direction) : Vector2.Zero;

            if (target < 0)
            {
                if (clusterCount >= MaxClusters) continue;
                target = clusterCount++;
                clusters[target] = new BreakCluster
                {
                    WeightedPos   = e.Position * w,
                    DirSum        = uDir,
                    MinPos        = e.Position,
                    MaxPos        = e.Position,
                    WeightSum     = w,
                    MaxIntensity  = e.Intensity,
                    Count         = 1,
                    DirectedCount = hasDir ? 1 : 0,
                    R             = color.R,
                    G             = color.G,
                    B             = color.B,
                };
            }
            else
            {
                ref var cl = ref clusters[target];
                cl.WeightedPos += e.Position * w;
                cl.WeightSum   += w;
                cl.DirSum      += uDir;
                cl.MinPos       = Vector2.Min(cl.MinPos, e.Position);
                cl.MaxPos       = Vector2.Max(cl.MaxPos, e.Position);
                if (e.Intensity > cl.MaxIntensity) cl.MaxIntensity = e.Intensity;
                cl.Count++;
                if (hasDir) cl.DirectedCount++;
                cl.R += color.R;
                cl.G += color.G;
                cl.B += color.B;
            }
        }

        for (int c = 0; c < clusterCount; c++)
        {
            ref var cl = ref clusters[c];
            var centroid = cl.WeightedPos / cl.WeightSum;
            float extent = MathF.Max(Chunk.TileSize * 0.6f, 0.5f * Vector2.Distance(cl.MinPos, cl.MaxPos));
            var tint = new Color((byte)(cl.R / cl.Count), (byte)(cl.G / cl.Count), (byte)(cl.B / cl.Count));

            // If many tiles broke pointing outward in opposing directions, their mean
            // direction cancels out -> treat as a radial explosion shockwave.
            var avgDir = cl.DirectedCount > 0 ? cl.DirSum / cl.DirectedCount : Vector2.Zero;
            float coherence = avgDir.Length();
            bool radial = cl.DirectedCount == 0 || (cl.Count >= 4 && coherence < 0.45f);
            var shockDir = !radial && coherence > 1e-4f ? avgDir / coherence : Vector2.Zero;

            float effectiveIntensity = MathF.Min(1.35f, cl.MaxIntensity + MathF.Min(cl.Count - 1, 12) * 0.015f);
            bool clusterNearBody = IsNearAny(centroid, bodyHits, BodyOverlapRadius + MathF.Min(extent, Chunk.TileSize));
            TileBreakShockwave(ps, centroid, shockDir, tint, effectiveIntensity, extent, radial,
                               attenuateOverlap: clusterNearBody, reducedFlashes: reducedFlashes);
        }
    }

    // Fluid entry/exit splash: pale-blue & white droplets for water, glowing orange-gold
    // magma droplets & embers for lava. Count and launch height scale with impact speed.
    public static void WaterSplash(ParticleSystem ps, Vector2 pos, float speed, bool entering, bool lava = false)
    {
        float intensity = Math.Clamp(speed / 260f, 0.25f, 1.4f);
        int count = Math.Clamp((int)MathF.Round((entering ? 10 : 6) * intensity), 4, 18);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float spread = ((float)_rng.NextDouble() - 0.5f) * 1.4f;
            float up     = (45f + (float)_rng.NextDouble() * 85f) * intensity;
            float side   = spread * (45f + (float)_rng.NextDouble() * 55f) * intensity;
            p.Position     = pos + new Vector2(((float)_rng.NextDouble() - 0.5f) * 8f, 0f);
            p.Velocity     = new Vector2(side, -up);
            p.Acceleration = new Vector2(0f, lava ? 390f : 360f);
            p.MaxLife      = (lava ? 0.28f : 0.24f) + (float)_rng.NextDouble() * 0.24f;
            p.Life         = p.MaxLife;
            bool bright    = (i & 1) == 0;
            if (lava)
            {
                p.StartColor = bright ? new Color(255, 224, 108, 240) : new Color(245, 98, 24, 230);
                p.EndColor   = new Color(180, 32, 8, 0);
                p.StartSize  = bright ? 2.8f : 3.4f;
                p.EndSize    = 0.8f;
                p.Kind       = bright ? ParticleKind.Glow : ParticleKind.Disc;
            }
            else
            {
                p.StartColor = bright ? new Color(220, 244, 255, 225) : new Color(96, 172, 238, 210);
                p.EndColor   = new Color(180, 226, 255, 0);
                p.StartSize  = bright ? 2.6f : 3.2f;
                p.EndSize    = 0.8f;
                p.Kind       = ParticleKind.Disc;
            }
        }
    }

    // Small rising bubble (water) or rising heat ember spark (lava) emitted while swimming.
    public static void SwimBubble(ParticleSystem ps, Vector2 pos, Vector2 vel, bool lava = false)
    {
        ref var p = ref ps.Spawn();
        p.Position     = pos + new Vector2(((float)_rng.NextDouble() - 0.5f) * 6f, ((float)_rng.NextDouble() - 0.5f) * 6f);
        p.Velocity     = new Vector2(-vel.X * 0.2f + ((float)_rng.NextDouble() - 0.5f) * 14f,
                                     (lava ? -30f : -22f) - (float)_rng.NextDouble() * 18f);
        p.Acceleration = new Vector2(0f, lava ? -28f : -20f);
        p.MaxLife      = 0.28f + (float)_rng.NextDouble() * 0.24f;
        p.Life         = p.MaxLife;
        p.StartColor   = lava ? new Color(255, 204, 78, 225) : new Color(210, 240, 255, 180);
        p.EndColor     = lava ? new Color(235, 62, 16, 0)    : new Color(210, 240, 255, 0);
        p.StartSize    = lava ? 2.8f : 2.6f;
        p.EndSize      = 0.9f;
        p.Kind         = ParticleKind.Glow;
    }

    // Fluid jump kick (WaterJumpState): compact spray of bubbles (water) or magma embers (lava)
    // thrown back along -`up` with an expanding ring.
    public static void WaterKickBurst(ParticleSystem ps, Vector2 pos, Vector2 up, bool lava = false)
    {
        const int Count = 10;
        var back = up.LengthSquared() > 1e-6f ? -Vector2.Normalize(up) : Vector2.UnitY;
        var perp = new Vector2(-back.Y, back.X);
        for (int i = 0; i < Count; i++)
        {
            ref var p = ref ps.Spawn();
            float side = ((float)_rng.NextDouble() - 0.5f) * 2f;
            p.Position     = pos + perp * (side * 6f);
            p.Velocity     = back * (30f + (float)_rng.NextDouble() * 40f) + perp * (side * 35f);
            p.Acceleration = new Vector2(0f, -60f);   // bubbles / heat sparks rise
            p.MaxLife      = 0.30f + (float)_rng.NextDouble() * 0.25f;
            p.Life         = p.MaxLife;
            p.StartColor   = lava
                ? ((i & 1) == 0 ? new Color(255, 218, 96, 230) : new Color(245, 108, 28, 220))
                : new Color(215, 242, 255, 200);
            p.EndColor     = lava ? new Color(210, 42, 10, 0) : new Color(215, 242, 255, 0);
            p.StartSize    = 2.2f + (float)_rng.NextDouble() * 1.4f;
            p.EndSize      = 0.8f;
            p.Kind         = ParticleKind.Glow;
        }
        ref var r = ref ps.Spawn();
        r.Position     = pos;
        r.Velocity     = back * 10f;
        r.MaxLife      = r.Life = 0.24f;
        r.StartColor   = lava ? new Color(255, 168, 56, 0) * 0.8f : new Color(200, 235, 255, 0) * 0.7f;
        r.EndColor     = Color.Transparent;
        r.StartSize    = 6f;
        r.EndSize      = 20f;
        r.Thickness    = 1.5f;
        r.Kind         = ParticleKind.Ring;
    }

    // Fluid dash wake: line of bubbles (water) or ember sparks (lava) strung behind along -`dir`.
    public static void WaterDashWake(ParticleSystem ps, Vector2 pos, Vector2 dir, bool lava = false)
    {
        const int Count = 9;
        var back = dir.LengthSquared() > 1e-6f ? -Vector2.Normalize(dir) : -Vector2.UnitX;
        for (int i = 0; i < Count; i++)
        {
            ref var p = ref ps.Spawn();
            float along = i * 2.5f + (float)_rng.NextDouble() * 2f;
            p.Position     = pos + back * along
                           + new Vector2(((float)_rng.NextDouble() - 0.5f) * 5f, ((float)_rng.NextDouble() - 0.5f) * 5f);
            p.Velocity     = back * (20f + (float)_rng.NextDouble() * 25f) + new Vector2(0f, -15f);
            p.Acceleration = new Vector2(0f, -40f);
            p.MaxLife      = 0.35f + (float)_rng.NextDouble() * 0.25f;
            p.Life         = p.MaxLife;
            p.StartColor   = lava
                ? ((i & 1) == 0 ? new Color(255, 214, 92, 225) : new Color(245, 96, 22, 215))
                : new Color(210, 240, 255, 190);
            p.EndColor     = lava ? new Color(210, 44, 12, 0) : new Color(210, 240, 255, 0);
            p.StartSize    = 2.0f + (float)_rng.NextDouble() * 1.2f;
            p.EndSize      = 0.8f;
            p.Kind         = ParticleKind.Glow;
        }
    }

    // Short bright streaks at the contact point, biased along `dir`. Used when a
    // slash/stab hitbox lands on a tile or an entity.
    public static void HitSpark(ParticleSystem ps, Vector2 pos, Vector2 dir, int count = 4)
        => HitSpark(ps, pos, dir, count, Color.LightYellow, new Color(255, 80, 20, 0));

    public static void HitSpark(ParticleSystem ps, Vector2 pos, Vector2 dir, int count,
                                Color startColor, Color endColor)
    {
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(1f, 0f);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float jit = ((float)_rng.NextDouble() - 0.5f) * 0.9f;
            var v = Rotate(dir, jit) * (80f + (float)_rng.NextDouble() * 80f);
            p.Position     = pos;
            p.Velocity     = v;
            p.Acceleration = -v * 4f;
            p.MaxLife      = 0.12f + (float)_rng.NextDouble() * 0.08f;
            p.Life         = p.MaxLife;
            p.StartColor   = startColor;
            p.EndColor     = endColor;
            p.StartSize    = 6f;
            p.EndSize      = 1f;
            p.Kind         = ParticleKind.Line;
        }
    }

    // Guard parry: a hit bounced off the shield. Sparks spray back along `dir` (which
    // points toward the attacker) in a wide fan, cold steel-blue fading to white so it
    // reads as deflection rather than as the warm HitSpark of a hit that landed.
    // `charged` — the parry also armed GuardRetaliate — throws more, faster sparks, so
    // the counter window has a visual tell of its own.
    public static void GuardSpark(ParticleSystem ps, Vector2 pos, Vector2 dir, bool charged)
    {
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(1f, 0f);
        int   count = charged ? 14 : 9;
        float speed = charged ? 220f : 150f;
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            // Near-hemispherical fan (±75°) off the incoming axis — a deflection
            // scatters, unlike HitSpark's tight cone along the strike direction.
            float jit = ((float)_rng.NextDouble() - 0.5f) * 2.6f;
            var   v   = Rotate(dir, jit) * (speed * (0.5f + (float)_rng.NextDouble()));
            p.Position        = pos;
            p.Velocity        = v;
            p.Acceleration    = -v * 3.5f;
            p.MaxLife         = 0.14f + (float)_rng.NextDouble() * 0.12f;
            p.Life            = p.MaxLife;
            p.StartColor      = charged ? Color.Cyan : Color.LightSteelBlue;
            p.EndColor        = new Color(255, 255, 255, 0);
            p.StartSize       = charged ? 8f : 6f;
            p.EndSize         = 1f;
            p.Kind            = ParticleKind.Line;
        }
    }

    // Directional knockback cue (Plans/HIT_FEEL_PLAN.md phase 5): a couple of streaks
    // shot along the resolved knockback direction, so a hit's effect reads even when
    // the camera doesn't follow. `strength` (0..1, same normalization HitFeelSystem
    // and GameAudio.HitConnect use) scales count/speed/size — a light tap is barely
    // visible, a heavy hit throws a visible streak.
    public static void KnockbackCue(ParticleSystem ps, Vector2 pos, Vector2 dir, float strength)
    {
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(1f, 0f);
        int count = 1 + (int)(strength * 3f);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float jit = ((float)_rng.NextDouble() - 0.5f) * 0.25f;
            float spd = (140f + strength * 220f) * (0.8f + (float)_rng.NextDouble() * 0.4f);
            p.Position     = pos + dir * (6f + i * 4f);
            p.Velocity     = Rotate(dir, jit) * spd;
            p.Acceleration = -p.Velocity * 2.5f;
            p.MaxLife      = 0.10f + strength * 0.08f;
            p.Life         = p.MaxLife;
            p.StartColor   = Color.White;
            p.EndColor     = new Color(255, 255, 255, 0);
            p.StartSize    = 10f + strength * 14f;
            p.EndSize      = 2f;
            p.Kind         = ParticleKind.Line;
        }
    }

    // Persistent-ish debris left at a hit/crush impact point (Plans/HIT_FEEL_PLAN.md
    // phase 7). Pragmatic reuse of the particle pool as a stand-in for a real decal —
    // near-zero launch velocity and a life measured in seconds (not the usual
    // fractions-of-a-second particle burst) so the chunks settle and sit rather than
    // fly apart, reading as debris left behind instead of a burst effect.
    public static void Decal(ParticleSystem ps, Vector2 pos, Color color, int count = 3)
    {
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = (float)(_rng.NextDouble() * MathHelper.TwoPi);
            float spd = 6f + (float)_rng.NextDouble() * 14f;
            p.Position        = pos;
            p.Velocity        = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * spd;
            p.Acceleration    = new Vector2(0f, 60f);
            p.MaxLife         = 2.2f + (float)_rng.NextDouble() * 1.2f;
            p.Life            = p.MaxLife;
            p.StartColor      = color;
            p.EndColor        = color * 0f;
            p.StartSize       = 2.5f + (float)_rng.NextDouble() * 1.5f;
            p.EndSize         = p.StartSize * 0.8f;
            p.AngularVelocity = (float)(_rng.NextDouble() - 0.5) * 2f;
            p.Kind            = ParticleKind.Square;
        }
    }

    // Soft puff that grows + fades. Use for landings, jump-dust, sprout puffs.
    // A spitter's shot bursting: a lime flash, a fan of lime/team droplets.
    public static void ShotBurst(ParticleSystem ps, Vector2 pos, Color lime, Color team)
    {
        Flash(ps, pos, 16f, lime, 0.08f);
        for (int i = 0; i < 8; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = (float)(_rng.NextDouble() * MathHelper.TwoPi);
            var v = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * (50f + (float)_rng.NextDouble() * 70f);
            p.Position     = pos;
            p.Velocity     = v;
            p.Acceleration = -v * 3f;
            p.MaxLife      = 0.18f + (float)_rng.NextDouble() * 0.12f;
            p.Life         = p.MaxLife;
            p.StartColor   = (i & 1) == 0 ? lime : team;
            p.EndColor     = Color.Transparent;
            p.StartSize    = 3f;
            p.EndSize      = 1f;
            p.Kind         = ParticleKind.Disc;
        }
    }

    public static void Puff(ParticleSystem ps, Vector2 pos, Color color, int count = 5)
    {
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = (float)(_rng.NextDouble() * MathHelper.TwoPi);
            float spd = 10f + (float)_rng.NextDouble() * 20f;
            p.Position     = pos + new Vector2(((float)_rng.NextDouble() - 0.5f) * 6f, 0f);
            p.Velocity     = new Vector2(MathF.Cos(ang) * spd, -10f - (float)_rng.NextDouble() * 20f);
            p.Acceleration = new Vector2(0f, 30f);
            p.MaxLife      = 0.5f + (float)_rng.NextDouble() * 0.3f;
            p.Life         = p.MaxLife;
            p.StartColor   = color;
            p.EndColor     = color * 0f;
            p.StartSize    = 4f;
            p.EndSize      = 8f;
            p.Kind         = ParticleKind.Disc;
        }
    }

    // Crumbs shed by a flying clod: spawned within its radius, thrown back against its
    // travel and dropped by gravity, in the material's color. Called per rendered frame
    // with a count scaled to speed (CosmeticUpdateSystem) — level-triggered, so a
    // rollback needs nothing.
    public static void DirtTrail(ParticleSystem ps, Vector2 pos, Vector2 vel, float radius, Color color, int count)
    {
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = (float)(_rng.NextDouble() * MathHelper.TwoPi);
            float rr  = (float)_rng.NextDouble() * radius;
            var jitter = new Vector2(((float)_rng.NextDouble() - 0.5f), ((float)_rng.NextDouble() - 0.5f)) * 40f;
            p.Position     = pos + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * rr;
            p.Velocity     = -vel * 0.2f + jitter;
            p.Acceleration = new Vector2(0f, 240f);
            p.MaxLife      = 0.25f + (float)_rng.NextDouble() * 0.25f;
            p.Life         = p.MaxLife;
            p.StartColor   = color;
            p.EndColor     = color * 0f;
            p.StartSize    = 2.5f;
            p.EndSize      = 1f;
            p.AngularVelocity = (float)(_rng.NextDouble() - 0.5) * 10f;
            p.Kind         = ParticleKind.Square;
        }
    }

    // A clod landing: a wide, low fan of chunks in the material's color, count scaled
    // by the blocks it carried. Bigger and flatter than TileBreak — it's a splash, not
    // a shatter.
    public static void MassSplash(ParticleSystem ps, Vector2 pos, Color color, int blocks)
    {
        int count = Math.Clamp(6 + blocks * 2, 6, 40);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            // Upward-biased fan: −160°..−20° from +x (y-down), heavier toward the sides.
            float ang = MathHelper.ToRadians(-160f + (float)_rng.NextDouble() * 140f);
            float spd = 60f + (float)_rng.NextDouble() * 120f;
            p.Position        = pos;
            p.Velocity        = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * spd;
            p.Acceleration    = new Vector2(0f, 300f);
            p.MaxLife         = 0.45f + (float)_rng.NextDouble() * 0.35f;
            p.Life            = p.MaxLife;
            p.StartColor      = color;
            p.EndColor        = color * 0f;
            p.StartSize       = 4f;
            p.EndSize         = 1.5f;
            p.AngularVelocity = (float)(_rng.NextDouble() - 0.5) * 12f;
            p.Kind            = ParticleKind.Square;
        }
    }

    // An explosion going off: a fast, bright radial shell out to the blast's actual
    // reach, so what the player sees is the hitbox ring rather than a generic puff. No
    // gravity on the sparks — the shell should read as a pressure front leaving the
    // epicentre, and arcing it downward would blur the radius the blast actually has.
    public static void Blast(ParticleSystem ps, Vector2 pos, float radius)
    {
        const int Count = 28;
        for (int i = 0; i < Count; i++)
        {
            ref var p = ref ps.Spawn();
            float ang  = (i / (float)Count) * MathHelper.TwoPi
                       + (float)_rng.NextDouble() * 0.2f;
            var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            // Speed set so a spark covers roughly the blast radius over its life —
            // the shell arrives where the ring hitboxes were.
            float life = 0.22f + (float)_rng.NextDouble() * 0.16f;
            float spd  = radius / life * (0.7f + (float)_rng.NextDouble() * 0.5f);
            p.Position     = pos + dir * (radius * 0.15f);
            p.Velocity     = dir * spd;
            p.Acceleration = Vector2.Zero;
            p.MaxLife      = life;
            p.Life         = life;
            p.StartColor   = new Color(255, 245, 210);
            p.EndColor     = new Color(255, 140, 40) * 0f;
            p.StartSize    = 5f;
            p.EndSize      = 1f;
            p.Kind         = ParticleKind.Square;
        }
    }

    // Drifting botanical spores emitted continuously from a charging or ticking pinecone
    // explosive. Rate and drift energy scale smoothly with `intensity` (0..1): sleepy lazy
    // pollen wisps early -> dense luminous spore cloud right before detonation.
    public static void PineconeSporeStream(ParticleSystem ps, Vector2 pos, float radius,
                                           float intensity, Vector2 inheritVel, float dt)
    {
        if (dt <= 0f) return;
        float s        = MathHelper.Clamp(intensity, 0f, 1f);
        float rate     = MathHelper.Lerp(6f, 28f, s * s);
        float expected = rate * dt;
        int   count    = (int)expected;
        if (R() < expected - count) count++;
        if (count > 4) count = 4;
        for (int i = 0; i < count; i++)
            PineconeSpore(ps, pos, radius, s, inheritVel);
    }

    // One buoyant glowing spore mote (warm pollen-gold / chartreuse-cream) curling gently
    // upward from a pinecone's scale crevices. Semi-luminous alpha keeps spores legible
    // over both bright forest sky and dark underground wood.
    public static void PineconeSpore(ParticleSystem ps, Vector2 pos, float radius,
                                     float intensity, Vector2 inheritVel = default)
    {
        float s   = MathHelper.Clamp(intensity, 0f, 1f);
        float ang = R() * MathHelper.TwoPi;
        float r   = radius * (0.30f + R() * 0.55f);
        var spawnPos = pos + new Vector2(MathF.Cos(ang) * r * 0.85f, MathF.Sin(ang) * r - radius * 0.12f);

        var outDir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
        var vel = inheritVel * 0.15f
                + outDir * (10f + 20f * s) * (0.6f + R() * 0.7f)
                + new Vector2(Rs() * (10f + 12f * s), -(12f + 22f * s + R() * 14f));
        var acc = -vel * 1.45f + new Vector2(Rs() * 16f, -15f); // gentle drag + lateral curl + upward buoyancy

        // Botanical spore palette: warm pollen-gold, soft chartreuse-pollen, radiant cream-amber.
        float roll = R();
        Color baseHue = roll < 0.45f ? new Color(246, 212, 82)
                      : roll < 0.78f ? new Color(224, 232, 102)
                                     : new Color(255, 240, 156);
        var haloCol = Color.Lerp(baseHue, new Color(255, 250, 212), s * 0.45f);
        float life  = 0.55f + R() * 0.48f;

        ref var p = ref ps.Spawn();
        p.Position     = spawnPos;
        p.Velocity     = vel;
        p.Acceleration = acc;
        p.MaxLife      = p.Life = life;
        p.StartColor   = new Color(haloCol.R, haloCol.G, haloCol.B, (byte)135);
        p.EndColor     = Color.Transparent;
        p.StartSize    = 2.8f + R() * 1.6f + 0.9f * s;
        p.EndSize      = 1.2f;
        p.Kind         = ParticleKind.Glow;

        // Crisp pinpoint pollen core paired with ~55%+ of spores so they sparkle over light skies.
        if (R() < 0.52f + 0.30f * s)
        {
            ref var c = ref ps.Spawn();
            c.Position     = spawnPos;
            c.Velocity     = vel;
            c.Acceleration = acc;
            c.MaxLife      = c.Life = life * 0.85f;
            c.StartColor   = new Color(255, 250, 214, 225);
            c.EndColor     = Color.Transparent;
            c.StartSize    = 1.15f + R() * 0.45f;
            c.EndSize      = 0.5f;
            c.Kind         = ParticleKind.Disc;
        }
    }

    // Detonation cloud for a pinecone explosive: an expanding, lingering cloud of luminous
    // buoyant spores + sparkly pollen flecks + chunky tumbling bark-brown scale fragments.
    public static void PineconeSporeBurst(ParticleSystem ps, Vector2 pos, float radius,
                                          float blastScale, bool reducedFlashes = false)
    {
        float bs   = MathHelper.Clamp(blastScale, 0f, 1f);
        float gain = reducedFlashes ? 0.65f : 1f;

        // 1. Expanding lingering glowing spore cloud (fast initial puff, brakes into slow upward drift).
        int sporeCount = 22 + (int)(16f * bs);
        for (int i = 0; i < sporeCount; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = (i / (float)sporeCount) * MathHelper.TwoPi + Rs() * 0.28f;
            var   dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            float spd = radius * (1.25f + R() * 1.45f);
            var   v   = dir * spd + new Vector2(0f, -14f);

            float roll = R();
            Color hue = roll < 0.42f ? new Color(248, 214, 82)
                      : roll < 0.74f ? new Color(224, 234, 104)
                                     : new Color(255, 244, 174);
            byte alpha = (byte)(145 * gain);

            p.Position     = pos + dir * (3f + R() * 8f);
            p.Velocity     = v;
            p.Acceleration = -v * 2.55f + new Vector2(Rs() * 20f, -20f);
            p.MaxLife      = p.Life = 0.65f + R() * 0.70f;
            p.StartColor   = new Color((byte)(hue.R * gain), (byte)(hue.G * gain), (byte)(hue.B * gain), alpha);
            p.EndColor     = Color.Transparent;
            p.StartSize    = 3.2f + R() * 2.6f;
            p.EndSize      = 5.4f + R() * 2.4f;
            p.Kind         = ParticleKind.Glow;
        }

        // 2. Crisp floating pollen pinpoint motes hanging inside the opened crater.
        int speckCount = 12 + (int)(8f * bs);
        for (int i = 0; i < speckCount; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = R() * MathHelper.TwoPi;
            var   dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            float spd = radius * (0.55f + R() * 1.15f);
            var   v   = dir * spd + new Vector2(0f, -18f);

            p.Position     = pos + dir * (2f + R() * 6f);
            p.Velocity     = v;
            p.Acceleration = -v * 2.40f + new Vector2(Rs() * 16f, -18f);
            p.MaxLife      = p.Life = 0.55f + R() * 0.65f;
            p.StartColor   = new Color((byte)(255f * gain), (byte)(250f * gain), (byte)(216f * gain), (byte)(225f * gain));
            p.EndColor     = Color.Transparent;
            p.StartSize    = 1.3f + R() * 0.7f;
            p.EndSize      = 0.5f;
            p.Kind         = ParticleKind.Disc;
        }

        // 3. Tumbling chunky bark-brown pinecone scale fragments arcing out under gravity.
        int barkCount = 10 + (int)(6f * bs);
        for (int i = 0; i < barkCount; i++)
        {
            ref var p = ref ps.Spawn();
            float ang = (i / (float)barkCount) * MathHelper.TwoPi + Rs() * 0.35f;
            var   dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            float spd = (85f + R() * 155f) * (0.80f + 0.40f * bs);
            var   v   = dir * spd + new Vector2(0f, -45f - R() * 40f);

            Color barkCol = (i % 3) switch
            {
                0 => new Color(148,  94, 54), // warm cedar
                1 => new Color(106,  64, 38), // deep bark
                _ => new Color(188, 138, 86), // sunlit scale tip
            };

            p.Position        = pos + dir * (2f + R() * 5f);
            p.Velocity        = v;
            p.Acceleration    = -v * 0.45f + new Vector2(0f, 265f);
            p.MaxLife         = p.Life = 0.42f + R() * 0.36f;
            p.StartColor      = barkCol;
            p.EndColor        = barkCol * 0f;
            p.StartSize       = 2.6f + R() * 1.8f;
            p.EndSize         = 1.1f;
            p.Rotation        = R() * MathHelper.TwoPi;
            p.AngularVelocity = Rs() * 15f;
            p.Kind            = ParticleKind.Square;
        }
    }

    // ── Movement ────────────────────────────────────────────────────────────────
    // Soft-cloud presets use ParticleKind.Glow (ParticleSystem.SoftDot); opaque colors
    // read as dust, alpha-0 colors add light. Movement presets are fired by
    // MotionFxSystem off rendered-frame edges/levels — see its header.

    public static readonly Color DustColor = new(200, 185, 150);
    public static readonly Color AirColor  = new(235, 245, 255);

    // One soft cloud puff: grows while it drifts and decelerates, fades out.
    private static void Cloud(ParticleSystem ps, Vector2 pos, Vector2 vel, Color color,
                              float size, float life, float drag = 3f)
    {
        ref var p = ref ps.Spawn();
        p.Position     = pos;
        p.Velocity     = vel;
        p.Acceleration = -vel * drag + new Vector2(0f, -8f);
        p.MaxLife      = life * (0.8f + R() * 0.4f);
        p.Life         = p.MaxLife;
        p.StartColor   = color * 0.85f;
        p.EndColor     = color * 0f;
        p.StartSize    = size * (0.8f + R() * 0.4f);
        p.EndSize      = p.StartSize * 2.2f;
        p.Rotation     = R() * MathHelper.TwoPi;
        p.Kind         = ParticleKind.Glow;
    }

    // Ground take-off: lateral dust puffs kicked out along the floor, shifted slightly
    // behind the pushing foot and biased opposite horizontal travel so the push-off heel
    // stays readable, with only a light reduced central lift cloud.
    public static void JumpDust(ParticleSystem ps, Vector2 feet, float vx, float scale = 1f)
    {
        int count = Math.Max(4, (int)(5f * scale) + 2);
        float moveBias = MathF.Min(MathF.Abs(vx) / 60f, 1f);
        float back = -MathF.Sign(vx) * moveBias;
        var origin = feet + new Vector2(back * 2.5f, 0f);
        for (int i = 0; i < count; i++)
        {
            float side = i % 2 == 0 ? -1f : 1f;
            float spd  = (38f + R() * 48f) * scale * (1f + 0.65f * side * back);
            Cloud(ps, origin + new Vector2(side * (1.5f + R() * 2.5f), -0.8f),
                  new Vector2(side * spd, -4f - R() * 10f),
                  DustColor, 4.8f * scale, 0.38f, drag: 3.5f);
        }
        // Light central lift cloud (reduced so lateral puffs carry the silhouette
        // and the pushing boot/ankle stays clear).
        Cloud(ps, origin + new Vector2(0f, -1.5f),
              new Vector2(back * 8f, -10f),
              DustColor * 0.65f, 4.0f * scale, 0.22f, drag: 3.5f);
    }

    // Mid-air jump: a flat ring of air puffs blown out horizontally under the feet
    // (the "kicked off nothing" read), with a faint ring outline for definition.
    public static void AirJumpRing(ParticleSystem ps, Vector2 feet, float vx)
    {
        const int Count = 12;
        for (int i = 0; i < Count; i++)
        {
            float a   = i / (float)Count * MathHelper.TwoPi + R() * 0.3f;
            var   dir = new Vector2(MathF.Cos(a), MathF.Sin(a) * 0.3f);
            Cloud(ps, feet + dir * 4f, dir * (90f + R() * 30f) + new Vector2(-vx * 0.15f, 30f),
                  AirColor, 7f, 0.38f, drag: 4.5f);
        }
        ref var r = ref ps.Spawn();
        r.Position     = feet;
        r.Velocity     = new Vector2(-vx * 0.1f, 40f);
        r.MaxLife      = r.Life = 0.22f;
        r.StartColor   = new Color(255, 255, 255, 0) * 0.9f;
        r.EndColor     = Color.Transparent;
        r.StartSize    = 10f;
        r.EndSize      = 30f;
        r.Thickness    = 2f;
        r.Kind         = ParticleKind.Ring;
    }

    // Push off a wall: puffs fanned along the wall face (up and down) and a few
    // thrown out from it. `wallDir` is the side the wall is on (+1 = right).
    public static void WallJumpPuff(ParticleSystem ps, Vector2 contact, int wallDir)
    {
        for (int i = 0; i < 8; i++)
        {
            float along = Rs();
            var v = new Vector2(-wallDir * (15f + R() * 40f), along * 80f);
            Cloud(ps, contact + new Vector2(0f, along * 6f), v, DustColor, 6f, 0.4f);
        }
    }

    // Landing: dust splashed sideways along the floor, scaled by impact speed.
    // `impact` is the downward speed at touchdown (px/s). Lateral puffs clear the
    // landing boot so first foot contact remains readable; hard-drop debris scales
    // proportionally once impact exceeds a moderate drop.
    public static void LandingDust(ParticleSystem ps, Vector2 feet, float impact)
    {
        float s = MathHelper.Clamp((impact - 90f) / 310f, 0f, 1f);
        int count = 3 + (int)(8f * s);
        for (int i = 0; i < count; i++)
        {
            float side = i % 2 == 0 ? -1f : 1f;
            float spread = 2f + R() * 4f;
            Cloud(ps, feet + new Vector2(side * spread, -0.8f),
                  new Vector2(side * (28f + R() * 52f) * (0.55f + 0.9f * s), -3f - R() * (8f + 6f * s)),
                  DustColor, 3.6f + 3.6f * s, 0.32f + 0.20f * s, drag: 3.4f);
        }
        float hard = MathHelper.Clamp((impact - 220f) / 220f, 0f, 1f);
        int debrisCount = (int)MathF.Round(hard * 7f);
        if (debrisCount > 0) Debris(ps, feet, DustColor, debrisCount);
    }

    // Small grit chips popped up off the floor (hard landings, skids).
    private static void Debris(ParticleSystem ps, Vector2 pos, Color color, int count)
    {
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            p.Position        = pos + new Vector2(Rs() * 8f, -1f);
            p.Velocity        = new Vector2(Rs() * 70f, -60f - R() * 90f);
            p.Acceleration    = new Vector2(0f, 500f);
            p.MaxLife         = p.Life = 0.3f + R() * 0.2f;
            p.StartColor      = color;
            p.EndColor        = color * 0f;
            p.StartSize       = 2f;
            p.EndSize         = 1f;
            p.AngularVelocity = Rs() * 10f;
            p.Kind            = ParticleKind.Square;
        }
    }

    // Ground skid on a hard reversal/stop: dust thrown forward along the travel.
    public static void SkidDust(ParticleSystem ps, Vector2 feet, float vx)
    {
        Cloud(ps, feet + new Vector2(Rs() * 3f, -1f),
              new Vector2(vx * (0.25f + R() * 0.25f), -10f - R() * 15f), DustColor, 5f, 0.35f);
        if (R() < 0.35f) Debris(ps, feet, DustColor, 1);
    }

    // Ground brace / shove-back gravel spray: player movement digging heels in against
    // a significant force without going flying. Kicks chunky ground-tinted gravel and a
    // low dust plume forward along `slideDir` (the direction the shove pushes the feet).
    public static void BraceGravel(ParticleSystem ps, Vector2 feet, float slideDir,
                                   float intensity, Color tileColor, int chunks = 3)
    {
        float dir = slideDir >= 0f ? 1f : -1f;
        float s   = MathHelper.Clamp(intensity, 0f, 1f);
        Cloud(ps, feet + new Vector2(dir * (2f + R() * 4f), -1f),
              new Vector2(dir * (35f + 65f * s + R() * 30f), -12f - R() * 20f),
              Color.Lerp(DustColor, tileColor, 0.35f), 5.5f + 3f * s, 0.32f + 0.14f * s);

        for (int i = 0; i < chunks; i++)
        {
            ref var p = ref ps.Spawn();
            float speedX = dir * (55f + 115f * s) * (0.65f + R() * 0.7f);
            float speedY = -(35f + 75f * s) * (0.6f + R() * 0.8f);
            p.Position        = feet + new Vector2(Rs() * 4f + dir * 2f, -1f);
            p.Velocity        = new Vector2(speedX, speedY);
            p.Acceleration    = new Vector2(-speedX * 0.6f, 480f);
            p.MaxLife         = p.Life = 0.26f + R() * 0.22f;
            p.StartColor      = Color.Lerp(tileColor, DustColor, R() * 0.45f);
            p.EndColor        = p.StartColor * 0f;
            p.StartSize       = 2.2f + R() * (1.4f + s);
            p.EndSize         = 0.8f;
            p.AngularVelocity = Rs() * 14f;
            p.Kind            = ParticleKind.Square;
        }
    }

    // Friction dust while sliding down a wall. `contact` sits on the wall face.
    public static void WallSlideDust(ParticleSystem ps, Vector2 contact, int wallDir, float vy)
    {
        Cloud(ps, contact + new Vector2(0f, Rs() * 3f),
              new Vector2(-wallDir * (10f + R() * 20f), -vy * 0.2f), DustColor, 4f, 0.3f);
    }

    public static readonly Color BarkColor = new(140, 110, 80);
    public static readonly Color LeafColor = new(110, 165, 80);

    // Bark dust while sliding down a z = -1 trunk: the trunk is behind the body, so the
    // puffs come off the hands/body and drift up and out to either side.
    public static void TrunkSlideDust(ParticleSystem ps, Vector2 pos, float vy)
    {
        Cloud(ps, pos + new Vector2(Rs() * 4f, Rs() * 3f),
              new Vector2(Rs() * 18f, -vy * 0.2f), BarkColor, 4f, 0.3f);
    }

    // Kick off a trunk: a few bark puffs thrown opposite the launch.
    public static void TrunkKickPuff(ParticleSystem ps, Vector2 pos, Vector2 vel)
    {
        var back = vel.LengthSquared() > 1e-3f ? -Vector2.Normalize(vel) : new Vector2(0f, 1f);
        for (int i = 0; i < 5; i++)
            Cloud(ps, pos + new Vector2(Rs() * 4f, Rs() * 4f),
                  back * (20f + R() * 30f) + new Vector2(Rs() * 15f, 0f), BarkColor, 5f, 0.35f);
    }

    // Leaves brushed aside when moving through +1 foliage: a small green flutter.
    public static void LeafRustle(ParticleSystem ps, Vector2 pos, Vector2 vel)
    {
        Cloud(ps, pos + new Vector2(Rs() * 6f, Rs() * 8f),
              vel * 0.15f + new Vector2(Rs() * 15f, Rs() * 10f), LeafColor, 3f, 0.4f, drag: 2f);
    }

    // Speed lines: thin white streaks spawned around the body that hang nearly still
    // in world space as the body leaves them behind, so they read as wind rushing past.
    // `strength` 0..1 from how far over the threshold speed the body is.
    public static void SpeedLines(ParticleSystem ps, Vector2 center, Vector2 vel, float radius,
                                  float strength, int count)
    {
        if (vel.LengthSquared() < 1e-3f) return;
        var dir  = Vector2.Normalize(vel);
        var perp = new Vector2(-dir.Y, dir.X);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            p.Position     = center + perp * Rs() * radius * 1.3f - dir * (radius * (0.2f + R() * 0.8f));
            p.Velocity     = vel * 0.12f;
            p.MaxLife      = p.Life = 0.10f + R() * 0.08f;
            p.StartColor   = new Color(255, 255, 255, 0) * (0.35f + 0.45f * strength);
            p.EndColor     = Color.Transparent;
            p.StartSize    = 10f + 22f * strength + R() * 8f;
            p.EndSize      = p.StartSize * 0.4f;
            p.Kind         = ParticleKind.Line;
        }
    }

    // Dash start: a burst of streaks and air thrown back opposite the dash, dust off the
    // floor when grounded, and a brief flash where the body launched from.
    public static void DashBurst(ParticleSystem ps, Vector2 pos, Vector2 dir, bool grounded, Vector2 feet)
    {
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(1f, 0f);
        for (int i = 0; i < 10; i++)
        {
            ref var p = ref ps.Spawn();
            var v = Rotate(-dir, Rs() * 0.7f) * (160f + R() * 160f);
            p.Position     = pos + new Vector2(Rs(), Rs()) * 4f;
            p.Velocity     = v;
            p.Acceleration = -v * 5f;
            p.MaxLife      = p.Life = 0.14f + R() * 0.08f;
            p.StartColor   = new Color(230, 245, 255, 0);
            p.EndColor     = Color.Transparent;
            p.StartSize    = 12f + R() * 10f;
            p.EndSize      = 2f;
            p.Thickness    = 1.5f;
            p.Kind         = ParticleKind.Line;
        }
        for (int i = 0; i < 5; i++)
            Cloud(ps, pos - dir * 4f, Rotate(-dir, Rs() * 0.9f) * (60f + R() * 60f), AirColor, 7f, 0.3f, drag: 5f);
        if (grounded) JumpDust(ps, feet, dir.X * 300f, 0.8f);
        Flash(ps, pos, 26f, new Color(200, 230, 255), 0.08f);
    }

    // While dashing: a fading afterimage blob + a streak or two left at the body.
    public static void DashTrail(ParticleSystem ps, Vector2 pos, Vector2 vel, Color tint)
    {
        ref var p = ref ps.Spawn();
        p.Position   = pos;
        p.MaxLife    = p.Life = 0.18f;
        p.StartColor = new Color(tint.R, tint.G, tint.B, (byte)0) * 0.45f;
        p.EndColor   = Color.Transparent;
        p.StartSize  = PlayerCharacter.Radius * 2.2f;
        p.EndSize    = PlayerCharacter.Radius * 1.4f;
        p.Kind       = ParticleKind.Glow;
        SpeedLines(ps, pos, vel, PlayerCharacter.Radius, 1f, 2);
    }

    // Airborne after a launch: grey smoke left behind the tumbling body (the "you got
    // sent" cue). `strength` 0..1 by speed.
    public static void LaunchSmoke(ParticleSystem ps, Vector2 pos, Vector2 vel, float strength)
    {
        Cloud(ps, pos + new Vector2(Rs(), Rs()) * 4f, -vel * 0.05f + new Vector2(Rs(), Rs()) * 10f,
              new Color(170, 170, 175), 6f + 6f * strength, 0.5f + 0.3f * strength, drag: 1.5f);
        if (R() < 0.5f * strength)
        {
            ref var p = ref ps.Spawn();
            p.Position     = pos;
            p.Velocity     = new Vector2(Rs(), Rs()) * 40f - vel * 0.1f;
            p.Acceleration = new Vector2(0f, 120f);
            p.MaxLife      = p.Life = 0.3f + R() * 0.2f;
            p.StartColor   = new Color(255, 200, 120, 0);
            p.EndColor     = Color.Transparent;
            p.StartSize    = 3f;
            p.EndSize      = 1f;
            p.Kind         = ParticleKind.Glow;
        }
    }

    // ── Combat ──────────────────────────────────────────────────────────────────

    // Blade trail: short tapered spark streaks strewn along the knife's swept segment
    // (fallback when no rendered swing arc is active, or in Sparks VFX style). Kept crisp
    // (60–90 ms) instead of lingering 140–280 ms lines (§5A.3).
    public static void BladeSparks(ParticleSystem ps, Vector2 from, Vector2 to, Color color, float dt)
    {
        var seg = to - from;
        float len = seg.Length();
        if (len < 0.5f || dt <= 0f) return;
        var dir = seg / len;
        float tipSpeed = len / dt;
        int count = Math.Clamp((int)(len / 6f), 1, 4);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            // Speed rides the swing but is clamped, so a fast flick doesn't throw sparks
            // across the screen. Drag × life stays under 1 so the streak never stalls
            // and loses its heading (Line draws along velocity).
            float speed = MathHelper.Clamp(tipSpeed * (0.25f + 0.3f * R()), 90f, 380f);
            p.Position     = from + seg * R();
            p.Velocity     = Rotate(-dir, Rs() * 0.25f) * speed;
            p.Acceleration = -p.Velocity * 3.5f + new Vector2(0f, 20f);
            p.MaxLife      = p.Life = 0.055f + R() * 0.035f;   // 55–90 ms
            p.StartColor   = Add(Color.Lerp(color, Color.White, 0.35f + 0.45f * R()));
            p.EndColor     = Color.Transparent;
            p.StartSize    = 5.5f + R() * 5.0f;   // compact tapered streak length
            p.EndSize      = 1.0f;
            p.Thickness    = 1f;
            p.Kind         = ParticleKind.Line;
        }
    }

    // Crisp short contact accent chips (§5A.3 / §5B): 2–4 tapered directional chips at
    // the exact contact point lasting 50–90 ms so impact direction pops without lingering lines.
    public static void ContactChips(ParticleSystem ps, Vector2 pos, Vector2 dir,
                                    Color startColor, Color endColor, int count = 3)
    {
        int n = Math.Clamp(count, 2, 4);
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(1f, 0f);
        for (int i = 0; i < n; i++)
        {
            ref var p = ref ps.Spawn();
            float fan = n > 1 ? ((2f * i / (n - 1) - 1f) * 0.42f + Rs() * 0.14f) : Rs() * 0.35f;
            var v = Rotate(dir, fan) * (120f + R() * 95f);
            p.Position     = pos;
            p.Velocity     = v;
            p.Acceleration = -v * 4.5f;
            p.MaxLife      = p.Life = 0.050f + R() * 0.040f;   // 50–90 ms
            p.StartColor   = startColor;
            p.EndColor     = endColor;
            p.StartSize    = 5.0f + R() * 3.0f;
            p.EndSize      = 0.8f;
            p.Thickness    = 1.35f;
            p.Kind         = ParticleKind.Line;
        }
    }

    // One additive flash: a short-lived glow that pops large and shrinks.
    // `intensity` (0..1) lets ReducedFlashes cap additive brightness gently (§7F).
    public static void Flash(ParticleSystem ps, Vector2 pos, float size, Color color,
                             float life = 0.1f, float intensity = 1f)
    {
        float gain = MathHelper.Clamp(intensity, 0f, 1f);
        if (gain <= 0f || size <= 0f) return;
        ref var p = ref ps.Spawn();
        p.Position   = pos;
        p.MaxLife    = p.Life = life;
        p.StartColor = Add(color) * gain;
        p.EndColor   = Color.Transparent;
        p.StartSize  = size;
        p.EndSize    = size * 0.5f;
        p.Kind       = ParticleKind.Glow;
        ref var c = ref ps.Spawn();   // hot white core
        c.Position   = pos;
        c.MaxLife    = c.Life = life * 0.6f;
        c.StartColor = new Color(255, 255, 255, 0) * gain;
        c.EndColor   = Color.Transparent;
        c.StartSize  = size * 0.45f;
        c.EndSize    = size * 0.2f;
        c.Kind       = ParticleKind.Glow;
    }

    // Expanding outline ring — shockwave off a heavy hit or a parry.
    public static void Shockwave(ParticleSystem ps, Vector2 pos, float radius, Color color,
                                 float life = 0.2f, float thickness = 2f)
    {
        ref var p = ref ps.Spawn();
        p.Position   = pos;
        p.MaxLife    = p.Life = life;
        p.StartColor = Add(color);
        p.EndColor   = Color.Transparent;
        p.StartSize  = radius * 0.4f;
        p.EndSize    = radius * 2f;
        p.Thickness  = thickness;
        p.Kind       = ParticleKind.Ring;
    }

    // Hot embers: slow glowing motes that fall under gravity after the spark burst.
    public static void Embers(ParticleSystem ps, Vector2 pos, Vector2 dir, Color color, int count)
    {
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(0f, -1f);
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            p.Position     = pos;
            p.Velocity     = Rotate(dir, Rs() * 1.4f) * (50f + R() * 110f);
            p.Acceleration = new Vector2(0f, 260f) - p.Velocity * 1.2f;
            p.MaxLife      = p.Life = 0.35f + R() * 0.35f;
            p.StartColor   = Add(color);
            p.EndColor     = new Color(255, 60, 10, 0) * 0f;
            p.StartSize    = 2.5f + R() * 2f;
            p.EndSize      = 1f;
            p.Kind         = ParticleKind.Glow;
        }
    }

    // A strong hit (one that earned hitstop): flash, shockwave, compact directional shards
    // on the incoming side, short contact chips, and falling embers. `strength` 0..1.
    public static void HeavyHit(ParticleSystem ps, Vector2 pos, Vector2 dir, float strength,
                                bool reducedFlashes = false)
    {
        if (dir.LengthSquared() > 1e-4f) dir.Normalize(); else dir = new Vector2(1f, 0f);
        float flashSize  = (30f + 22f * strength) * (reducedFlashes ? 0.65f : 1f);
        float flashGain  = reducedFlashes ? 0.45f : 1f;
        Flash(ps, pos, flashSize, new Color(255, 230, 170), 0.10f, intensity: flashGain);
        Shockwave(ps, pos, 11f + 8f * strength, new Color(255, 240, 210) * (reducedFlashes ? 0.65f : 1f),
                  0.19f, 2.2f);
        int radial = 8 + (int)(6 * strength);
        for (int i = 0; i < radial; i++)
        {
            ref var p = ref ps.Spawn();
            float a = i / (float)radial * MathHelper.TwoPi + R() * 0.3f;
            var v = new Vector2(MathF.Cos(a), MathF.Sin(a)) * (170f + R() * 145f) * (0.8f + strength * 0.45f);
            p.Position     = pos;
            p.Velocity     = v;
            p.Acceleration = -v * 5.2f;
            p.MaxLife      = p.Life = 0.08f + R() * 0.06f;
            p.StartColor   = new Color(255, 250, 220, 0) * (reducedFlashes ? 0.65f : 1f);
            p.EndColor     = new Color(255, 120, 30, 0) * 0f;
            p.StartSize    = 8.5f + R() * 6.5f;
            p.EndSize      = 1.6f;
            p.Thickness    = 1.8f;
            p.Kind         = ParticleKind.Line;
        }
        ContactChips(ps, pos, dir, new Color(255, 244, 210), new Color(56, 44, 36, 0),
                     count: strength >= 0.8f ? 4 : 3);
        HitSpark(ps, pos, dir, count: 5 + (int)(5 * strength));
        Embers(ps, pos, dir, new Color(255, 190, 90), 5 + (int)(5 * strength));
    }

    // A hit landing on a guard/shield: the parry fan (GuardSpark) plus a cold flash at
    // the contact, a tight shockwave, and metallic embers that drop off the shield face.
    public static void ShieldHit(ParticleSystem ps, Vector2 pos, Vector2 dir, bool charged,
                                 bool reducedFlashes = false)
    {
        var hue = charged ? Color.Cyan : new Color(255, 210, 150);   // bronze shield glint
        GuardSpark(ps, pos, dir, charged);
        float flashSize = (charged ? 36f : 26f) * (reducedFlashes ? 0.65f : 1f);
        Flash(ps, pos, flashSize, hue, charged ? 0.12f : 0.09f, intensity: reducedFlashes ? 0.45f : 1f);
        Shockwave(ps, pos, charged ? 15f : 10f, hue * (reducedFlashes ? 0.65f : 1f),
                  0.18f, charged ? 2.5f : 1.5f);
        Embers(ps, pos, dir, charged ? new Color(150, 240, 255) : new Color(255, 200, 120), charged ? 10 : 6);
    }

    // Stab charge wind-up: motes spawned on a ring that converge onto `center` (the weapon hand), so
    // the energy visibly gathers. `f` 0..1 is the charge fraction.
    public static void ChargeMotes(ParticleSystem ps, Vector2 center, Color color, float f)
    {
        float life = 0.25f;
        float r    = 26f - 8f * f;
        float a    = R() * MathHelper.TwoPi;
        var   dir  = new Vector2(MathF.Cos(a), MathF.Sin(a));
        ref var p = ref ps.Spawn();
        p.Position   = center + dir * r;
        p.Velocity   = -dir * (r / life);
        p.MaxLife    = p.Life = life;
        p.StartColor = Add(color) * 0.2f;
        p.EndColor   = Add(color);
        p.StartSize  = 2f + 2f * f;
        p.EndSize    = 1.5f;
        p.Kind       = ParticleKind.Glow;
    }

    // PulseAction startup: compressed air streaks + luminous motes sucked rapidly inward
    // toward the caster's core before the wave explodes outward. `u` is startup progress 0..1.
    public static void PulseGather(ParticleSystem ps, Vector2 center, Color color, float u)
    {
        float life = 0.14f;
        float r    = MathHelper.Lerp(46f, 22f, u) + Rs() * 6f;
        float a    = R() * MathHelper.TwoPi;
        var   dir  = new Vector2(MathF.Cos(a), MathF.Sin(a));
        ref var p = ref ps.Spawn();
        p.Position     = center + dir * r;
        p.Velocity     = -dir * (r / life);
        p.MaxLife      = p.Life = life;
        p.StartColor   = Add(color) * 0.25f;
        p.EndColor     = new Color(255, 255, 255, 0) * 0.9f;
        p.StartSize    = 6f + 5f * u;
        p.EndSize      = 2f;
        p.Thickness    = 1.2f;
        p.Kind         = ParticleKind.Line;
    }

    // PulseAction detonation burst: bright core flash, fast outward radial air streaks,
    // a crisp secondary ripple ring, and sideways ground dust when cast on the floor.
    public static void PulseRelease(ParticleSystem ps, Vector2 center, Vector2 feet, bool grounded, Color color)
    {
        Flash(ps, center, 44f, Color.Lerp(color, Color.White, 0.5f), 0.12f);
        Shockwave(ps, center, PulseAction.EndRadius * 0.92f, Color.Lerp(color, Color.White, 0.35f),
                  life: 0.24f, thickness: 2.0f);

        const int RadialCount = 16;
        for (int i = 0; i < RadialCount; i++)
        {
            ref var p = ref ps.Spawn();
            float a = i / (float)RadialCount * MathHelper.TwoPi + Rs() * 0.16f;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            float spd = 210f + R() * 140f;
            p.Position     = center + dir * (PulseAction.StartRadius * 0.8f);
            p.Velocity     = dir * spd;
            p.Acceleration = -dir * (spd * 3.2f);
            p.MaxLife      = p.Life = 0.18f + R() * 0.10f;
            p.StartColor   = new Color(255, 255, 255, 0);
            p.EndColor     = Add(color) * 0f;
            p.StartSize    = 9f + R() * 6f;
            p.EndSize      = 2f;
            p.Thickness    = 1.5f;
            p.Kind         = ParticleKind.Line;
        }

        if (grounded)
        {
            // Force wave scours dust outward along the floor in both directions.
            for (int i = 0; i < 10; i++)
            {
                float side = (i & 1) == 0 ? 1f : -1f;
                float spd  = 85f + R() * 120f;
                Cloud(ps, feet + new Vector2(side * (6f + R() * 8f), -2f),
                      new Vector2(side * spd, -8f - R() * 22f),
                      DustColor, 6f + R() * 3f, 0.38f, drag: 3.5f);
            }
        }
    }

    // BurstAction startup: tight compressed air streaks sucked into the detonation point
    // ahead of the player before the directional shove fires. `u` is startup progress 0..1.
    public static void BurstGather(ParticleSystem ps, Vector2 origin, Vector2 aim, Color color,
                                   float u, float charge)
    {
        float life = 0.09f;
        float r    = MathHelper.Lerp(28f, 12f, u) * MathHelper.Lerp(1f, 1.25f, charge) + Rs() * 4f;
        float baseA = MathF.Atan2(aim.Y, aim.X);
        float a    = baseA + Rs() * 1.45f;
        var   dir  = new Vector2(MathF.Cos(a), MathF.Sin(a));
        ref var p = ref ps.Spawn();
        p.Position     = origin + dir * r;
        p.Velocity     = -dir * (r / life);
        p.MaxLife      = p.Life = life;
        p.StartColor   = Add(color) * 0.30f;
        p.EndColor     = new Color(255, 255, 255, 0) * 0.95f;
        p.StartSize    = 5f + 4f * u;
        p.EndSize      = 1.8f;
        p.Thickness    = 1.2f;
        p.Kind         = ParticleKind.Line;
    }

    // BurstAction detonation: bright point-blank flash, high-velocity directional fan of
    // air/force streaks along `aim`, and ground dust scoured forward when grounded.
    public static void BurstRelease(ParticleSystem ps, Vector2 origin, Vector2 aim, Vector2 feet,
                                    bool grounded, Color color, float charge)
    {
        float scale = BurstAction.VisualReachScale(charge);
        Flash(ps, origin, 38f * scale, Color.Lerp(color, Color.White, 0.55f), 0.10f);

        int count = 12 + (int)(5 * charge);
        float baseA = MathF.Atan2(aim.Y, aim.X);
        float spread = BurstAction.FanHalfAngle * 1.55f;
        for (int i = 0; i < count; i++)
        {
            ref var p = ref ps.Spawn();
            float frac = count > 1 ? (2f * i / (count - 1) - 1f) : 0f;
            float a = baseA + frac * spread + Rs() * 0.12f;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            float spd = (240f + R() * 165f) * scale;
            p.Position     = origin + dir * (4f + R() * 6f);
            p.Velocity     = dir * spd;
            p.Acceleration = -dir * (spd * 4.2f);
            p.MaxLife      = p.Life = 0.14f + R() * 0.08f;
            p.StartColor   = new Color(255, 255, 255, 0);
            p.EndColor     = Add(color) * 0f;
            p.StartSize    = (8f + R() * 6f) * MathHelper.Lerp(1f, 1.2f, charge);
            p.EndSize      = 2f;
            p.Thickness    = 1.5f;
            p.Kind         = ParticleKind.Line;
        }

        if (grounded)
        {
            // Shove blasts dust along the floor in the aim direction (or both sides if aimed vertically).
            float horiz = MathF.Abs(aim.X) > 0.25f ? MathF.Sign(aim.X) : 0f;
            int clouds = 7 + (int)(3 * charge);
            for (int i = 0; i < clouds; i++)
            {
                float side = horiz != 0f ? horiz : ((i & 1) == 0 ? 1f : -1f);
                float spd  = (95f + R() * 130f) * scale;
                Cloud(ps, feet + new Vector2(side * (4f + R() * 10f), -2f),
                      new Vector2(side * spd, -10f - R() * 24f),
                      DustColor, 5.5f + R() * 3f, 0.34f, drag: 3.8f);
            }
        }
    }

    // Premultiplied color with alpha 0: drawn through the AlphaBlend batch it adds light.
    private static Color Add(Color c) => new(c.R, c.G, c.B, (byte)0);
    private static float R()  => (float)_rng.NextDouble();
    private static float Rs() => (float)_rng.NextDouble() * 2f - 1f;

    private static Vector2 Rotate(Vector2 v, float radians)
    {
        float c = MathF.Cos(radians), s = MathF.Sin(radians);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }
}
