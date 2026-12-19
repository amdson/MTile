using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Per-body fluid overlap summary computed against actual cell surface heights
// (Fluid.SurfaceTopY) so partial submersion and shallow streams behave smoothly instead
// of snapping at tile boundaries.
public readonly struct FluidSample
{
    public readonly float   Submersion;     // [0..1] fraction of body AABB below fluid surfaces (water + lava)
    public readonly float   LavaSubmersion; // [0..1] fraction of body AABB specifically below lava surfaces
    public readonly Vector2 Flow;           // area-weighted average flow direction (len <= 1)
    public readonly float   SurfaceY;       // highest fluid surface Y overlapping the body (NaN if none)
    public readonly bool    HeadSubmerged;  // top quarter of the body is under fluid
    public readonly bool    FeetSubmerged;  // bottom quarter of the body is under fluid

    public bool InWater => Submersion > 0f;
    public bool InLava  => LavaSubmersion > 0f;

    public FluidSample(float submersion, Vector2 flow, float surfaceY,
                       bool headSubmerged, bool feetSubmerged,
                       float lavaSubmersion = 0f)
    {
        Submersion     = submersion;
        LavaSubmersion = lavaSubmersion;
        Flow           = flow;
        SurfaceY       = surfaceY;
        HeadSubmerged  = headSubmerged;
        FeetSubmerged  = feetSubmerged;
    }
}

// Minecraft-analogue water physics:
//   - continuous area-weighted submersion against actual surface heights;
//   - buoyancy: characters hover at neutral buoyancy (folded into PlayerCharacter's
//     gravityScale, MovementConfig.WaterBuoyancy), other dynamic bodies sink gently
//     (WaterObjectBuoyancy < 1);
//   - viscous + quadratic drag plus high-speed entry cushioning so plunging into even
//     1-tile-deep water breaks a fall before crush damage can trigger;
//   - directional flow currents (horizontal along streams, downward in waterfalls).
public static class FluidForces
{
    // Projectile drag/current scaling (like Minecraft arrows slowing in water without floating).
    public const float ProjectileLinearDrag    = 1.6f;
    public const float ProjectileQuadraticDrag = 0.008f;
    public const float ProjectileCurrentScale  = 0.35f;

    // High-speed plunge cushioning: downward speed above EntryCushionSpeed is braked hard
    // on entry (and on a 1-step lookahead so a fast fall can never skip a 1-tile puddle).
    public const float EntryCushionSpeed = 120f;
    public const float EntryCushionCap   = 160f;

    public static FluidSample Sample(PhysicsBody body, ChunkMap chunks)
    {
        if (chunks == null) return default;
        var bounds = body.Bounds;
        float bw = bounds.Width;
        float bh = bounds.Height;
        float bodyArea = bw * bh;
        if (bodyArea <= 1e-4f) return default;

        const int T = Chunk.TileSize;
        int x0 = (int)MathF.Floor(bounds.Left / T);
        int x1 = (int)MathF.Floor((bounds.Right - 1e-4f) / T);
        int y0 = (int)MathF.Floor(bounds.Top / T);
        int y1 = (int)MathF.Floor((bounds.Bottom - 1e-4f) / T);

        float headY = bounds.Top + bh * 0.25f;
        float feetY = bounds.Bottom - bh * 0.25f;

        float subArea = 0f;
        float lavaArea = 0f;
        float topY = float.PositiveInfinity;
        Vector2 flowSum = Vector2.Zero;
        bool headSub = false, feetSub = false;

        for (int gx = x0; gx <= x1; gx++)
        {
            float ix0 = MathF.Max(bounds.Left, gx * T);
            float ix1 = MathF.Min(bounds.Right, (gx + 1) * T);
            float iw = ix1 - ix0;
            if (iw <= 0f) continue;

            for (int gy = y0; gy <= y1; gy++)
            {
                byte f = chunks.GetCellFluid(gx, gy);
                if (f == Fluid.None) continue;
                float waterTop = Fluid.SurfaceTopY(chunks, gx, gy);
                float waterBot = (gy + 1) * T;
                float iy0 = MathF.Max(bounds.Top, waterTop);
                float iy1 = MathF.Min(bounds.Bottom, waterBot);
                float ih = iy1 - iy0;
                if (ih <= 0f) continue;

                float area = iw * ih;
                subArea += area;
                if (Fluid.IsLava(f)) lavaArea += area;
                if (waterTop < topY) topY = waterTop;
                flowSum += Fluid.GetFlow(chunks, gx, gy) * area;

                if (headY >= waterTop && headY <= waterBot) headSub = true;
                if (feetY >= waterTop && feetY <= waterBot) feetSub = true;
            }
        }

        if (subArea <= 0f) return default;
        return new FluidSample(
            Math.Clamp(subArea / bodyArea, 0f, 1f),
            flowSum / subArea,
            topY,
            headSub,
            feetSub,
            Math.Clamp(lavaArea / bodyArea, 0f, 1f));
    }

    public static void Apply(List<PhysicsBody> bodies, ChunkMap chunks, float dt, Vector2 gravity)
    {
        if (chunks == null || dt <= 0f) return;
        var cfg = MovementConfig.Current;

        foreach (var b in bodies)
        {
            if (b.Frozen || b.FluidResponse == FluidResponse.None) continue;
            if (b.IgnoreTiles && b.FluidResponse == FluidResponse.Standard) continue;

            var s = Sample(b, chunks);

            // High-speed plunge lookahead: if a fast-falling body will cross into a fluid
            // cell during this swept step, brake its downward velocity before StepSwept so
            // even a 1-tile puddle breaks the fall instead of letting it tunnel to the bed.
            if (!s.InWater)
            {
                if (b.FluidResponse is FluidResponse.Character or FluidResponse.Standard
                    && b.Velocity.Y > EntryCushionSpeed)
                {
                    float startBottom = b.Bounds.Bottom;
                    float nextBottom  = startBottom + b.Velocity.Y * dt;
                    float step        = Chunk.TileSize * 0.5f;
                    bool hitsFluid    = false;
                    for (float y = startBottom + step; y < nextBottom; y += step)
                    {
                        if (chunks.HasFluidAt(b.Position.X, y)) { hitsFluid = true; break; }
                    }
                    if (hitsFluid || chunks.HasFluidAt(b.Position.X, nextBottom))
                        b.Velocity.Y = MathF.Min(b.Velocity.Y, EntryCushionCap);
                }
                continue;
            }

            bool isProj = b.FluidResponse == FluidResponse.Projectile;

            // Buoyancy for non-player dynamic bodies (Character folds buoyancy into
            // PlayerCharacter's pre-movement gravityScale so StandingState's gravity hold
            // and the corrector never fight buoyancy).
            if (b.FluidResponse == FluidResponse.Standard)
                b.AppliedForce -= gravity * (cfg.WaterObjectBuoyancy * s.Submersion);

            // Directional water current (streams push sideways, waterfalls push down).
            if (s.Flow != Vector2.Zero)
            {
                float cScale = isProj ? ProjectileCurrentScale : 1f;
                b.AppliedForce += s.Flow * (cfg.WaterCurrentAccel * s.Submersion * cScale);
            }

            // Viscous + quadratic drag (semi-implicit, direction-exact, never reverses).
            float linDrag  = (isProj ? ProjectileLinearDrag    : cfg.WaterLinearDrag)    * s.Submersion;
            float quadDrag = (isProj ? ProjectileQuadraticDrag : cfg.WaterQuadraticDrag) * s.Submersion;
            float speed = b.Velocity.Length();
            float denom = 1f + (linDrag + quadDrag * speed) * dt;
            b.Velocity /= denom;

            // Fall cushioning inside water: scrub excess plunge speed rapidly so landing on
            // a shallow pool bed never bills crush damage. Also cap immediately if this step
            // would exit the bottom of a shallow puddle (e.g. barely-entered 1-tile pool).
            if (!isProj && b.Velocity.Y > EntryCushionSpeed)
            {
                float excess = b.Velocity.Y - EntryCushionSpeed;
                b.Velocity.Y = EntryCushionSpeed + excess * MathF.Max(0f, 1f - 18f * s.Submersion * dt);
                if (s.Submersion >= 0.25f || !chunks.HasFluidAt(b.Position.X, b.Bounds.Bottom + b.Velocity.Y * dt))
                    b.Velocity.Y = MathF.Min(b.Velocity.Y, EntryCushionCap);
            }
        }
    }
}
