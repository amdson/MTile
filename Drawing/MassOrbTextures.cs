using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// The clod's look (Plans/BLOCK_THROW_PLAN.md T3 + CA shape rework): a textured rock
// sampled from the tile grain atlas, masked by the clod's smoothed 16x16 cellular-automata
// silhouette (or a round disc when no block silhouette was captured). Built from
// TileTextureAtlas (grayscale grain; the material's palette color is the draw tint,
// exactly as tile fills do it). Render-only; null until Game1 builds it, and
// MassOrbSprite falls back to its vector pose without it.
public static class MassOrbTextures
{
    public const int Size = 32;
    private const int MaxShapeCache = 128;

    private static GraphicsDevice _device;
    private static Color[]        _atlasPixels;
    private static int            _atlasStride;
    private static Rectangle[]    _srcRects;
    private static Texture2D[]    _byType;

    private readonly struct ShapeKey : IEquatable<ShapeKey>
    {
        public readonly TileType Type;
        public readonly ulong    Hash;
        public ShapeKey(TileType type, ulong hash) { Type = type; Hash = hash; }
        public bool Equals(ShapeKey other) => Type == other.Type && Hash == other.Hash;
        public override bool Equals(object obj) => obj is ShapeKey k && Equals(k);
        public override int GetHashCode() => HashCode.Combine((int)Type, Hash);
    }

    private sealed class CachedShape
    {
        public Texture2D Texture;
        public float     EqRadiusPx;
    }

    private static readonly Dictionary<ShapeKey, CachedShape> _shapeCache = new();
    private static readonly Queue<ShapeKey> _shapeOrder = new();

    public static Texture2D For(TileType type)
    {
        if (_byType == null) return null;
        int i = (int)type;
        return i >= 0 && i < _byType.Length ? _byType[i] : null;
    }

    public static Texture2D ForShape(TileType type, in ClodShapeMask mask, out float eqRadiusPx)
    {
        eqRadiusPx = Size * 0.5f;
        if (_byType == null) return null;
        if (mask.IsEmpty || _device == null || _atlasPixels == null || _srcRects == null)
            return For(type);

        int ti = (int)type;
        if (ti < 0 || ti >= _srcRects.Length) return For(type);

        var key = new ShapeKey(type, mask.Hash64());
        if (_shapeCache.TryGetValue(key, out var cached))
        {
            eqRadiusPx = cached.EqRadiusPx;
            return cached.Texture;
        }

        if (!ClodShape.ComputeStats(in mask, out var centroid, out float eqRadiusCells))
            return For(type);

        var tex = BuildShapeTexture(_device, _atlasPixels, _atlasStride, _srcRects[ti], in mask, centroid, key.Hash);
        // 1 CA grid cell = 2 texels in the 32x32 output texture.
        float eqPx = MathF.Max(4f, eqRadiusCells * 2f);

        while (_shapeOrder.Count >= MaxShapeCache)
        {
            var oldest = _shapeOrder.Dequeue();
            if (_shapeCache.Remove(oldest, out var evicted))
                evicted.Texture?.Dispose();
        }
        _shapeCache[key] = new CachedShape { Texture = tex, EqRadiusPx = eqPx };
        _shapeOrder.Enqueue(key);
        eqRadiusPx = eqPx;
        return tex;
    }

    public static void Build(GraphicsDevice device, TileTextureAtlas atlas)
    {
        if (atlas == null) return;
        foreach (var kv in _shapeCache.Values) kv.Texture?.Dispose();
        _shapeCache.Clear();
        _shapeOrder.Clear();

        var atlasPixels = new Color[atlas.Texture.Width * atlas.Texture.Height];
        atlas.Texture.GetData(atlasPixels);
        int stride = atlas.Texture.Width;

        const int typeCount = TileTypes.Count;
        var result   = new Texture2D[typeCount];
        var srcRects = new Rectangle[typeCount];
        var pixels   = new Color[Size * Size];
        float half   = Size * 0.5f;
        for (int t = 0; t < typeCount; t++)
        {
            // Same patch rule as the chunk renderer; a fixed offset inside it so the
            // grain reads as one clod rather than a random crop per frame.
            var src = atlas.SourceFor((TileType)t, 7, 3, Size);
            srcRects[t] = src;
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                var g = atlasPixels[(src.Y + y) * stride + src.X + x];
                // Soft-edged disc: full inside, one-texel feather at the rim, plus a
                // little rim darkening so it reads as round, not as a cut-out.
                float dx = x + 0.5f - half, dy = y + 0.5f - half;
                float r  = MathF.Sqrt(dx * dx + dy * dy) / half;
                float a  = MathHelper.Clamp((1f - r) * half, 0f, 1f);
                float shade = 1f - 0.25f * MathHelper.Clamp((r - 0.6f) / 0.4f, 0f, 1f);
                byte v = (byte)(g.R * shade);
                pixels[y * Size + x] = new Color(v, v, v) * a;   // premultiplied like SpriteBatch expects
            }
            var tex = new Texture2D(device, Size, Size);
            tex.SetData(pixels);
            result[t] = tex;
        }
        _device      = device;
        _atlasPixels = atlasPixels;
        _atlasStride = stride;
        _srcRects    = srcRects;
        _byType      = result;
    }

    private static Texture2D BuildShapeTexture(
        GraphicsDevice device, Color[] atlasPixels, int stride, Rectangle src,
        in ClodShapeMask mask, Vector2 centroid, ulong hash)
    {
        var pixels = new Color[Size * Size];
        float half = Size * 0.5f;
        int grainOx = (int)(hash & 7UL);
        int grainOy = (int)((hash >> 3) & 7UL);

        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            // Map texel center into the 16x16 CA grid centered at `centroid` (2 texels / cell).
            float gx = centroid.X + (x + 0.5f - half) * 0.5f;
            float gy = centroid.Y + (y + 0.5f - half) * 0.5f;

            // Bilinear occupancy sample + wider neighborhood density for smooth rim shading.
            float occ  = SampleBilinear(in mask, gx, gy);
            float soft = SampleSmoothDensity(in mask, gx, gy);

            // Smooth anti-aliased edge around occ = 0.48.
            float a = MathHelper.Clamp((occ - 0.34f) / 0.30f, 0f, 1f);
            if (a <= 0f) { pixels[y * Size + x] = Color.Transparent; continue; }

            // Subtle rim darkening + faint top-left bevel highlight so varied rock lobes read clearly.
            float rim   = MathHelper.Clamp((0.88f - soft) / 0.45f, 0f, 1f);
            float bevel = MathHelper.Clamp((SampleBilinear(in mask, gx + 0.45f, gy + 0.45f)
                                          - SampleBilinear(in mask, gx - 0.45f, gy - 0.45f)) * 0.14f, -0.10f, 0.12f);
            float shade = MathHelper.Clamp(1f - 0.30f * rim + bevel, 0.55f, 1.12f);

            int sx = src.X + ((x + grainOx) % Size);
            int sy = src.Y + ((y + grainOy) % Size);
            var g = atlasPixels[sy * stride + sx];
            byte v = (byte)Math.Clamp((int)(g.R * shade), 0, 255);
            pixels[y * Size + x] = new Color(v, v, v) * a;   // premultiplied
        }

        var tex = new Texture2D(device, Size, Size);
        tex.SetData(pixels);
        return tex;
    }

    private static float SampleBilinear(in ClodShapeMask mask, float gx, float gy)
    {
        float fx = gx - 0.5f, fy = gy - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        float v00 = mask.Get(x0,     y0)     ? 1f : 0f;
        float v10 = mask.Get(x0 + 1, y0)     ? 1f : 0f;
        float v01 = mask.Get(x0,     y0 + 1) ? 1f : 0f;
        float v11 = mask.Get(x0 + 1, y0 + 1) ? 1f : 0f;
        return MathHelper.Lerp(MathHelper.Lerp(v00, v10, tx), MathHelper.Lerp(v01, v11, tx), ty);
    }

    private static float SampleSmoothDensity(in ClodShapeMask mask, float gx, float gy)
    {
        float sum = 0f;
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
            sum += SampleBilinear(in mask, gx + dx * 0.7f, gy + dy * 0.7f);
        return sum / 9f;
    }
}

// The ball's sprite: the material's clod texture (masked to the smoothed CA silhouette
// when present) scaled so its area-equivalent radius matches `Radius`, tinted by material,
// spinning in lockstep with the collision polygon. Falls back to the vector Pose when the
// textures aren't built (tests, missing assets).
public sealed class MassOrbSprite : Sprite
{
    public TileType      Type;
    public float         Radius = 5f;
    public float         Spin;        // rad/s, render-only fallback when caller doesn't drive Rotation
    public ClodShapeMask ShapeMask;

    // Radius the fallback Pose was authored at, so Scale maps radius → pose scale.
    private readonly float _poseRadius;

    public MassOrbSprite(TileType type, Pose fallback, float poseRadius)
    {
        Type        = type;
        Pose        = fallback;
        _poseRadius = MathF.Max(1e-3f, poseRadius);
    }

    public override void Update(float dt) => Rotation += Spin * dt;

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        var tex = MassOrbTextures.ForShape(Type, in ShapeMask, out float eqRadiusPx);
        if (tex == null)
        {
            Scale = Radius / _poseRadius;
            base.Draw(ctx);
            return;
        }
        float scale = Radius / MathF.Max(1f, eqRadiusPx);
        ctx.SpriteBatch.Draw(tex, Position, null, HitFlashTracker.Whiten(Tint, Flash), Rotation,
            new Vector2(MassOrbTextures.Size * 0.5f, MassOrbTextures.Size * 0.5f),
            scale, SpriteEffects.None, 0f);
    }
}
