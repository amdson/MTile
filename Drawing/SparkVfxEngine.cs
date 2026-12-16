using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

public enum SparkMacroKind : byte
{
    ArcSweep,
    LineThrust,
    PlungeSlam,
    ConeSplash,
    StarBurst,
    ForceWave,
}

public enum SparkRampKind : byte
{
    Steel,
    Ice,
    Parry,
    Heavy,
    Blunt,
    Terrain,
    SweetSpot,
    Armor,
}

public enum SparkPrimitiveKind : byte
{
    Needle, // 2-tri velocity-stretched kite
    Shard,  // 1-tri tumbling scalene chip
    Wisp,   // 3-tri bent ribbon sliver
    Mote,   // 2-tri diamond filler
    Glint,  // 4-tri crisp 4-point cross flash
}

// Parametrizable recipe for one combat VFX effect. World-pixel dimensions match the
// corresponding cel spritesheet in Assets/AnimationEffects/vfx.json so macros drop in
// at identical pivot, orientation, and reach.
public readonly struct SparkMacroRecipe
{
    public readonly SparkMacroKind Kind;
    public readonly SparkRampKind Ramp;
    public readonly float DefaultSeconds;

    // Geometry (in local sheet space, pivot at origin, +X forward).
    public readonly float OffsetX, OffsetY;
    public readonly float RadiusX, RadiusY;     // ArcSweep radii, or PlungeSlam (bottomRadius, height)
    public readonly float Thickness;            // ArcSweep band, LineThrust width, PlungeSlam twinSpread
    public readonly float AngleStartDeg;        // ArcSweep start, LineThrust/ConeSplash dir
    public readonly float AngleEndDeg;          // ArcSweep end, ConeSplash spread, LineThrust cone
    public readonly float AsymDeg;              // ConeSplash primary jet bias
    public readonly float SweepFrac;            // Emergence window fraction of duration (front-loaded burst)
    public readonly float Outward;              // ArcSweep outward kick
    public readonly float Speed;                // World px/sec initial particle speed
    public readonly float Drag;                 // Per-60fps-tick exponential velocity damping
    public readonly float Gravity;              // World px/sec^2 (+Y down)
    public readonly float ParticleSize;         // Base world-pixel particle radius
    public readonly float Chunky;               // 0 = sharp needles, 1 = chunky tumbling shards
    public readonly int   Count;                // Main emitted particle count
    public readonly int   SecondaryCount;       // Tip burst (LineThrust) or back chips (ConeSplash)
    public readonly int   Glints;               // Cross-glint flashes
    public readonly int   Rays;                 // StarBurst ray count (if RayAnglesDeg is null)
    public readonly float[] RayAnglesDeg;       // Optional explicit StarBurst ray directions
    public readonly float? PlumeDirDeg;         // Optional StarBurst directional deflection plume
    public readonly float ImpactFrameSeconds;   // 0 = none; ~0.025-0.035s dark ink impact core
    public readonly float ImpactFrameRadius;    // World-px radius of dark impact core at scale 1
    public readonly bool  ImpactFrameDirectional; // Add directional dark backing lance along +X
    public readonly int   ImpactFrameRays;      // Ink starburst spike count (4..8)

    public SparkMacroRecipe(
        SparkMacroKind kind,
        SparkRampKind ramp,
        float defaultSeconds,
        float offsetX = 0f,
        float offsetY = 0f,
        float radiusX = 32f,
        float radiusY = 32f,
        float thickness = 7f,
        float angleStartDeg = 0f,
        float angleEndDeg = 0f,
        float asymDeg = 0f,
        float sweepFrac = 0.22f,
        float outward = 0.35f,
        float speed = 175f,
        float drag = 0.85f,
        float gravity = 0f,
        float particleSize = 3.2f,
        float chunky = 0f,
        int count = 75,
        int secondaryCount = 0,
        int glints = 2,
        int rays = 5,
        float[] rayAnglesDeg = null,
        float? plumeDirDeg = null,
        float impactFrameSeconds = 0f,
        float impactFrameRadius = 16f,
        bool impactFrameDirectional = false,
        int impactFrameRays = 6)
    {
        Kind = kind;
        Ramp = ramp;
        DefaultSeconds = defaultSeconds;
        OffsetX = offsetX;
        OffsetY = offsetY;
        RadiusX = radiusX;
        RadiusY = radiusY;
        Thickness = thickness;
        AngleStartDeg = angleStartDeg;
        AngleEndDeg = angleEndDeg;
        AsymDeg = asymDeg;
        SweepFrac = sweepFrac;
        Outward = outward;
        Speed = speed;
        Drag = drag;
        Gravity = gravity;
        ParticleSize = particleSize;
        Chunky = chunky;
        Count = count;
        SecondaryCount = secondaryCount;
        Glints = glints;
        Rays = rays;
        RayAnglesDeg = rayAnglesDeg;
        PlumeDirDeg = plumeDirDeg;
        ImpactFrameSeconds = impactFrameSeconds;
        ImpactFrameRadius = impactFrameRadius;
        ImpactFrameDirectional = impactFrameDirectional;
        ImpactFrameRays = impactFrameRays;
    }
}

// Flat-triangle spark VFX engine driven by 5 parametrizable macros.
// Render-only and completely headless-testable: Update/Spawn/DriveTracked use no GPU
// state; Draw submits raw vertex-colored triangles via PrimitiveBatch (zero textures).
public sealed class SparkVfxEngine
{
    public const int DefaultCapacity = 2048;

    private struct SparkParticle
    {
        public Vector2 Pos, Vel;
        public float Age, Life, Size, Angle, Spin, Drag, Gravity, Stretch, AgeBias;
        public SparkPrimitiveKind Kind;
        public SparkRampKind Ramp;
        public Color Tint;
        public int Seed;
    }

    private struct OneShotEmitter
    {
        public SparkMacroRecipe Recipe;
        public Vector2 Origin;
        public float Rotation, MirrorY, Scale, Age, Duration;
        public Color Tint;
        public int Seed;
        public bool BurstFired;
    }

    private struct TrackedEmitter
    {
        public string Name;
        public SparkMacroRecipe Recipe;
        public Vector2 LastPos;
        public float LastProgress;
        public int LastSeenFrame;
        public int Seed;
    }

    public static readonly Color ImpactInkColor = new(20, 16, 24, 255); // #141018 inked charcoal

    private struct ImpactCoreFlash
    {
        public Vector2 Origin;
        public float Rotation, Scale, Age, Life, Radius;
        public int Rays, Seed;
        public bool Directional, MirrorX;
    }

    private struct ForceWaveShell
    {
        public Vector2 Origin;
        public float Rotation, HalfAngleRad;
        public float StartRadius, EndRadius, Thickness, Scale;
        public float Progress, Age, Life;
        public SparkRampKind Ramp;
        public Color Tint;
        public int Seed;
        public bool Tracked, MirrorX;
        public int LastSeenFrame;
    }

    // Restrained painterly ramps tuned for 3.5x zoom over inked terrain and white clipsheet
    // swing arcs: crisp white/ivory cores tapering into clean silver, ice, gold, and stone
    // (no red/crimson sparks). Explicit caller tints still multiply over the sampled ramp.
    private static readonly Color[][] Ramps =
    {
        // Steel: pure crisp white core -> pale silver -> cool steel edge
        new[] { new Color(255, 255, 255), new Color(234, 240, 248), new Color(196, 212, 228) },
        // Ice: white-cyan core -> pale ice-blue -> clear azure-ice tail
        new[] { new Color(246, 254, 255), new Color(186, 236, 255), new Color(118, 200, 244) },
        // Parry: brilliant white-cyan core -> electric cyan -> pale gold glint
        new[] { new Color(252, 255, 255), new Color(138, 244, 255), new Color(255, 232, 148) },
        // Heavy: crisp white-ivory core -> warm champagne -> antique gold tail
        new[] { new Color(255, 254, 245), new Color(255, 238, 186), new Color(228, 198, 126) },
        // Blunt: warm bone-white -> parchment -> neutral stone tail
        new[] { new Color(255, 252, 242), new Color(235, 224, 198), new Color(188, 174, 146) },
        // Terrain: bright flint-spark core -> warm sandstone -> stone-dust tail
        new[] { new Color(255, 248, 214), new Color(222, 198, 148), new Color(168, 148, 118) },
        // SweetSpot: blinding white-gold -> bright gold -> rich clean gold tail
        new[] { new Color(255, 255, 244), new Color(255, 236, 144), new Color(242, 206, 92) },
        // Armor: silver-champagne core -> burnished bronze -> weathered iron-bronze
        new[] { new Color(248, 244, 232), new Color(206, 188, 152), new Color(146, 134, 114) },
    };

    // All 17 combat VFX effects mapped onto the 5 parametrizable macros, sized in world
    // pixels to match Assets/AnimationEffects/vfx.json + each action's pivot conventions.
    public static readonly IReadOnlyDictionary<string, SparkMacroRecipe> Recipes =
        new Dictionary<string, SparkMacroRecipe>(StringComparer.OrdinalIgnoreCase)
        {
            // --- Swings (telegraph-driven) ---
            ["slash_crescent"] = new SparkMacroRecipe(
                SparkMacroKind.ArcSweep, SparkRampKind.Steel, defaultSeconds: 0.16f,
                offsetX: -6f, offsetY: 0f, radiusX: 28f, radiusY: 30f, thickness: 6f,
                angleStartDeg: -92f, angleEndDeg: 86f, sweepFrac: 0.24f, outward: 0.35f,
                speed: 135f, drag: 0.85f, particleSize: 3.0f, count: 78, glints: 2),

            ["slash_heavy"] = new SparkMacroRecipe(
                SparkMacroKind.ArcSweep, SparkRampKind.Heavy, defaultSeconds: 0.20f,
                offsetX: -6f, offsetY: 0f, radiusX: 34f, radiusY: 38f, thickness: 9.5f,
                angleStartDeg: -108f, angleEndDeg: 104f, sweepFrac: 0.24f, outward: 0.45f,
                speed: 165f, drag: 0.85f, particleSize: 3.6f, count: 112, glints: 3),

            ["crouch_slash"] = new SparkMacroRecipe(
                SparkMacroKind.ArcSweep, SparkRampKind.Steel, defaultSeconds: 0.16f,
                offsetX: 12f, offsetY: 2f, radiusX: 32f, radiusY: 10.5f, thickness: 5.5f,
                angleStartDeg: -150f, angleEndDeg: 28f, sweepFrac: 0.24f, outward: 0.28f,
                speed: 145f, drag: 0.85f, particleSize: 3.0f, count: 78, glints: 2),

            // ArtForward = 90 in vfx.json -> local +Y is the downward chop direction.
            ["down_air_slash"] = new SparkMacroRecipe(
                SparkMacroKind.ArcSweep, SparkRampKind.Ice, defaultSeconds: 0.18f,
                offsetX: 0f, offsetY: -6f, radiusX: 28f, radiusY: 28f, thickness: 7.5f,
                angleStartDeg: -22f, angleEndDeg: 192f, sweepFrac: 0.24f, outward: 0.40f,
                speed: 145f, drag: 0.85f, particleSize: 3.2f, count: 88, glints: 2),

            // Pivot sits on the impact floor of the hammer box; twin plunge drops from -height to 0.
            ["air_hammer"] = new SparkMacroRecipe(
                SparkMacroKind.PlungeSlam, SparkRampKind.Heavy, defaultSeconds: 0.20f,
                offsetX: 0f, offsetY: 0f, radiusX: 28f, radiusY: 46f, thickness: 9f,
                sweepFrac: 0.25f, speed: 220f, drag: 0.84f, gravity: 110f,
                particleSize: 3.4f, count: 92, glints: 2),

            // Expanding 360° wave of force centred on the caster (PulseAction).
            // RadiusX = StartRadius (14.4 px), RadiusY = outer wave reach (66 px).
            ["pulse_wave"] = new SparkMacroRecipe(
                SparkMacroKind.ForceWave, SparkRampKind.Parry, defaultSeconds: 22f / 60f,
                offsetX: 0f, offsetY: 0f, radiusX: 14.4f, radiusY: 66f, thickness: 8.5f,
                sweepFrac: 0.86f, speed: 190f, drag: 0.86f, gravity: 0f,
                particleSize: 3.3f, count: 112, secondaryCount: 16, glints: 4,
                impactFrameSeconds: 0.030f, impactFrameRadius: 19f,
                impactFrameDirectional: false, impactFrameRays: 8),

            // Directional explosive force-fan shove ahead of the caster (BurstAction).
            // Pivot sits at NearCenter (body + 12*aim); local +X points along AttackDir.
            // RadiusX = near detonation onset (8 px), RadiusY = uncharged outer reach (42 px);
            // AngleEndDeg = fan half-angle (42 deg, covering the 5-box +/-25.2 deg fan).
            ["burst_wave"] = new SparkMacroRecipe(
                SparkMacroKind.ForceWave, SparkRampKind.Heavy, defaultSeconds: 14f / 60f,
                offsetX: 0f, offsetY: 0f, radiusX: 8f, radiusY: 42f, thickness: 9.5f,
                angleStartDeg: 0f, angleEndDeg: 42f, sweepFrac: 0.78f, speed: 245f, drag: 0.83f, gravity: 0f,
                particleSize: 3.4f, count: 92, secondaryCount: 16, glints: 3,
                impactFrameSeconds: 0.028f, impactFrameRadius: 15f,
                impactFrameDirectional: true, impactFrameRays: 6),

            // Attached to knife_tip (hand), fires forward along +X (~54 world px).
            ["stab_streak"] = new SparkMacroRecipe(
                SparkMacroKind.LineThrust, SparkRampKind.Ice, defaultSeconds: 0.18f,
                offsetX: 0f, offsetY: 0f, radiusX: 54f, radiusY: 0f, thickness: 3.8f,
                angleStartDeg: 0f, angleEndDeg: 11f, sweepFrac: 0.20f,
                speed: 220f, drag: 0.84f, particleSize: 3.1f, count: 78, secondaryCount: 24, glints: 2),

            // Anchored at hip LineOrigin, fires along +X to foot sweet spot.
            ["back_kick"] = new SparkMacroRecipe(
                SparkMacroKind.LineThrust, SparkRampKind.Heavy, defaultSeconds: 0.18f,
                offsetX: 2f, offsetY: 0f, radiusX: 48f, radiusY: 0f, thickness: 6.0f,
                angleStartDeg: 0f, angleEndDeg: 19f, sweepFrac: 0.20f,
                speed: 205f, drag: 0.84f, particleSize: 3.4f, count: 68, secondaryCount: 38, glints: 3),

            // --- Impacts / Terrain / Guards / Clashes (one-shot spawns) ---
            // AgainstDirection in vfx.json: local -X sprays along knockback direction.
            ["body_hit"] = new SparkMacroRecipe(
                SparkMacroKind.ConeSplash, SparkRampKind.Steel, defaultSeconds: 0.165f,
                offsetX: 0f, offsetY: 0f, angleStartDeg: 180f, angleEndDeg: 46f, asymDeg: -10f,
                speed: 245f, drag: 0.81f, particleSize: 3.2f, count: 54, secondaryCount: 9, glints: 2),

            ["body_hit_heavy"] = new SparkMacroRecipe(
                SparkMacroKind.LineThrust, SparkRampKind.Heavy, defaultSeconds: 0.215f,
                offsetX: -6f, offsetY: 0f, radiusX: 52f, radiusY: 0f, thickness: 8.0f,
                angleStartDeg: 0f, angleEndDeg: 24f, sweepFrac: 0.16f,
                speed: 255f, drag: 0.83f, particleSize: 3.8f, count: 86, secondaryCount: 44, glints: 3,
                impactFrameSeconds: 0.029f, impactFrameRadius: 16f,
                impactFrameDirectional: true, impactFrameRays: 6),

            // Unmistakable sweet-spot / PerfectCharge / KO climax burst: wide dark-core
            // impact frame under vivid gold-vermilion star rays + directional lance plume.
            ["body_hit_sweet"] = new SparkMacroRecipe(
                SparkMacroKind.StarBurst, SparkRampKind.SweetSpot, defaultSeconds: 0.245f,
                speed: 310f, drag: 0.83f, particleSize: 4.2f, chunky: 0.12f,
                count: 118, secondaryCount: 28, glints: 4,
                rayAnglesDeg: new[] { 0f, 52f, 128f, 180f, 232f, 308f }, plumeDirDeg: 0f,
                impactFrameSeconds: 0.033f, impactFrameRadius: 23f,
                impactFrameDirectional: true, impactFrameRays: 8),

            // Tight metallic/stone glancing spark fan for armored hits: +X points along
            // the incoming strike; chunky bronze/silver-ochre shards glance back (-X).
            ["armor_hit"] = new SparkMacroRecipe(
                SparkMacroKind.ConeSplash, SparkRampKind.Armor, defaultSeconds: 0.135f,
                offsetX: 0f, offsetY: 0f, angleStartDeg: 180f, angleEndDeg: 44f, asymDeg: -12f,
                speed: 210f, drag: 0.80f, gravity: 160f, particleSize: 3.5f, chunky: 0.78f,
                count: 42, secondaryCount: 12, glints: 1),

            // +X points into the surface; sparks kick back out (-X) with slight gravity.
            ["terrain_strike"] = new SparkMacroRecipe(
                SparkMacroKind.ConeSplash, SparkRampKind.Terrain, defaultSeconds: 0.200f,
                offsetX: 0f, offsetY: 0f, angleStartDeg: 180f, angleEndDeg: 64f, asymDeg: -16f,
                speed: 235f, drag: 0.83f, gravity: 180f, particleSize: 3.3f, count: 62, secondaryCount: 5, glints: 1),

            // +X kicks toward attacker.
            ["guard_block"] = new SparkMacroRecipe(
                SparkMacroKind.ConeSplash, SparkRampKind.Ice, defaultSeconds: 0.180f,
                offsetX: 0f, offsetY: 0f, angleStartDeg: 0f, angleEndDeg: 54f, asymDeg: -14f,
                speed: 240f, drag: 0.81f, particleSize: 3.4f, count: 60, secondaryCount: 9, glints: 2),

            // Bright cyan cross-plume at guard face + forward deflection plume (+X).
            ["parry"] = new SparkMacroRecipe(
                SparkMacroKind.StarBurst, SparkRampKind.Parry, defaultSeconds: 0.200f,
                speed: 255f, drag: 0.82f, particleSize: 3.5f, count: 78, glints: 3,
                rayAnglesDeg: new[] { 0f, 90f, 180f, 270f }, plumeDirDeg: 0f,
                impactFrameSeconds: 0.031f, impactFrameRadius: 18f,
                impactFrameDirectional: false, impactFrameRays: 4),

            // Feathered outward puff-burst.
            ["guard_break"] = new SparkMacroRecipe(
                SparkMacroKind.StarBurst, SparkRampKind.Heavy, defaultSeconds: 0.205f,
                speed: 235f, drag: 0.84f, particleSize: 3.7f, chunky: 0.42f,
                count: 88, glints: 2, rays: 9,
                impactFrameSeconds: 0.028f, impactFrameRadius: 17f,
                impactFrameDirectional: false, impactFrameRays: 7),

            // Sharp asymmetric blade clash.
            ["clank_blade"] = new SparkMacroRecipe(
                SparkMacroKind.StarBurst, SparkRampKind.Steel, defaultSeconds: 0.180f,
                speed: 265f, drag: 0.81f, particleSize: 3.3f, chunky: 0f,
                count: 70, glints: 3, rayAnglesDeg: new[] { 25f, 138f, 212f, 310f },
                impactFrameSeconds: 0.025f, impactFrameRadius: 14f,
                impactFrameDirectional: false, impactFrameRays: 4),

            // Chunkier blunt scatter.
            ["clank_blunt"] = new SparkMacroRecipe(
                SparkMacroKind.StarBurst, SparkRampKind.Blunt, defaultSeconds: 0.200f,
                speed: 215f, drag: 0.83f, particleSize: 3.8f, chunky: 0.70f,
                count: 72, glints: 2, rays: 7),
        };

    private readonly SparkParticle[] _pool;
    private int _count;
    private int _ring;
    private readonly List<OneShotEmitter> _emitters = new();
    private readonly List<TrackedEmitter> _tracked = new();
    private readonly List<ImpactCoreFlash> _impactFrames = new();
    private readonly List<ForceWaveShell> _waveShells = new();
    private readonly Random _rng;
    private int _frameCounter;
    private int _seedCounter = 100;

    public int ParticleCount => _count;
    public int ActiveEmitterCount => _emitters.Count + _tracked.Count;
    public int ActiveImpactFrameCount => _impactFrames.Count;
    public int ActiveWaveShellCount => _waveShells.Count;

    public SparkVfxEngine(int capacity = DefaultCapacity, int? seed = null)
    {
        _pool = new SparkParticle[Math.Max(64, capacity)];
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public static bool HasRecipe(string name)
        => !string.IsNullOrEmpty(name) && Recipes.ContainsKey(name);

    public static bool TryGetRecipe(string name, out SparkMacroRecipe recipe)
    {
        if (!string.IsNullOrEmpty(name) && Recipes.TryGetValue(name, out recipe))
            return true;
        recipe = default;
        return false;
    }

    public bool SpawnOneShot(string name, Vector2 origin, float rotation, float mirrorY,
                             float scale, float durationSeconds, Color tint)
    {
        if (!TryGetRecipe(name, out var recipe)) return false;
        float dur = durationSeconds > 0f ? durationSeconds : recipe.DefaultSeconds;
        var em = new OneShotEmitter
        {
            Recipe = recipe,
            Origin = origin,
            Rotation = rotation,
            MirrorY = mirrorY < 0f ? -1f : 1f,
            Scale = Math.Max(0.1f, scale),
            Age = 0f,
            Duration = dur,
            Tint = tint,
            Seed = ++_seedCounter,
            BurstFired = false,
        };
        // Emit the opening frame immediately so frame-0 renders already show the burst pop.
        if (em.Recipe.ImpactFrameSeconds > 0f)
        {
            _impactFrames.Add(new ImpactCoreFlash
            {
                Origin = em.Origin,
                Rotation = em.Rotation,
                Scale = em.Scale,
                Age = 0f,
                Life = em.Recipe.ImpactFrameSeconds,
                Radius = em.Recipe.ImpactFrameRadius,
                Rays = Math.Max(4, em.Recipe.ImpactFrameRays),
                Seed = em.Seed,
                Directional = em.Recipe.ImpactFrameDirectional,
            });
        }
        if (em.Recipe.Kind == SparkMacroKind.ForceWave)
        {
            _waveShells.Add(new ForceWaveShell
            {
                Origin = em.Origin,
                Rotation = em.Rotation,
                HalfAngleRad = em.Recipe.AngleEndDeg > 0f ? MathHelper.ToRadians(em.Recipe.AngleEndDeg) : 0f,
                StartRadius = em.Recipe.RadiusX,
                EndRadius = em.Recipe.RadiusY,
                Thickness = em.Recipe.Thickness,
                Scale = em.Scale,
                Progress = 0.04f,
                Age = 0f,
                Life = dur,
                Ramp = em.Recipe.Ramp,
                Tint = em.Tint,
                Seed = em.Seed,
                Tracked = false,
                MirrorX = false,
                LastSeenFrame = _frameCounter,
            });
        }
        EmitSlice(em.Recipe, em.Origin, em.Rotation, mirrorX: false, mirrorY: em.MirrorY < 0f,
                  em.Scale, dur, em.Tint, 0f, Math.Min(1f, (1f / 60f) / dur), ref em.BurstFired);
        em.Age = 1f / 60f;
        if (em.Age < dur * Math.Max(em.Recipe.SweepFrac, 0.05f) &&
            em.Recipe.Kind is SparkMacroKind.ArcSweep or SparkMacroKind.LineThrust or SparkMacroKind.PlungeSlam or SparkMacroKind.ForceWave)
        {
            _emitters.Add(em);
        }
        return true;
    }

    // Drives a telegraph- or clip-clocked swing effect (progress 0 -> 1). Emits particles
    // along the newly traversed progress slice in live world space; once the swing ends,
    // already-spawned particles naturally drift, cool, and flicker out in Update/Draw.
    public bool DriveTracked(string name, float progress, Vector2 origin, float rotation,
                             bool mirrorX, float scale, float durationSeconds, Color tint)
    {
        if (!TryGetRecipe(name, out var recipe)) return false;
        progress = Math.Clamp(progress, 0f, 1f);
        float dur = durationSeconds > 0f ? durationSeconds : recipe.DefaultSeconds;
        float sc = Math.Max(0.1f, scale);

        int match = -1;
        float bestDistSq = 90f * 90f; // generous movement tolerance for fast dash slashes
        for (int i = 0; i < _tracked.Count; i++)
        {
            var tr = _tracked[i];
            if (!string.Equals(tr.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (_frameCounter - tr.LastSeenFrame > 3) continue;
            if (progress < tr.LastProgress - 0.02f) continue; // restarted swing -> new emitter
            float dSq = Vector2.DistanceSquared(tr.LastPos, origin);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                match = i;
            }
        }

        float prevProgress;
        bool burstFired;
        int seed;
        if (match >= 0)
        {
            var tr = _tracked[match];
            prevProgress = tr.LastProgress;
            burstFired = prevProgress > 0f;
            seed = tr.Seed;
            tr.LastPos = origin;
            tr.LastProgress = progress;
            tr.LastSeenFrame = _frameCounter;
            _tracked[match] = tr;
        }
        else
        {
            prevProgress = 0f;
            burstFired = false;
            seed = ++_seedCounter;
            _tracked.Add(new TrackedEmitter
            {
                Name = name,
                Recipe = recipe,
                LastPos = origin,
                LastProgress = progress,
                LastSeenFrame = _frameCounter,
                Seed = seed,
            });
            if (recipe.ImpactFrameSeconds > 0f)
            {
                _impactFrames.Add(new ImpactCoreFlash
                {
                    Origin = origin,
                    Rotation = rotation,
                    Scale = sc,
                    Age = 0f,
                    Life = recipe.ImpactFrameSeconds,
                    Radius = recipe.ImpactFrameRadius,
                    Rays = Math.Max(4, recipe.ImpactFrameRays),
                    Seed = seed,
                    Directional = recipe.ImpactFrameDirectional,
                    MirrorX = mirrorX,
                });
            }
        }

        if (recipe.Kind == SparkMacroKind.ForceWave)
            UpsertTrackedWaveShell(seed, recipe, origin, rotation, mirrorX, sc, progress, dur, tint);

        // Always cover at least a minimal opening slice on first sight so a swing that
        // begins at progress == 0 still erupts immediately on its first active frame.
        float p1 = Math.Max(progress, prevProgress == 0f ? 0.08f : prevProgress);
        if (p1 > prevProgress)
        {
            EmitSlice(recipe, origin, rotation, mirrorX, mirrorY: false,
                      sc, dur, tint, prevProgress, p1, ref burstFired);
        }
        return true;
    }

    private void UpsertTrackedWaveShell(int seed, in SparkMacroRecipe recipe, Vector2 origin,
                                        float rotation, bool mirrorX, float scale, float progress,
                                        float duration, Color tint)
    {
        var shell = new ForceWaveShell
        {
            Origin = origin,
            Rotation = rotation,
            HalfAngleRad = recipe.AngleEndDeg > 0f ? MathHelper.ToRadians(recipe.AngleEndDeg) : 0f,
            StartRadius = recipe.RadiusX,
            EndRadius = recipe.RadiusY,
            Thickness = recipe.Thickness,
            Scale = scale,
            Progress = progress,
            Age = progress * duration,
            Life = duration,
            Ramp = recipe.Ramp,
            Tint = tint,
            Seed = seed,
            Tracked = true,
            MirrorX = mirrorX,
            LastSeenFrame = _frameCounter,
        };
        for (int i = 0; i < _waveShells.Count; i++)
        {
            if (_waveShells[i].Tracked && _waveShells[i].Seed == seed)
            {
                _waveShells[i] = shell;
                return;
            }
        }
        _waveShells.Add(shell);
    }

    public void Update(float dt)
    {
        _frameCounter++;
        if (dt <= 0f) return;
        dt = Math.Min(dt, 0.05f);

        // Advance any active multi-frame one-shot macro emitters.
        for (int i = _emitters.Count - 1; i >= 0; i--)
        {
            var em = _emitters[i];
            float p0 = em.Age / em.Duration;
            em.Age += dt;
            float p1 = Math.Min(1f, em.Age / em.Duration);
            EmitSlice(em.Recipe, em.Origin, em.Rotation, mirrorX: false, mirrorY: em.MirrorY < 0f,
                      em.Scale, em.Duration, em.Tint, p0, p1, ref em.BurstFired);
            if (p1 >= Math.Max(em.Recipe.SweepFrac, 0.05f) || em.Age >= em.Duration)
                _emitters.RemoveAt(i);
            else
                _emitters[i] = em;
        }

        // Expire idle tracked telegraph emitters.
        for (int i = _tracked.Count - 1; i >= 0; i--)
        {
            if (_frameCounter - _tracked[i].LastSeenFrame > 4)
                _tracked.RemoveAt(i);
        }

        // Advance brief dark-core impact frames (1-2f kuro-koma flashes).
        for (int i = _impactFrames.Count - 1; i >= 0; i--)
        {
            var fl = _impactFrames[i];
            fl.Age += dt;
            if (fl.Age >= fl.Life)
                _impactFrames.RemoveAt(i);
            else
                _impactFrames[i] = fl;
        }

        // Advance expanding force-wave shells (tracked ones expire as soon as Telegraph stops driving them).
        for (int i = _waveShells.Count - 1; i >= 0; i--)
        {
            var ws = _waveShells[i];
            if (ws.Tracked)
            {
                if (_frameCounter - ws.LastSeenFrame > 1)
                    _waveShells.RemoveAt(i);
            }
            else
            {
                ws.Age += dt;
                ws.Progress = Math.Clamp(ws.Age / Math.Max(1e-4f, ws.Life), 0f, 1f);
                if (ws.Age >= ws.Life)
                    _waveShells.RemoveAt(i);
                else
                    _waveShells[i] = ws;
            }
        }

        // Integrate live particles (swap-remove dead slots).
        float tickScale = dt * 60f;
        int n = _count;
        for (int i = 0; i < n; )
        {
            ref var p = ref _pool[i];
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                _pool[i] = _pool[--n];
                continue;
            }
            p.Pos += p.Vel * dt;
            float d = MathF.Pow(p.Drag, tickScale);
            p.Vel.X *= d;
            p.Vel.Y = p.Vel.Y * d + p.Gravity * dt;
            if ((p.Kind == SparkPrimitiveKind.Needle || p.Kind == SparkPrimitiveKind.Wisp) &&
                p.Vel.LengthSquared() > 4f)
            {
                p.Angle = MathF.Atan2(p.Vel.Y, p.Vel.X);
            }
            else
            {
                p.Angle += p.Spin * tickScale;
            }
            i++;
        }
        _count = n;
    }

    public void Clear()
    {
        _count = 0;
        _ring = 0;
        _emitters.Clear();
        _tracked.Clear();
        _impactFrames.Clear();
        _waveShells.Clear();
    }

    public void Draw(PrimitiveBatch batch, Matrix camera)
    {
        if (_count == 0 && _impactFrames.Count == 0 && _waveShells.Count == 0) return;
        batch.Begin(camera, PrimitiveType.TriangleList, BlendState.AlphaBlend);
        EmitAllTriangles((a, b, c, col) => batch.Triangle(a, b, c, col));
        batch.End();
    }

    // Headless triangle submission (used by both Draw and unit tests).
    public void EmitAllTriangles(Action<Vector2, Vector2, Vector2, Color> submitTriangle)
    {
        // Pass 1: 1-2 frame dark-core ink impact frames drawn UNDER the bright sparks so
        // hot-core rays and glints pop fiercely against the dark ink silhouette.
        for (int i = 0; i < _impactFrames.Count; i++)
        {
            var fl = _impactFrames[i];
            EmitImpactCoreTriangles(in fl, submitTriangle);
        }

        // Pass 2: Expanding flat-triangle force-wave shock shells (PulseAction) under flying sparks.
        for (int i = 0; i < _waveShells.Count; i++)
        {
            var ws = _waveShells[i];
            EmitForceWaveShellTriangles(in ws, submitTriangle);
        }

        int f = _frameCounter;
        for (int i = 0; i < _count; i++)
        {
            ref readonly var p = ref _pool[i];
            float u = Math.Clamp(p.Age / p.Life, 0f, 1f);
            // Crisp Minecraft-style end-of-life flicker.
            if (u > 0.78f && ((f + p.Seed) & 1) == 0) continue;

            float shrink = MathF.Pow(Math.Max(0f, 1f - u), 0.75f);
            float s = p.Size * shrink;
            if (s < 0.55f) continue;

            var col = SampleRamp(p.Ramp, Math.Min(1f, u * 0.85f + p.AgeBias));
            if (p.Tint != Color.White)
            {
                col = new Color(
                    (byte)(col.R * p.Tint.R / 255),
                    (byte)(col.G * p.Tint.G / 255),
                    (byte)(col.B * p.Tint.B / 255),
                    (byte)255);
            }

            Vector2 c = p.Pos;
            float spd = p.Vel.Length();

            switch (p.Kind)
            {
                case SparkPrimitiveKind.Needle:
                {
                    float len = Math.Clamp(s * (1.4f + spd * 0.0085f * p.Stretch), s * 1.6f, s * 5.2f);
                    float w = Math.Max(0.65f, s * 0.34f);
                    float ca = MathF.Cos(p.Angle), sa = MathF.Sin(p.Angle);
                    Vector2 p0 = Rot(c, ca, sa, len * 0.55f, 0f);
                    Vector2 p1 = Rot(c, ca, sa, 0f, w);
                    Vector2 p2 = Rot(c, ca, sa, -len * 0.65f, 0f);
                    Vector2 p3 = Rot(c, ca, sa, 0f, -w);
                    submitTriangle(p0, p1, p2, col);
                    submitTriangle(p0, p2, p3, col);
                    break;
                }
                case SparkPrimitiveKind.Shard:
                {
                    float ca = MathF.Cos(p.Angle), sa = MathF.Sin(p.Angle);
                    Vector2 p0 = Rot(c, ca, sa, s * 1.25f, 0f);
                    Vector2 p1 = Rot(c, ca, sa, -s * 0.65f, s * 0.68f);
                    Vector2 p2 = Rot(c, ca, sa, -s * 0.40f, -s * 0.52f);
                    submitTriangle(p0, p1, p2, col);
                    break;
                }
                case SparkPrimitiveKind.Wisp:
                {
                    float len = Math.Clamp(s * (1.8f + spd * 0.006f * p.Stretch), s * 1.8f, s * 4.5f);
                    float w = Math.Max(0.65f, s * 0.36f);
                    float bend = ((p.Seed & 1) == 0 ? 1f : -1f) * s * 0.45f;
                    float ca = MathF.Cos(p.Angle), sa = MathF.Sin(p.Angle);
                    Vector2 p0 = Rot(c, ca, sa, len * 0.55f, 0f);
                    Vector2 p1 = Rot(c, ca, sa, len * 0.05f, w + bend * 0.4f);
                    Vector2 p2 = Rot(c, ca, sa, -len * 0.55f, bend);
                    Vector2 p3 = Rot(c, ca, sa, -len * 0.05f, -w + bend * 0.4f);
                    submitTriangle(p0, p1, p2, col);
                    submitTriangle(p0, p2, p3, col);
                    break;
                }
                case SparkPrimitiveKind.Mote:
                {
                    float r = Math.Max(0.75f, s * 0.62f);
                    float ca = MathF.Cos(p.Angle), sa = MathF.Sin(p.Angle);
                    Vector2 p0 = Rot(c, ca, sa, r, 0f);
                    Vector2 p1 = Rot(c, ca, sa, 0f, r * 0.8f);
                    Vector2 p2 = Rot(c, ca, sa, -r, 0f);
                    Vector2 p3 = Rot(c, ca, sa, 0f, -r * 0.8f);
                    submitTriangle(p0, p1, p2, col);
                    submitTriangle(p0, p2, p3, col);
                    break;
                }
                case SparkPrimitiveKind.Glint:
                {
                    float gl = s * MathF.Pow(Math.Max(0f, 1f - u), 1.1f) * 2.4f;
                    float gw = Math.Max(0.75f, s * 0.30f);
                    if (gl < 1.0f) break;
                    float a = p.Angle * 0.15f;
                    float ca = MathF.Cos(a), sa = MathF.Sin(a);
                    Vector2 h0 = Rot(c, ca, sa, gl, 0f);
                    Vector2 h1 = Rot(c, ca, sa, 0f, gw);
                    Vector2 h2 = Rot(c, ca, sa, -gl, 0f);
                    Vector2 h3 = Rot(c, ca, sa, 0f, -gw);
                    submitTriangle(h0, h1, h2, col);
                    submitTriangle(h0, h2, h3, col);
                    Vector2 v0 = Rot(c, ca, sa, 0f, gl * 1.15f);
                    Vector2 v1 = Rot(c, ca, sa, gw, 0f);
                    Vector2 v2 = Rot(c, ca, sa, 0f, -gl * 1.15f);
                    Vector2 v3 = Rot(c, ca, sa, -gw, 0f);
                    submitTriangle(v0, v1, v2, col);
                    submitTriangle(v0, v2, v3, col);
                    break;
                }
            }
        }
    }

    private static void EmitImpactCoreTriangles(in ImpactCoreFlash fl,
        Action<Vector2, Vector2, Vector2, Color> submitTriangle)
    {
        float u = Math.Clamp(fl.Age / Math.Max(1e-4f, fl.Life), 0f, 1f);
        float r = fl.Radius * fl.Scale * (1f + 0.18f * u);
        if (r < 1.0f) return;

        Color ink = ImpactInkColor;
        float cosR = MathF.Cos(fl.Rotation), sinR = MathF.Sin(fl.Rotation);
        Vector2 origin = fl.Origin;

        // 1. Solid dark ink core octagon (slightly faceted per seed so it reads hand-inked).
        const int CoreSegs = 8;
        float coreR = r * 0.44f * (1f - 0.18f * u);
        for (int k = 0; k < CoreSegs; k++)
        {
            float a0 = MathHelper.TwoPi * k / CoreSegs;
            float a1 = MathHelper.TwoPi * (k + 1) / CoreSegs;
            float j0 = ((fl.Seed + k * 7) & 1) == 0 ? 1.08f : 0.90f;
            float j1 = ((fl.Seed + (k + 1) * 7) & 1) == 0 ? 1.08f : 0.90f;
            Vector2 v0 = Rot(origin, cosR, sinR, MathF.Cos(a0) * coreR * j0, MathF.Sin(a0) * coreR * j0);
            Vector2 v1 = Rot(origin, cosR, sinR, MathF.Cos(a1) * coreR * j1, MathF.Sin(a1) * coreR * j1);
            submitTriangle(origin, v0, v1, ink);
        }

        // 2. Sharp tapered ink starburst spikes radiating from the core.
        int rays = Math.Max(4, fl.Rays);
        float baseR = coreR * 0.62f;
        float baseHalfW = r * 0.15f * (1f - 0.35f * u);
        for (int k = 0; k < rays; k++)
        {
            float ang = MathHelper.TwoPi * k / rays;
            bool primary = (rays <= 4) || ((k & 1) == 0);
            float tipR = r * (primary ? 1.46f : 1.08f);
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            float px = -sa, py = ca;
            Vector2 tip = Rot(origin, cosR, sinR, ca * tipR, sa * tipR);
            Vector2 bl  = Rot(origin, cosR, sinR, ca * baseR + px * baseHalfW, sa * baseR + py * baseHalfW);
            Vector2 br  = Rot(origin, cosR, sinR, ca * baseR - px * baseHalfW, sa * baseR - py * baseHalfW);
            submitTriangle(bl, tip, br, ink);
        }

        // 3. Crisp expanding ink shock-ring framing the bright inner sparks.
        const int RingSegs = 12;
        float ringOut = r * (0.78f + 0.36f * u);
        float ringW   = Math.Max(1.2f, r * 0.14f * (1f - 0.38f * u));
        float ringIn  = Math.Max(0.5f, ringOut - ringW);
        for (int k = 0; k < RingSegs; k++)
        {
            float a0 = MathHelper.TwoPi * k / RingSegs;
            float a1 = MathHelper.TwoPi * (k + 1) / RingSegs;
            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
            Vector2 i0 = Rot(origin, cosR, sinR, c0 * ringIn,  s0 * ringIn);
            Vector2 o0 = Rot(origin, cosR, sinR, c0 * ringOut, s0 * ringOut);
            Vector2 o1 = Rot(origin, cosR, sinR, c1 * ringOut, s1 * ringOut);
            Vector2 i1 = Rot(origin, cosR, sinR, c1 * ringIn,  s1 * ringIn);
            submitTriangle(i0, o0, o1, ink);
            submitTriangle(i0, o1, i1, ink);
        }

        // 4. Optional directional ink backing lance along local +X (heavy / sweet-spot / burst).
        if (fl.Directional)
        {
            float sx = fl.MirrorX ? -1f : 1f;
            float backX = -r * 0.45f * sx;
            float tipX  =  r * 1.92f * sx;
            float halfW =  r * 0.24f * (1f - 0.30f * u);
            Vector2 pTip  = Rot(origin, cosR, sinR, tipX,  0f);
            Vector2 pTop  = Rot(origin, cosR, sinR, 0f,    halfW);
            Vector2 pBack = Rot(origin, cosR, sinR, backX, 0f);
            Vector2 pBot  = Rot(origin, cosR, sinR, 0f,   -halfW);
            submitTriangle(pTip, pTop, pBack, ink);
            submitTriangle(pTip, pBack, pBot, ink);
        }
    }

    private static void EmitForceWaveShellTriangles(in ForceWaveShell ws,
        Action<Vector2, Vector2, Vector2, Color> submitTriangle)
    {
        float u = Math.Clamp(ws.Progress, 0f, 1f);
        if (u >= 0.99f) return;

        float fade = u < 0.72f ? 1f : Math.Clamp(1f - (u - 0.72f) / 0.28f, 0f, 1f);
        if (fade <= 0.02f) return;

        bool isFan = ws.HalfAngleRad > 0f && ws.HalfAngleRad < MathF.PI - 1e-3f;
        float expand = isFan ? 1f - (1f - u) * (1f - u) : u;
        float rOut = MathHelper.Lerp(ws.StartRadius, ws.EndRadius, expand) * ws.Scale;
        float thick = ws.Thickness * ws.Scale * (1.15f - 0.78f * u);
        if (thick < 0.8f || rOut < 1f) return;

        Color tint = ws.Tint;
        Color MultiplyTint(Color c, float alpha)
        {
            if (tint != Color.White)
            {
                c = new Color(
                    (byte)(c.R * tint.R / 255),
                    (byte)(c.G * tint.G / 255),
                    (byte)(c.B * tint.B / 255),
                    (byte)255);
            }
            return c * alpha;
        }

        var hotCol   = MultiplyTint(SampleRamp(ws.Ramp, Math.Min(1f, u * 0.45f)), 0.96f * fade);
        var wakeCol  = MultiplyTint(SampleRamp(ws.Ramp, Math.Min(1f, 0.35f + u * 0.65f)), 0.62f * fade);
        var echoCol  = MultiplyTint(SampleRamp(ws.Ramp, Math.Min(1f, 0.55f + u * 0.45f)), 0.42f * fade);

        Vector2 o = ws.Origin;
        if (isFan)
        {
            EmitDirectionalBurstFanTriangles(in ws, u, rOut, thick, hotCol, wakeCol, echoCol, submitTriangle);
            return;
        }

        float phase = (ws.Seed * 0.73f) % MathHelper.TwoPi;

        // 1. Secondary inner echo ripple trailing behind the primary pressure wall (early/mid expansion).
        if (u < 0.78f)
        {
            float echoR = rOut * MathHelper.Lerp(0.56f, 0.78f, u);
            float echoW = Math.Max(0.9f, thick * 0.34f);
            const int EchoSegs = 24;
            for (int k = 0; k < EchoSegs; k++)
            {
                // Break into 4 sweeping inner arcs past mid-expansion.
                if (u > 0.32f && ((k + 1) % 6) == 0) continue;
                float a0 = MathHelper.TwoPi * k / EchoSegs + phase;
                float a1 = MathHelper.TwoPi * (k + 1) / EchoSegs + phase;
                float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
                float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
                Vector2 i0 = o + new Vector2(c0, s0) * Math.Max(1f, echoR - echoW);
                Vector2 o0 = o + new Vector2(c0, s0) * echoR;
                Vector2 o1 = o + new Vector2(c1, s1) * echoR;
                Vector2 i1 = o + new Vector2(c1, s1) * Math.Max(1f, echoR - echoW);
                submitTriangle(i0, o0, o1, echoCol);
                submitTriangle(i0, o1, i1, echoCol);
            }
        }

        // 2. Primary expanding shockwave shell: organic wavy outer crest + shaded inner wake,
        // fracturing into 6 sweeping crescent wave arcs as it nears full reach.
        const int Segs = 36;
        int gapPeriod = 6;
        int gapWidth = u < 0.48f ? 0 : u < 0.72f ? 1 : 2;
        for (int k = 0; k < Segs; k++)
        {
            int slot = k % gapPeriod;
            if (gapWidth > 0 && slot >= gapPeriod - gapWidth) continue;

            float a0 = MathHelper.TwoPi * k / Segs + phase;
            float a1 = MathHelper.TwoPi * (k + 1) / Segs + phase;
            float w0 = (MathF.Sin(a0 * 3f + phase) * 0.55f + MathF.Cos(a0 * 5f - phase) * 0.45f) * 2.1f * ws.Scale;
            float w1 = (MathF.Sin(a1 * 3f + phase) * 0.55f + MathF.Cos(a1 * 5f - phase) * 0.45f) * 2.1f * ws.Scale;

            // Taper thickness at fractured arc tips so segments read as sweeping crescents.
            float t0 = 1f, t1 = 1f;
            if (gapWidth > 0)
            {
                int span = gapPeriod - gapWidth;
                t0 = MathF.Sin(Math.Clamp(slot / (float)span, 0.05f, 0.95f) * MathF.PI);
                t1 = MathF.Sin(Math.Clamp((slot + 1) / (float)span, 0.05f, 0.95f) * MathF.PI);
            }

            float ro0 = rOut + w0;
            float ro1 = rOut + w1;
            float hotW0 = Math.Max(0.8f, thick * 0.46f * (0.4f + 0.6f * t0));
            float hotW1 = Math.Max(0.8f, thick * 0.46f * (0.4f + 0.6f * t1));
            float wakeW0 = Math.Max(1.0f, thick * (0.5f + 0.5f * t0));
            float wakeW1 = Math.Max(1.0f, thick * (0.5f + 0.5f * t1));

            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);

            // Inner shaded wake band
            Vector2 wi0 = o + new Vector2(c0, s0) * Math.Max(1f, ro0 - wakeW0);
            Vector2 wm0 = o + new Vector2(c0, s0) * Math.Max(1f, ro0 - hotW0);
            Vector2 wm1 = o + new Vector2(c1, s1) * Math.Max(1f, ro1 - hotW1);
            Vector2 wi1 = o + new Vector2(c1, s1) * Math.Max(1f, ro1 - wakeW1);
            submitTriangle(wi0, wm0, wm1, wakeCol);
            submitTriangle(wi0, wm1, wi1, wakeCol);

            // Crisp bright leading wave crest
            Vector2 po0 = o + new Vector2(c0, s0) * ro0;
            Vector2 po1 = o + new Vector2(c1, s1) * ro1;
            submitTriangle(wm0, po0, po1, hotCol);
            submitTriangle(wm0, po1, wm1, hotCol);
        }

        // 3. Sharp outward radial pressure spikes punching ahead of the crest.
        int spikes = 8;
        float spikeLen = (6.5f + 4.5f * (1f - u)) * ws.Scale;
        float spikeHalfW = Math.Max(0.8f, thick * 0.24f);
        for (int k = 0; k < spikes; k++)
        {
            float ang = phase + MathHelper.TwoPi * k / spikes + ((k & 1) == 0 ? 0.14f : -0.11f);
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            float px = -sa, py = ca;
            float baseR = Math.Max(1f, rOut - thick * 0.65f);
            float tipR = rOut + spikeLen * ((k & 1) == 0 ? 1.15f : 0.78f);
            Vector2 tip = o + new Vector2(ca, sa) * tipR;
            Vector2 bl  = o + new Vector2(ca * baseR + px * spikeHalfW, sa * baseR + py * spikeHalfW);
            Vector2 br  = o + new Vector2(ca * baseR - px * spikeHalfW, sa * baseR - py * spikeHalfW);
            submitTriangle(bl, tip, br, (k & 1) == 0 ? hotCol : wakeCol);
        }
    }

    // Directional explosive fan shock-shell for BurstAction: a forward-bowing shockwave
    // crescent across +/-HalfAngleRad along local +X with an inner pressure ripple and
    // forward-punching force spikes, fracturing cleanly near max reach.
    private static void EmitDirectionalBurstFanTriangles(in ForceWaveShell ws, float u,
        float rOut, float thick, Color hotCol, Color wakeCol, Color echoCol,
        Action<Vector2, Vector2, Vector2, Color> submitTriangle)
    {
        float halfA = ws.HalfAngleRad;
        float cosR = MathF.Cos(ws.Rotation), sinR = MathF.Sin(ws.Rotation);
        float sx = ws.MirrorX ? -1f : 1f;
        Vector2 o = ws.Origin;

        Vector2 ToWorld(float lx, float ly)
        {
            float x = lx * sx;
            return new Vector2(o.X + x * cosR - ly * sinR, o.Y + x * sinR + ly * cosR);
        }

        // 1. Secondary inner pressure ripple trailing behind the main shock wall.
        if (u < 0.72f)
        {
            float echoR = rOut * MathHelper.Lerp(0.52f, 0.76f, u);
            float echoW = Math.Max(0.9f, thick * 0.36f);
            const int EchoSegs = 10;
            for (int k = 0; k < EchoSegs; k++)
            {
                float f0 = k / (float)EchoSegs;
                float f1 = (k + 1) / (float)EchoSegs;
                float a0 = MathHelper.Lerp(-halfA * 0.85f, halfA * 0.85f, f0);
                float a1 = MathHelper.Lerp(-halfA * 0.85f, halfA * 0.85f, f1);
                float t0 = MathF.Sin(f0 * MathF.PI);
                float t1 = MathF.Sin(f1 * MathF.PI);
                float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
                float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
                Vector2 i0 = ToWorld(c0 * Math.Max(1f, echoR - echoW * t0), s0 * Math.Max(1f, echoR - echoW * t0));
                Vector2 o0 = ToWorld(c0 * echoR, s0 * echoR);
                Vector2 o1 = ToWorld(c1 * echoR, s1 * echoR);
                Vector2 i1 = ToWorld(c1 * Math.Max(1f, echoR - echoW * t1), s1 * Math.Max(1f, echoR - echoW * t1));
                submitTriangle(i0, o0, o1, echoCol);
                submitTriangle(i0, o1, i1, echoCol);
            }
        }

        // 2. Primary forward-bowing shock dome, tapering cleanly to needle tips at the fan edges
        //    and fracturing into 3 sweeping segments as it decelerates at max reach.
        const int Segs = 15;
        for (int k = 0; k < Segs; k++)
        {
            if (u > 0.62f && (k == 4 || k == 10)) continue;
            if (u > 0.80f && (k == 5 || k == 9)) continue;

            float f0 = k / (float)Segs;
            float f1 = (k + 1) / (float)Segs;
            float a0 = MathHelper.Lerp(-halfA, halfA, f0);
            float a1 = MathHelper.Lerp(-halfA, halfA, f1);
            float taper0 = MathF.Pow(MathF.Sin(Math.Clamp(f0, 0.02f, 0.98f) * MathF.PI), 0.72f);
            float taper1 = MathF.Pow(MathF.Sin(Math.Clamp(f1, 0.02f, 0.98f) * MathF.PI), 0.72f);

            float w0 = MathF.Sin(f0 * MathF.PI * 5f + ws.Seed) * 1.4f * ws.Scale * taper0;
            float w1 = MathF.Sin(f1 * MathF.PI * 5f + ws.Seed) * 1.4f * ws.Scale * taper1;
            float ro0 = rOut + w0;
            float ro1 = rOut + w1;
            float hotW0 = Math.Max(0.7f, thick * 0.48f * taper0);
            float hotW1 = Math.Max(0.7f, thick * 0.48f * taper1);
            float wakeW0 = Math.Max(1.0f, thick * 1.10f * taper0);
            float wakeW1 = Math.Max(1.0f, thick * 1.10f * taper1);

            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);

            Vector2 wi0 = ToWorld(c0 * Math.Max(1f, ro0 - wakeW0), s0 * Math.Max(1f, ro0 - wakeW0));
            Vector2 wm0 = ToWorld(c0 * Math.Max(1f, ro0 - hotW0),  s0 * Math.Max(1f, ro0 - hotW0));
            Vector2 wm1 = ToWorld(c1 * Math.Max(1f, ro1 - hotW1),  s1 * Math.Max(1f, ro1 - hotW1));
            Vector2 wi1 = ToWorld(c1 * Math.Max(1f, ro1 - wakeW1), s1 * Math.Max(1f, ro1 - wakeW1));
            submitTriangle(wi0, wm0, wm1, wakeCol);
            submitTriangle(wi0, wm1, wi1, wakeCol);

            Vector2 po0 = ToWorld(c0 * ro0, s0 * ro0);
            Vector2 po1 = ToWorld(c1 * ro1, s1 * ro1);
            submitTriangle(wm0, po0, po1, hotCol);
            submitTriangle(wm0, po1, wm1, hotCol);
        }

        // 3. Forward-punching radial force spikes fanning across the burst wedge.
        const int Spikes = 5;
        float spikeLen = (7.5f + 5.5f * (1f - u)) * ws.Scale;
        float spikeHalfW = Math.Max(0.85f, thick * 0.24f);
        for (int k = 0; k < Spikes; k++)
        {
            float frac = k / (float)(Spikes - 1);
            float ang = MathHelper.Lerp(-halfA * 0.82f, halfA * 0.82f, frac);
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            float px = -sa, py = ca;
            bool primary = (k & 1) == 0;
            float baseR = Math.Max(1f, rOut - thick * 0.70f);
            float tipR = rOut + spikeLen * (primary ? 1.20f : 0.85f);
            Vector2 tip = ToWorld(ca * tipR, sa * tipR);
            Vector2 bl  = ToWorld(ca * baseR + px * spikeHalfW, sa * baseR + py * spikeHalfW);
            Vector2 br  = ToWorld(ca * baseR - px * spikeHalfW, sa * baseR - py * spikeHalfW);
            submitTriangle(bl, tip, br, primary ? hotCol : wakeCol);
        }
    }

    // -----------------------------------------------------------------------
    // Macro emission kernels (matching the 5 macros from build_macro_sheet.py)
    // -----------------------------------------------------------------------
    private void EmitSlice(in SparkMacroRecipe r, Vector2 origin, float rotation,
                           bool mirrorX, bool mirrorY, float scale, float duration,
                           Color tint, float p0, float p1, ref bool burstFired)
    {
        float cosR = MathF.Cos(rotation), sinR = MathF.Sin(rotation);
        float sx = mirrorX ? -scale : scale;
        float sy = mirrorY ? -scale : scale;

        Vector2 ToWorldPos(float lx, float ly)
        {
            float x = lx * sx, y = ly * sy;
            return new Vector2(origin.X + x * cosR - y * sinR,
                               origin.Y + x * sinR + y * cosR);
        }

        Vector2 ToWorldVel(float vx, float vy)
        {
            float x = vx * sx, y = vy * sy;
            return new Vector2(x * cosR - y * sinR,
                               x * sinR + y * cosR);
        }

        switch (r.Kind)
        {
            case SparkMacroKind.ArcSweep:
            {
                float sf = Math.Max(0.05f, r.SweepFrac);
                if (p0 >= sf) return;
                float u0 = Math.Clamp(p0 / sf, 0f, 1f);
                float u1 = Math.Clamp(p1 / sf, 0f, 1f);
                float e0 = 1f - MathF.Pow(1f - u0, 2.3f);
                float e1 = 1f - MathF.Pow(1f - u1, 2.3f);
                int n = Math.Max(1, (int)MathF.Round(r.Count * (e1 - e0)));
                float a0 = MathHelper.ToRadians(r.AngleStartDeg);
                float a1 = MathHelper.ToRadians(r.AngleEndDeg);
                float sgn = a1 >= a0 ? 1f : -1f;

                for (int i = 0; i < n; i++)
                {
                    float ue = RandRange(e0, e1);
                    float ang = a0 + (a1 - a0) * ue;
                    float radOff = RandGauss() * (r.Thickness * 0.45f);
                    float taper = MathF.Sqrt(MathF.Sin(Math.Clamp(ue, 0.05f, 0.95f) * MathF.PI));
                    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                    float lx = r.OffsetX + ca * (r.RadiusX + radOff * taper);
                    float ly = r.OffsetY + sa * (r.RadiusY + radOff * taper);

                    float tx = -sa * r.RadiusX * sgn;
                    float ty = ca * r.RadiusY * sgn;
                    float tl = Math.Max(1e-4f, MathF.Sqrt(tx * tx + ty * ty));
                    tx /= tl; ty /= tl;

                    float spd = r.Speed * RandRange(0.55f, 1.35f);
                    float lvx = (tx + ca * r.Outward + RandRange(-0.22f, 0.22f)) * spd;
                    float lvy = (ty + sa * r.Outward + RandRange(-0.22f, 0.22f)) * spd;

                    float pick = (float)_rng.NextDouble();
                    var kind = pick < 0.48f ? SparkPrimitiveKind.Needle
                             : pick < 0.72f ? SparkPrimitiveKind.Wisp
                             : pick < 0.90f ? SparkPrimitiveKind.Shard
                                            : SparkPrimitiveKind.Mote;

                    bool accent = MathF.Abs(radOff) > r.Thickness * 0.52f || _rng.NextDouble() < 0.18;
                    float life = duration * RandRange(0.58f, 1.02f) * (accent ? 1.08f : 0.95f);
                    SpawnParticle(ToWorldPos(lx, ly), ToWorldVel(lvx, lvy),
                        life, r.ParticleSize * scale * RandRange(0.72f, 1.38f),
                        kind, r.Ramp, r.Drag, r.Gravity, 1.0f, accent ? 0.58f : 0f, tint);
                }

                if (r.Glints > 0 && e0 <= 0.65f && 0.65f < e1)
                {
                    for (int g = 0; g < r.Glints; g++)
                    {
                        float ang = a0 + (a1 - a0) * RandRange(0.45f, 0.78f);
                        float lx = r.OffsetX + MathF.Cos(ang) * r.RadiusX + RandRange(-3f, 3f);
                        float ly = r.OffsetY + MathF.Sin(ang) * r.RadiusY + RandRange(-3f, 3f);
                        SpawnParticle(ToWorldPos(lx, ly), Vector2.Zero,
                            duration * 0.45f, r.ParticleSize * scale * 1.3f,
                            SparkPrimitiveKind.Glint, r.Ramp, 0.90f, 0f, 1f, 0f, tint);
                    }
                }
                break;
            }

            case SparkMacroKind.LineThrust:
            {
                float sf = Math.Max(0.05f, r.SweepFrac);
                if (p0 >= sf) return;
                float u0 = Math.Clamp(p0 / sf, 0f, 1f);
                float u1 = Math.Clamp(p1 / sf, 0f, 1f);
                float e0 = 1f - MathF.Pow(1f - u0, 2.2f);
                float e1 = 1f - MathF.Pow(1f - u1, 2.2f);
                int n = Math.Max(1, (int)MathF.Round(r.Count * (e1 - e0)));

                float baseAng = MathHelper.ToRadians(r.AngleStartDeg);
                float dx = MathF.Cos(baseAng), dy = MathF.Sin(baseAng);
                float pxN = -dy, pyN = dx;
                float coneRad = MathHelper.ToRadians(r.AngleEndDeg);

                for (int i = 0; i < n; i++)
                {
                    float u = RandRange(e0, e1);
                    float dist = r.RadiusX * u;
                    float lat = RandGauss() * (r.Thickness * (0.45f + 0.55f * u));
                    float lx = r.OffsetX + dx * dist + pxN * lat;
                    float ly = r.OffsetY + dy * dist + pyN * lat;

                    float a = baseAng + RandGauss() * (coneRad * 0.5f);
                    float spd = r.Speed * RandRange(0.55f, 1.35f);
                    float pick = (float)_rng.NextDouble();
                    var kind = pick < 0.62f ? SparkPrimitiveKind.Needle
                             : pick < 0.83f ? SparkPrimitiveKind.Wisp
                                            : SparkPrimitiveKind.Shard;
                    bool accent = MathF.Abs(lat) > r.Thickness * 0.65f || _rng.NextDouble() < 0.18;
                    SpawnParticle(ToWorldPos(lx, ly), ToWorldVel(MathF.Cos(a) * spd, MathF.Sin(a) * spd),
                        duration * RandRange(0.55f, 0.96f), r.ParticleSize * scale * RandRange(0.75f, 1.35f),
                        kind, r.Ramp, r.Drag, r.Gravity, 1.28f, accent ? 0.56f : 0f, tint);
                }

                if (e0 < 0.85f && 0.85f <= e1)
                {
                    float tx = r.OffsetX + dx * r.RadiusX * 0.94f;
                    float ty = r.OffsetY + dy * r.RadiusX * 0.94f;
                    for (int k = 0; k < r.SecondaryCount; k++)
                    {
                        float a = baseAng + RandRange(-coneRad * 2.4f, coneRad * 2.4f);
                        float spd = r.Speed * RandRange(0.50f, 1.50f);
                        float pick = (float)_rng.NextDouble();
                        var kind = pick < 0.55f ? SparkPrimitiveKind.Needle
                                 : pick < 0.86f ? SparkPrimitiveKind.Shard
                                                : SparkPrimitiveKind.Mote;
                        bool accent = _rng.NextDouble() < 0.24;
                        SpawnParticle(
                            ToWorldPos(tx + RandRange(-2.5f, 2.5f), ty + RandRange(-2.5f, 2.5f)),
                            ToWorldVel(MathF.Cos(a) * spd, MathF.Sin(a) * spd),
                            duration * RandRange(0.50f, 0.92f), r.ParticleSize * scale * RandRange(0.8f, 1.35f),
                            kind, r.Ramp, 0.82f, r.Gravity, 1.2f, accent ? 0.56f : 0f, tint);
                    }
                    for (int g = 0; g < r.Glints; g++)
                    {
                        SpawnParticle(
                            ToWorldPos(tx + RandRange(-3f, 3f), ty + RandRange(-3f, 3f)),
                            ToWorldVel(dx * 20f, dy * 20f),
                            duration * 0.45f, r.ParticleSize * scale * 1.48f,
                            SparkPrimitiveKind.Glint, r.Ramp, 0.86f, 0f, 1f, 0f, tint);
                    }
                }
                break;
            }

            case SparkMacroKind.PlungeSlam:
            {
                float sf = Math.Max(0.06f, r.SweepFrac);
                if (p0 < sf)
                {
                    float u0 = Math.Clamp(p0 / sf, 0f, 1f);
                    float u1 = Math.Clamp(p1 / sf, 0f, 1f);
                    float e0 = 1f - MathF.Pow(1f - u0, 2.0f);
                    float e1 = 1f - MathF.Pow(1f - u1, 2.0f);
                    int n = Math.Max(1, (int)MathF.Round(r.Count * 0.55f * (e1 - e0)));
                    for (int i = 0; i < n; i++)
                    {
                        float u = RandRange(e0, e1);
                        float side = _rng.NextDouble() < 0.5 ? -1f : 1f;
                        float lx = r.OffsetX + side * (r.Thickness + RandGauss() * 2.5f);
                        float ly = r.OffsetY - r.RadiusY * (1f - u * 0.96f);
                        float lvx = side * RandRange(8f, 30f);
                        float lvy = RandRange(160f, 270f);
                        var kind = _rng.NextDouble() < 0.65 ? SparkPrimitiveKind.Needle : SparkPrimitiveKind.Wisp;
                        bool accent = _rng.NextDouble() < 0.24;
                        SpawnParticle(ToWorldPos(lx, ly), ToWorldVel(lvx, lvy),
                            duration * RandRange(0.55f, 0.90f), r.ParticleSize * scale * RandRange(0.78f, 1.3f),
                            kind, r.Ramp, 0.86f, 0f, 1.25f, accent ? 0.56f : 0f, tint);
                    }
                }
                if (p0 < sf && sf <= p1)
                {
                    int burstN = (int)(r.Count * 0.65f);
                    for (int i = 0; i < burstN; i++)
                    {
                        float ang = MathHelper.ToRadians(RandRange(-165f, -15f));
                        float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                        float lx = r.OffsetX + ca * r.RadiusX * RandRange(0.25f, 0.78f);
                        float ly = r.OffsetY + sa * r.RadiusX * 0.25f;
                        float lvx = ca * RandRange(130f, 250f);
                        float lvy = sa * RandRange(45f, 130f) - 14f;
                        float pick = (float)_rng.NextDouble();
                        var kind = pick < 0.50f ? SparkPrimitiveKind.Needle
                                 : pick < 0.85f ? SparkPrimitiveKind.Shard
                                                : SparkPrimitiveKind.Wisp;
                        bool accent = _rng.NextDouble() < 0.24;
                        SpawnParticle(ToWorldPos(lx, ly), ToWorldVel(lvx, lvy),
                            duration * RandRange(0.55f, 0.95f), r.ParticleSize * scale * RandRange(0.82f, 1.48f),
                            kind, r.Ramp, r.Drag, r.Gravity, 1.0f, accent ? 0.56f : 0f, tint);
                    }
                    for (int g = 0; g < r.Glints; g++)
                    {
                        SpawnParticle(ToWorldPos(r.OffsetX + RandRange(-4f, 4f), r.OffsetY), Vector2.Zero,
                            duration * 0.45f, r.ParticleSize * scale * 1.45f,
                            SparkPrimitiveKind.Glint, r.Ramp, 0.90f, 0f, 1f, 0f, tint);
                    }
                }
                break;
            }

            case SparkMacroKind.ConeSplash:
            {
                if (burstFired) return;
                burstFired = true;
                float dirDeg = r.AngleStartDeg;
                float spreadDeg = r.AngleEndDeg;
                Span<float> jets = stackalloc float[3]
                {
                    dirDeg + r.AsymDeg,
                    dirDeg - spreadDeg * 0.44f,
                    dirDeg + spreadDeg * 0.50f,
                };
                for (int i = 0; i < r.Count; i++)
                {
                    float angDeg = _rng.NextDouble() < 0.68
                        ? jets[i % 3] + RandGauss() * (spreadDeg * 0.20f)
                        : dirDeg + RandRange(-spreadDeg, spreadDeg);
                    float ang = MathHelper.ToRadians(angDeg);
                    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                    float spd = r.Speed * RandRange(0.45f, 1.42f);
                    float r0 = RandRange(1.5f, 9.5f);
                    float pick = (float)_rng.NextDouble();
                    SparkPrimitiveKind kind;
                    if (r.Chunky > 0.4f)
                    {
                        kind = pick < 0.62f ? SparkPrimitiveKind.Shard
                             : pick < 0.88f ? SparkPrimitiveKind.Needle
                                            : SparkPrimitiveKind.Mote;
                    }
                    else
                    {
                        kind = pick < 0.56f ? SparkPrimitiveKind.Needle
                             : pick < 0.80f ? SparkPrimitiveKind.Shard
                             : pick < 0.92f ? SparkPrimitiveKind.Wisp
                                            : SparkPrimitiveKind.Mote;
                    }
                    bool accent = spd < r.Speed * 0.72f || _rng.NextDouble() < 0.20;
                    SpawnParticle(
                        ToWorldPos(r.OffsetX + ca * r0, r.OffsetY + sa * r0),
                        ToWorldVel(ca * spd, sa * spd),
                        duration * RandRange(0.58f, 1.05f),
                        r.ParticleSize * scale * RandRange(0.78f, 1.42f) * (1f + r.Chunky * 0.18f),
                        kind, r.Ramp, r.Drag, r.Gravity, 1.22f - r.Chunky * 0.42f,
                        accent ? 0.56f : 0f, tint);
                }
                for (int i = 0; i < r.SecondaryCount; i++)
                {
                    float ang = MathHelper.ToRadians(dirDeg + 180f + RandRange(-48f, 48f));
                    float spd = r.Speed * RandRange(0.22f, 0.52f);
                    SpawnParticle(
                        ToWorldPos(r.OffsetX, r.OffsetY),
                        ToWorldVel(MathF.Cos(ang) * spd, MathF.Sin(ang) * spd),
                        duration * RandRange(0.48f, 0.82f), r.ParticleSize * scale * RandRange(0.68f, 1.1f),
                        SparkPrimitiveKind.Shard, r.Ramp, r.Drag, r.Gravity, 1.0f, 0.55f, tint);
                }
                for (int g = 0; g < r.Glints; g++)
                {
                    SpawnParticle(
                        ToWorldPos(r.OffsetX + RandRange(-2.5f, 2.5f), r.OffsetY + RandRange(-2.5f, 2.5f)),
                        Vector2.Zero, duration * 0.45f, r.ParticleSize * scale * 1.5f,
                        SparkPrimitiveKind.Glint, r.Ramp, 0.88f, 0f, 1f, 0f, tint);
                }
                break;
            }

            case SparkMacroKind.StarBurst:
            {
                if (burstFired) return;
                burstFired = true;
                int rayCount = r.RayAnglesDeg != null ? r.RayAnglesDeg.Length : Math.Max(3, r.Rays);
                for (int i = 0; i < r.Count; i++)
                {
                    float ang, spd;
                    if (r.PlumeDirDeg.HasValue && _rng.NextDouble() < 0.34)
                    {
                        ang = MathHelper.ToRadians(r.PlumeDirDeg.Value + RandGauss() * 18f);
                        spd = r.Speed * RandRange(0.80f, 1.48f);
                    }
                    else if (_rng.NextDouble() < 0.72)
                    {
                        float baseDeg = r.RayAnglesDeg != null
                            ? r.RayAnglesDeg[i % rayCount]
                            : (360f * (i % rayCount) / rayCount) + RandRange(-12f, 12f);
                        ang = MathHelper.ToRadians(baseDeg + RandGauss() * (9f + r.Chunky * 12f));
                        spd = r.Speed * RandRange(0.50f, 1.40f);
                    }
                    else
                    {
                        ang = RandRange(0f, MathHelper.TwoPi);
                        spd = r.Speed * RandRange(0.28f, 0.95f);
                    }

                    SparkPrimitiveKind kind;
                    if (r.Chunky > 0.4f)
                    {
                        float pick = (float)_rng.NextDouble();
                        kind = pick < 0.58f ? SparkPrimitiveKind.Shard
                             : pick < 0.88f ? SparkPrimitiveKind.Needle
                                            : SparkPrimitiveKind.Mote;
                    }
                    else
                    {
                        float pick = (float)_rng.NextDouble();
                        kind = pick < 0.58f ? SparkPrimitiveKind.Needle
                             : pick < 0.80f ? SparkPrimitiveKind.Shard
                             : pick < 0.90f ? SparkPrimitiveKind.Wisp
                                            : SparkPrimitiveKind.Mote;
                    }

                    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                    float r0 = RandRange(1.2f, 7.5f);
                    bool accent = spd < r.Speed * 0.72f || _rng.NextDouble() < 0.22;
                    SpawnParticle(
                        ToWorldPos(r.OffsetX + ca * r0, r.OffsetY + sa * r0),
                        ToWorldVel(ca * spd, sa * spd),
                        duration * RandRange(0.58f, 1.05f),
                        r.ParticleSize * scale * RandRange(0.75f, 1.45f) * (1f + r.Chunky * 0.22f),
                        kind, r.Ramp, r.Drag, r.Gravity, 1.28f - r.Chunky * 0.45f,
                        accent ? 0.56f : 0f, tint);
                }
                // Optional high-velocity directional lance plume (e.g. body_hit_sweet).
                if (r.SecondaryCount > 0 && r.PlumeDirDeg.HasValue)
                {
                    float baseDeg = r.PlumeDirDeg.Value;
                    for (int k = 0; k < r.SecondaryCount; k++)
                    {
                        float ang = MathHelper.ToRadians(baseDeg + RandGauss() * 9.5f);
                        float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                        float spd = r.Speed * RandRange(1.12f, 1.72f);
                        float r0 = RandRange(2f, 14f);
                        var kind = _rng.NextDouble() < 0.75 ? SparkPrimitiveKind.Needle : SparkPrimitiveKind.Wisp;
                        bool accent = _rng.NextDouble() < 0.25;
                        SpawnParticle(
                            ToWorldPos(r.OffsetX + ca * r0, r.OffsetY + sa * r0),
                            ToWorldVel(ca * spd, sa * spd),
                            duration * RandRange(0.55f, 0.98f),
                            r.ParticleSize * scale * RandRange(0.85f, 1.45f),
                            kind, r.Ramp, 0.84f, r.Gravity, 1.55f,
                            accent ? 0.52f : 0f, tint);
                    }
                }
                for (int g = 0; g < r.Glints; g++)
                {
                    float j = g == 0 ? 0f : RandRange(-4.5f, 4.5f);
                    SpawnParticle(
                        ToWorldPos(r.OffsetX + j, r.OffsetY + j * 0.5f),
                        Vector2.Zero,
                        duration * (g == 0 ? 0.52f : 0.38f),
                        r.ParticleSize * scale * (g == 0 ? 1.9f : 1.25f),
                        SparkPrimitiveKind.Glint, r.Ramp, 0.90f, 0f, 1f, 0f, tint);
                }
                break;
            }

            case SparkMacroKind.ForceWave:
            {
                float sf = Math.Max(0.10f, r.SweepFrac);
                if (p0 >= sf) return;
                float u0 = Math.Clamp(p0 / sf, 0f, 1f);
                float u1 = Math.Clamp(p1 / sf, 0f, 1f);
                int n = Math.Max(2, (int)MathF.Round(r.Count * (u1 - u0)));
                bool isFan = r.AngleEndDeg > 0f && r.AngleEndDeg < 179f;
                float halfRad = isFan ? MathHelper.ToRadians(r.AngleEndDeg) : MathF.PI;

                // Emit radial force needles & tangential wind-wisps peeling off the live expanding perimeter.
                for (int i = 0; i < n; i++)
                {
                    float u = RandRange(u0, u1);
                    float expand = isFan ? 1f - (1f - u) * (1f - u) : u;
                    float rad = MathHelper.Lerp(r.RadiusX, r.RadiusY, expand) + RandGauss() * (r.Thickness * 0.38f);
                    float ang = isFan ? RandRange(-halfRad, halfRad) : RandRange(0f, MathHelper.TwoPi);
                    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                    float lx = r.OffsetX + ca * rad;
                    float ly = r.OffsetY + sa * rad;

                    float pick = (float)_rng.NextDouble();
                    bool tangential = !isFan && pick >= 0.52f && pick < 0.80f;
                    float spd = r.Speed * RandRange(0.45f, 1.32f) * (1.15f - 0.45f * u);
                    float lvx, lvy;
                    if (tangential)
                    {
                        float dirSign = (i & 1) == 0 ? 1f : -1f;
                        lvx = (-sa * dirSign * 0.72f + ca * 0.68f) * spd;
                        lvy = ( ca * dirSign * 0.72f + sa * 0.68f) * spd;
                    }
                    else
                    {
                        float jitter = RandRange(-0.22f, 0.22f);
                        float va = ang + jitter;
                        lvx = MathF.Cos(va) * spd;
                        lvy = MathF.Sin(va) * spd;
                    }

                    var kind = pick < 0.52f ? SparkPrimitiveKind.Needle
                             : pick < 0.80f ? SparkPrimitiveKind.Wisp
                             : pick < 0.93f ? SparkPrimitiveKind.Shard
                                            : SparkPrimitiveKind.Mote;
                    bool accent = u > 0.55f || _rng.NextDouble() < 0.26;
                    float life = duration * RandRange(0.36f, 0.68f);
                    SpawnParticle(
                        ToWorldPos(lx, ly), ToWorldVel(lvx, lvy),
                        life, r.ParticleSize * scale * RandRange(0.75f, 1.35f) * (1.1f - 0.25f * u),
                        kind, r.Ramp, r.Drag, r.Gravity, tangential ? 1.15f : 1.35f,
                        accent ? 0.52f : 0f, tint);
                }

                // Opening detonation burst: radial spike volley + crisp center glints.
                if (!burstFired)
                {
                    burstFired = true;
                    int sec = Math.Max(1, r.SecondaryCount);
                    for (int k = 0; k < r.SecondaryCount; k++)
                    {
                        float ang = isFan
                            ? MathHelper.Lerp(-halfRad * 1.1f, halfRad * 1.1f, sec > 1 ? k / (float)(sec - 1) : 0.5f)
                              + RandRange(-0.10f, 0.10f)
                            : MathHelper.TwoPi * k / sec + RandRange(-0.18f, 0.18f);
                        float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                        float spd = r.Speed * RandRange(1.05f, 1.65f);
                        SpawnParticle(
                            ToWorldPos(r.OffsetX + ca * r.RadiusX * 0.7f, r.OffsetY + sa * r.RadiusX * 0.7f),
                            ToWorldVel(ca * spd, sa * spd),
                            duration * RandRange(0.45f, 0.78f),
                            r.ParticleSize * scale * RandRange(0.95f, 1.45f),
                            SparkPrimitiveKind.Needle, r.Ramp, 0.85f, 0f, 1.5f, 0f, tint);
                    }
                    for (int g = 0; g < r.Glints; g++)
                    {
                        float ga = isFan ? RandRange(-halfRad, halfRad) : RandRange(0f, MathHelper.TwoPi);
                        float gr = g == 0 ? 0f : RandRange(r.RadiusX * 0.5f, r.RadiusX * 1.2f);
                        SpawnParticle(
                            ToWorldPos(r.OffsetX + MathF.Cos(ga) * gr, r.OffsetY + MathF.Sin(ga) * gr),
                            Vector2.Zero,
                            duration * (g == 0 ? 0.42f : 0.34f),
                            r.ParticleSize * scale * (g == 0 ? 1.85f : 1.25f),
                            SparkPrimitiveKind.Glint, r.Ramp, 0.90f, 0f, 1f, 0f, tint);
                    }
                }
                break;
            }
        }
    }

    private void SpawnParticle(Vector2 pos, Vector2 vel, float life, float size,
                               SparkPrimitiveKind kind, SparkRampKind ramp,
                               float drag, float gravity, float stretch,
                               float ageBias, Color tint)
    {
        ref var p = ref AllocSlot();
        p.Pos = pos;
        p.Vel = vel;
        p.Age = 0f;
        p.Life = Math.Max(0.03f, life);
        p.Size = size;
        p.Kind = kind;
        p.Ramp = ramp;
        p.Angle = vel.LengthSquared() > 1e-4f ? MathF.Atan2(vel.Y, vel.X) : RandRange(0f, MathHelper.TwoPi);
        p.Spin = (kind == SparkPrimitiveKind.Shard || kind == SparkPrimitiveKind.Mote)
            ? RandRange(-0.35f, 0.35f) : 0f;
        p.Drag = drag;
        p.Gravity = gravity;
        p.Stretch = stretch;
        p.AgeBias = ageBias;
        p.Tint = tint;
        p.Seed = _rng.Next();
    }

    private ref SparkParticle AllocSlot()
    {
        if (_count < _pool.Length)
            return ref _pool[_count++];
        int idx = _ring;
        _ring = (_ring + 1) % _pool.Length;
        return ref _pool[idx];
    }

    public static Color SampleRamp(SparkRampKind kind, float ageT)
    {
        var stops = Ramps[(int)kind];
        float t = Math.Clamp(ageT, 0f, 1f) * (stops.Length - 1);
        int i = Math.Min((int)t, stops.Length - 2);
        return Color.Lerp(stops[i], stops[i + 1], t - i);
    }

    private static Vector2 Rot(Vector2 c, float ca, float sa, float lx, float ly)
        => new(c.X + lx * ca - ly * sa, c.Y + lx * sa + ly * ca);

    private float RandRange(float min, float max)
        => min + (float)_rng.NextDouble() * (max - min);

    private float RandGauss()
    {
        double u1 = Math.Max(1e-7, _rng.NextDouble());
        double u2 = _rng.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }
}
