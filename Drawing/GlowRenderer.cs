using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// The bright head shape of a glow trail.
public enum GlowCore { Triangle, Sphere }

// A glowing-shape effect: a bright core surrounded by a soft radial aura, leaving a glow
// trail under motion. Built entirely on PrimitiveBatch + additive blending (vertex-colored
// triangle fans for the aura discs, a filled triangle for the core) — no render targets, no
// custom shaders, fully portable. Render-only.
//
// Like PrimitiveBatch/metaballs it issues DrawUserPrimitives, so it must run OUTSIDE any
// SpriteBatch.Begin/End block (its own world-space pass).
public sealed class GlowRenderer
{
    private readonly PrimitiveBatch _prims;
    private readonly List<Vector2>  _ribbonPts = new(256);   // reused ribbon centerline buffer

    public GlowRenderer(GraphicsDevice gd) => _prims = new PrimitiveBatch(gd, capacity: 16384);

    // Soft additive radial glow disc: bright center vertex, transparent rim. Additive
    // blending sums overlapping discs into a smooth halo.
    private void GlowDisc(Vector2 center, float radius, Color color, int segments = 20)
    {
        if (radius <= 0.1f) return;
        Color rim = color * 0f;                       // same hue, alpha 0
        float step = MathHelper.TwoPi / segments;
        Vector2 prev = center + new Vector2(radius, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float a = i * step;
            var next = center + new Vector2(MathF.Cos(a) * radius, MathF.Sin(a) * radius);
            _prims.Triangle(center, prev, next, color, rim, rim);
            prev = next;
        }
    }

    // Filled triangle of "radius" `size`, pointing along `dir` (unit). Flat color.
    private void CoreTriangle(Vector2 center, Vector2 dir, float size, Color color)
    {
        var perp = new Vector2(-dir.Y, dir.X);
        Vector2 tip  = center + dir * size;
        Vector2 baseL = center - dir * (size * 0.6f) + perp * (size * 0.7f);
        Vector2 baseR = center - dir * (size * 0.6f) - perp * (size * 0.7f);
        _prims.Triangle(tip, baseL, baseR, color);
    }

    // Glowing sphere core: a bright radial blob with a hotter center (two stacked discs),
    // reading as a small glowing ball rather than a flat disc.
    private void CoreSphere(Vector2 center, float size, Color color)
    {
        GlowDisc(center, size, color);
        GlowDisc(center, size * 0.5f, color);   // double-up the center for a hot core
    }

    // Render `trail` as a glowing RIBBON that follows the motion path: a soft strip
    // centered on the trail's spline, bright along its mid-line and fading to transparent
    // at both edges, tapering in width + brightness toward the tail, with a rounded cap on
    // the fat head (the blade's current position). Reads as a clean slash/stab streak —
    // the in-game port of the FxLab spline-swoosh. `headWidth` is the ribbon width at the
    // head (world px); `intensity` scales brightness. `cam` is the world→screen matrix.
    public void DrawTrailRibbon(Matrix cam, Trail trail, Color glowColor,
                                float headWidth, float intensity = 0.8f,
                                int subdivisions = 6, float widthTaper = 0.85f, float alphaTaper = 1.1f)
    {
        if (trail == null || trail.Count < 2) return;

        // Centerline: Catmull-Rom through the trail samples (newest = head → oldest = tail),
        // sampled to a smooth polyline. Endpoints clamp their phantom neighbors so the curve
        // passes through the first/last sample instead of spiraling off.
        _ribbonPts.Clear();
        int cp = trail.Count;
        for (int s = 0; s < cp - 1; s++)
        {
            Vector2 p0 = trail.PositionFromNewest(Math.Max(s - 1, 0));
            Vector2 p1 = trail.PositionFromNewest(s);
            Vector2 p2 = trail.PositionFromNewest(s + 1);
            Vector2 p3 = trail.PositionFromNewest(Math.Min(s + 2, cp - 1));
            for (int k = 0; k < subdivisions; k++)
                _ribbonPts.Add(CatmullRom(p0, p1, p2, p3, k / (float)subdivisions));
        }
        _ribbonPts.Add(trail.PositionFromNewest(cp - 1));

        _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.Additive);
        SplineRibbon(_ribbonPts, headWidth, glowColor, intensity, widthTaper, alphaTaper);
        _prims.End();
    }

    // Skin a glowing ribbon along an arbitrary centerline polyline `pts` (head = pts[0]).
    // Two soft falloffs make it read as light, not a solid strip:
    //   • across the width — bright mid-line, alpha 0 at both rims,
    //   • along the length — alpha (and width, via `narrow`) tapering head → tail.
    // The head gets a rounded half-disc cap bulging in the direction of travel.
    private void SplineRibbon(List<Vector2> pts, float thick, Color hue, float alpha,
                              float narrow, float alphaTaper)
    {
        int n = pts.Count;
        if (n < 2) return;
        Color rim = hue * 0f;                                 // same hue, alpha 0

        Vector2 pIn = default, pMid = default, pOut = default;
        Color   pCol = default;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)(n - 1);                     // 0 = head, 1 = tail
            // Path tangent from neighbors → normal is the ribbon's width direction.
            Vector2 fwd = pts[Math.Min(i + 1, n - 1)] - pts[Math.Max(i - 1, 0)];
            if (fwd.LengthSquared() < 1e-6f) fwd = new Vector2(1f, 0f);
            fwd.Normalize();
            var nrm = new Vector2(-fwd.Y, fwd.X);

            float w   = thick * 0.5f * (1f - narrow * t);
            float aA  = MathF.Pow(1f - t, alphaTaper);        // 1 at head → 0 at tail
            Color col = hue * (alpha * aA);
            Vector2 mid = pts[i], vIn = mid - nrm * w, vOut = mid + nrm * w;
            if (i > 0)
            {
                _prims.Quad(pIn, vIn, mid, pMid, rim, rim, col, pCol);   // rim → mid-line
                _prims.Quad(pMid, mid, vOut, pOut, pCol, col, rim, rim); // mid-line → rim
            }
            pIn = vIn; pMid = mid; pOut = vOut; pCol = col;
        }

        // Rounded cap at the head: half-disc of radius thick/2 on the head cross-section,
        // bulging in the direction of travel (−tangent at the head).
        Vector2 h0 = pts[0], fwd0 = pts[1] - pts[0];
        if (fwd0.LengthSquared() < 1e-6f) fwd0 = new Vector2(1f, 0f);
        fwd0.Normalize();
        var   nrm0 = new Vector2(-fwd0.Y, fwd0.X);            // cap diameter axis
        var   outward = -fwd0;                                // bulge ahead of the head
        float cr = thick * 0.5f;
        Color capCol = hue * alpha;
        const int cseg = 14;
        Vector2 pr = default;
        for (int i = 0; i <= cseg; i++)
        {
            float phi = MathF.PI * i / cseg;
            var   dir = nrm0 * MathF.Cos(phi) + outward * MathF.Sin(phi);
            Vector2 rimP = h0 + dir * cr;
            if (i > 0) _prims.Triangle(h0, pr, rimP, capCol, rim, rim);
            pr = rimP;
        }
    }

    private static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (2f * p1
                       + (-p0 + p2) * t
                       + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                       + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    // A stationary glowing orb — soft aura, whitened inner halo, hot sphere core — with a
    // thin ring at the aura rim so the glow reads as a deliberate CIRCLE, not just bloom.
    // Used by PulseAction / BurstAction startup compression and detonation core flashes;
    // stab charge uses the crisp inked hand glint (DrawChargeGlint) below.
    public void DrawChargeOrb(Matrix cam, Vector2 center, float auraRadius, float coreSize,
                              Color color, float intensity)
    {
        if (auraRadius <= 0.1f || intensity <= 0f) return;
        _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.Additive);
        GlowDisc(center, auraRadius, color * (0.5f * intensity));
        GlowDisc(center, auraRadius * 0.45f, Color.Lerp(color, Color.White, 0.3f) * intensity);
        CoreSphere(center, coreSize, Color.Lerp(color, Color.White, 0.45f) * intensity);
        // Rim ring: a chain of small discs along the aura's edge — additive dabs blend
        // into a soft circle outline that tracks the growing radius.
        const int ringSegs = 24;
        float dabR = MathF.Max(1.5f, auraRadius * 0.12f);
        Color ringCol = color * (0.35f * intensity);
        for (int i = 0; i < ringSegs; i++)
        {
            float a = MathHelper.TwoPi * i / ringSegs;
            GlowDisc(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * auraRadius,
                     dabR, ringCol, segments: 8);
        }
        _prims.End();
    }

    // Two-triangle filled diamond oriented along `axis` (unit) with half-length `halfLen`
    // along `axis` and half-width `halfWid` perpendicular to it.
    private void FilledDiamond(Vector2 center, Vector2 axis, float halfLen, float halfWid, Color color)
    {
        if (halfLen <= 0.01f || halfWid <= 0.01f) return;
        var perp = new Vector2(-axis.Y, axis.X);
        Vector2 p0 = center + axis * halfLen;
        Vector2 p1 = center + perp * halfWid;
        Vector2 p2 = center - axis * halfLen;
        Vector2 p3 = center - perp * halfWid;
        _prims.Triangle(p0, p1, p2, color);
        _prims.Triangle(p0, p2, p3, color);
    }

    // Ink-edged diamond: outer diamond in `inkColor`, then an inset inner fill in `fillColor`
    // leaving a crisp `inkEdge` world-unit border around the contour.
    private void InkedDiamond(Vector2 center, Vector2 axis, float halfLen, float halfWid,
                              Color inkColor, Color fillColor, float inkEdge = 0.45f)
    {
        FilledDiamond(center, axis, halfLen, halfWid, inkColor);
        float insetLen = MathF.Min(inkEdge, halfLen * 0.45f);
        float insetWid = MathF.Min(inkEdge, halfWid * 0.50f);
        FilledDiamond(center, axis, halfLen - insetLen, halfWid - insetWid, fillColor);
    }

    // Concave four-point glint star aligned to the cardinal axes (8 triangles fanning from
    // center so there are no overlapping internal seams), drawn with an outer warm-ink edge
    // and an inset bright core.
    private void FilledFourPointGlint(Vector2 center, float halfX, float halfY, float waist, Color color)
    {
        if (halfX <= 0.05f || halfY <= 0.05f || waist <= 0.02f) return;
        Vector2 t  = center + new Vector2(0f, -halfY);
        Vector2 b  = center + new Vector2(0f,  halfY);
        Vector2 r  = center + new Vector2( halfX, 0f);
        Vector2 l  = center + new Vector2(-halfX, 0f);
        Vector2 ne = center + new Vector2( waist, -waist);
        Vector2 se = center + new Vector2( waist,  waist);
        Vector2 sw = center + new Vector2(-waist,  waist);
        Vector2 nw = center + new Vector2(-waist, -waist);
        _prims.Triangle(center, t,  ne, color);
        _prims.Triangle(center, ne, r,  color);
        _prims.Triangle(center, r,  se, color);
        _prims.Triangle(center, se, b,  color);
        _prims.Triangle(center, b,  sw, color);
        _prims.Triangle(center, sw, l,  color);
        _prims.Triangle(center, l,  nw, color);
        _prims.Triangle(center, nw, t,  color);
    }

    private void InkedFourPointGlint(Vector2 center, float halfX, float halfY, float waist,
                                     Color inkColor, Color fillColor, float inkEdge = 0.45f)
    {
        FilledFourPointGlint(center, halfX, halfY, waist, inkColor);
        // Scale tip inset along each ray to preserve a uniform ~inkEdge perpendicular border.
        float insetY = MathF.Min(halfY * 0.45f, inkEdge * MathF.Sqrt(1f + (halfY / MathF.Max(waist, 0.25f)) * (halfY / MathF.Max(waist, 0.25f))) * 0.45f);
        float insetX = MathF.Min(halfX * 0.45f, inkEdge * MathF.Sqrt(1f + (halfX / MathF.Max(waist, 0.25f)) * (halfX / MathF.Max(waist, 0.25f))) * 0.45f);
        float insetW = MathF.Min(waist * 0.45f, inkEdge * 1.15f);
        FilledFourPointGlint(center, halfX - insetX, halfY - insetY, waist - insetW, fillColor);
    }

    // Three-phase hand charge cue (§2A): soft additive light first, then all solid ink-edged
    // marks batched together in one AlphaBlend pass so dark ink contours read clearly over
    // bright skies and backdrops. Portable DesktopGL + KNI (BasicEffect + VertexPositionColor).
    public void DrawChargeGlint(Matrix cam, Vector2 center, in ChargeCueState cue)
    {
        if (!cue.Visible) return;

        if (cue.AuraRadius > 0.1f && cue.AuraIntensity > 0f)
        {
            _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.Additive);
            GlowDisc(center, cue.AuraRadius, cue.AuraColor * (0.55f * cue.AuraIntensity));
            GlowDisc(center, cue.AuraRadius * 0.5f,
                     Color.Lerp(cue.AuraColor, Color.White, 0.35f) * (0.65f * cue.AuraIntensity));
            _prims.End();
        }

        _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.AlphaBlend);
        switch (cue.Phase)
        {
            case ChargeCuePhase.Building:
                for (int i = 0; i < cue.MarkCount; i++)
                {
                    float angle = cue.MarkAngleOffset + i * MathHelper.PiOver2;
                    var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                    Vector2 markCenter = center + dir * cue.MarkRadius;
                    InkedDiamond(markCenter, dir, cue.MarkHalfLength, cue.MarkHalfWidth,
                                 cue.InkColor, cue.OuterColor, inkEdge: 0.4f);
                }
                InkedDiamond(center, Vector2.UnitY, cue.CenterHalfHeight, cue.CenterHalfWidth,
                             cue.InkColor, cue.CenterColor, inkEdge: 0.45f);
                break;

            case ChargeCuePhase.Perfect:
                InkedFourPointGlint(center, cue.GlintHalfX, cue.GlintHalfY, cue.GlintWaist,
                                    cue.InkColor, cue.CenterColor, inkEdge: 0.45f);
                break;

            case ChargeCuePhase.Overheld:
                InkedDiamond(center, Vector2.UnitY, cue.CenterHalfHeight, cue.CenterHalfWidth,
                             cue.InkColor, cue.CenterColor, inkEdge: 0.45f);
                break;
        }
        _prims.End();
    }

    // Expanding luminous wave-of-force ring for PulseAction: a soft additive halo band
    // with a sharp bright leading ridge at `radius` and a wider fading wake trailing
    // inward across `thickness`, plus a subtle outer bloom edge. Pure vertex-colored
    // quads — no shaders or textures, portable to Web/KNI.
    public void DrawPulseWaveRing(Matrix cam, Vector2 center, float radius, float thickness,
                                  Color color, float intensity, int segments = 36)
    {
        if (radius <= 1f || thickness <= 0.5f || intensity <= 0.01f) return;
        float rOuter = radius + thickness * 0.28f;
        float rCrest = radius;
        float rInner = MathF.Max(0.5f, radius - thickness);

        Color rim   = color * 0f;
        Color crest = Color.Lerp(color, Color.White, 0.45f) * (0.78f * intensity);
        Color wake  = color * (0.28f * intensity);

        _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.Additive);
        float step = MathHelper.TwoPi / segments;
        for (int i = 0; i < segments; i++)
        {
            float a0 = i * step;
            float a1 = (i + 1) * step;
            var d0 = new Vector2(MathF.Cos(a0), MathF.Sin(a0));
            var d1 = new Vector2(MathF.Cos(a1), MathF.Sin(a1));

            Vector2 in0  = center + d0 * rInner;
            Vector2 in1  = center + d1 * rInner;
            Vector2 mid0 = center + d0 * MathHelper.Lerp(rInner, rCrest, 0.55f);
            Vector2 mid1 = center + d1 * MathHelper.Lerp(rInner, rCrest, 0.55f);
            Vector2 cr0  = center + d0 * rCrest;
            Vector2 cr1  = center + d1 * rCrest;
            Vector2 out0 = center + d0 * rOuter;
            Vector2 out1 = center + d1 * rOuter;

            // Inner fade -> trailing wake -> bright leading ridge -> outer soft bloom
            _prims.Quad(in0,  mid0, mid1, in1,  rim,   wake,  wake,  rim);
            _prims.Quad(mid0, cr0,  cr1,  mid1, wake,  crest, crest, wake);
            _prims.Quad(cr0,  out0, out1, cr1,  crest, rim,   rim,   crest);
        }
        _prims.End();
    }

    // Expanding directional shockwave arc for BurstAction: a tapered additive halo band
    // across [centerAngle - halfAngle, centerAngle + halfAngle] with a bright leading
    // ridge at `radius` and fading wake behind it, tapering smoothly to zero at both tips.
    public void DrawBurstWaveArc(Matrix cam, Vector2 center, float radius, float centerAngle,
                                 float halfAngle, float thickness, Color color, float intensity,
                                 int segments = 18)
    {
        if (radius <= 1f || thickness <= 0.5f || halfAngle <= 0.01f || intensity <= 0.01f) return;
        Color rim = color * 0f;

        _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.Additive);
        for (int i = 0; i < segments; i++)
        {
            float f0 = i / (float)segments;
            float f1 = (i + 1) / (float)segments;
            float a0 = centerAngle + (f0 * 2f - 1f) * halfAngle;
            float a1 = centerAngle + (f1 * 2f - 1f) * halfAngle;

            float t0 = MathF.Sin(f0 * MathF.PI);
            float t1 = MathF.Sin(f1 * MathF.PI);
            float th0 = thickness * (0.35f + 0.65f * t0);
            float th1 = thickness * (0.35f + 0.65f * t1);

            float rOuter0 = radius + th0 * 0.28f;
            float rOuter1 = radius + th1 * 0.28f;
            float rInner0 = MathF.Max(0.5f, radius - th0);
            float rInner1 = MathF.Max(0.5f, radius - th1);

            var d0 = new Vector2(MathF.Cos(a0), MathF.Sin(a0));
            var d1 = new Vector2(MathF.Cos(a1), MathF.Sin(a1));

            Vector2 in0  = center + d0 * rInner0;
            Vector2 in1  = center + d1 * rInner1;
            Vector2 mid0 = center + d0 * MathHelper.Lerp(rInner0, radius, 0.55f);
            Vector2 mid1 = center + d1 * MathHelper.Lerp(rInner1, radius, 0.55f);
            Vector2 cr0  = center + d0 * radius;
            Vector2 cr1  = center + d1 * radius;
            Vector2 out0 = center + d0 * rOuter0;
            Vector2 out1 = center + d1 * rOuter1;

            Color crest0 = Color.Lerp(color, Color.White, 0.45f) * (0.82f * intensity * t0);
            Color crest1 = Color.Lerp(color, Color.White, 0.45f) * (0.82f * intensity * t1);
            Color wake0  = color * (0.30f * intensity * t0);
            Color wake1  = color * (0.30f * intensity * t1);

            _prims.Quad(in0,  mid0, mid1, in1,  rim,    wake0,  wake1,  rim);
            _prims.Quad(mid0, cr0,  cr1,  mid1, wake0,  crest0, crest1, wake1);
            _prims.Quad(cr0,  out0, out1, cr1,  crest0, rim,    rim,    crest1);
        }
        _prims.End();
    }

    // Render a glowing triangle trailing along `trail`: an aura disc at each trail sample
    // (shrinking + fading with age) plus a soft triangle core at the head. `intensity`
    // (0..1) scales the whole effect's brightness — keep it low for a subtle glow.
    // `cam` is the world→screen camera matrix (Camera.GetTransform).
    public void DrawTrailGlow(Matrix cam, Trail trail, Color glowColor,
                              float auraRadius, float coreSize, float intensity = 0.45f,
                              GlowCore core = GlowCore.Triangle)
    {
        if (trail == null || trail.Count < 1) return;

        _prims.Begin(cam, PrimitiveType.TriangleList, BlendState.Additive);

        // Trail aura: oldest → newest so the head draws last. fade² so the streak drops
        // off quickly and reads as a faint wisp rather than a solid tail.
        for (int i = trail.Count - 1; i >= 0; i--)
        {
            float fade = 1f - trail.AgeFractionFromNewest(i);     // 1 at head, 0 at tail
            if (fade <= 0f) continue;
            float r = auraRadius * MathHelper.Lerp(0.25f, 0.85f, fade);
            GlowDisc(trail.PositionFromNewest(i), r, glowColor * (fade * fade * 0.3f * intensity));
        }

        Vector2 head = trail.PositionFromNewest(0);
        Vector2 dir = trail.Count >= 2
            ? trail.PositionFromNewest(0) - trail.PositionFromNewest(1)
            : new Vector2(1f, 0f);
        if (dir.LengthSquared() < 1e-4f) dir = new Vector2(1f, 0f);
        dir.Normalize();

        // Head: a soft aura + a modest, only-slightly-brightened core (no white blowout).
        GlowDisc(head, auraRadius, glowColor * (0.55f * intensity));
        GlowDisc(head, auraRadius * 0.45f, Color.Lerp(glowColor, Color.White, 0.3f) * intensity);
        Color coreColor = Color.Lerp(glowColor, Color.White, 0.45f) * intensity;
        if (core == GlowCore.Sphere) CoreSphere(head, coreSize, coreColor);
        else                         CoreTriangle(head, dir, coreSize, coreColor);

        _prims.End();
    }
}
