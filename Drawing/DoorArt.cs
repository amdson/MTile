using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Code-built art for a StagePortal doorway: a dark opening inset in a block face of the
// game's own materials. Pure: (state, opening rect) -> flat-coloured triangles, so the
// renderer draws it through DrawContext.FillTriangles and a test can dump the same
// triangles for an offline look (DoorArtDumpTests). No textures, no time: a door is still.
//
//   Wood  — a free-standing door: a plank face (half-tile boards, staggered joints) round a
//           post-and-lintel frame of darker wood.
//   Dirt  — a door against / inside earth: a rounded earthen mound with a shadowed lip,
//           speckled with darker clods and a few pebbles.
//   Sealed (either material) — the same frame with the opening boarded shut.
//
// Inside an open door: near-black depth. Inner side walls (left lit a little more than the
// right), a shadowed ceiling, a back wall that darkens toward its centre, and a lighter
// threshold strip at the floor.
public enum DoorMaterial : byte { Wood, Dirt }

public struct DoorArtState
{
    public DoorMaterial Material;
    public bool   Sealed;
    public int    Seed;        // per-door variation (dirt outline jitter, speckles, plank joints)
    public Color  Wood;        // posts / lintel / braces
    public Color  Planks;      // plank face / boards
    public Color  Dirt;        // earthen surround
    public Color  Stone;       // pebbles
    public float  Brightness;  // terrain light multiplier, 1 = unlit
}

public static class DoorArt
{
    public const int MaxTriangles = 192;

    // Inner-wall depths (px) at the opening's sides / top / floor.
    private const float SideDepth = 5f, CeilDepth = 4f, FloorDepth = 3f;

    public static int Build(in DoorArtState s, BoundingBox o, Span<Vector2> verts, Span<Color> colors)
    {
        var b = new Builder(verts, colors, s.Brightness <= 0f ? 1f : s.Brightness);
        if (s.Material == DoorMaterial.Dirt) DirtSurround(ref b, in s, o);
        else                                 WoodSurround(ref b, in s, o);
        Interior(ref b, in s, o);
        if (s.Material == DoorMaterial.Dirt) DirtLip(ref b, in s, o);
        else                                 WoodFrame(ref b, in s, o);
        if (s.Sealed) Boards(ref b, in s, o);
        return b.Count;
    }

    // ── Interior ─────────────────────────────────────────────────────────────────

    private static void Interior(ref Builder b, in DoorArtState s, BoundingBox o)
    {
        Color tint = s.Material == DoorMaterial.Dirt ? s.Dirt : s.Wood;
        Color voidC = Mul(tint, 0.13f);
        b.Rect(o.Left, o.Top, o.Right, o.Bottom, voidC);

        float bl = o.Left + SideDepth, br = o.Right - SideDepth;
        float bt = o.Top + CeilDepth,  bb = o.Bottom - FloorDepth;
        // Inner walls: perspective quads from the opening's edge to the back wall.
        b.Quad(new(o.Left, o.Top), new(bl, bt), new(bl, bb), new(o.Left, o.Bottom), Mul(tint, 0.38f));
        b.Quad(new(o.Right, o.Top), new(br, bt), new(br, bb), new(o.Right, o.Bottom), Mul(tint, 0.22f));
        b.Quad(new(o.Left, o.Top), new(o.Right, o.Top), new(br, bt), new(bl, bt), Mul(tint, 0.09f));
        b.Quad(new(o.Left, o.Bottom), new(o.Right, o.Bottom), new(br, bb), new(bl, bb), Mul(tint, 0.50f));
        // Back wall, darker toward its centre.
        b.Rect(bl, bt, br, bb, Mul(tint, 0.12f));
        b.Rect(bl + 3f, bt + 4f, br - 3f, bb - 3f, Mul(tint, 0.07f));
        b.Rect(bl + 6f, bt + 9f, br - 6f, bb - 7f, new Color(3, 2, 2));
        // Threshold: a lighter strip across the floor at the opening's mouth.
        Color sill = s.Material == DoorMaterial.Dirt ? Mul(s.Dirt, 0.85f) : s.Planks;
        b.Rect(o.Left - 1f, o.Bottom - 2f, o.Right + 1f, o.Bottom, sill);
        b.Rect(o.Left, o.Bottom - 3f, o.Right, o.Bottom - 2f, Mul(sill, 0.55f));
    }

    // ── Wood ─────────────────────────────────────────────────────────────────────

    private const float FaceSide = 7f, FaceTop = 8f, PlankH = 5.5f;

    private static void WoodSurround(ref Builder b, in DoorArtState s, BoundingBox o)
    {
        float l = o.Left - FaceSide, r = o.Right + FaceSide, t = o.Top - FaceTop, bot = o.Bottom;
        Color edge = Mul(s.Wood, 0.55f);
        b.Rect(l - 1f, t - 1f, r + 1f, bot, edge);                 // outline
        b.Rect(l, t, r, bot, s.Planks);
        // Boards: horizontal seams every half tile, staggered end joints, a lighter top edge.
        int row = 0;
        for (float y = t; y < bot - 0.5f; y += PlankH, row++)
        {
            float y1 = MathF.Min(y + PlankH, bot);
            b.Rect(l, y, r, y + 1f, Lerp(s.Planks, Color.White, 0.12f));
            if (y1 < bot) b.Rect(l, y1 - 1f, r, y1, Mul(s.Planks, 0.72f));
            // Two end joints per board, offset by row and seed.
            float span = r - l;
            float j0 = l + span * Frac(0.23f + 0.37f * row + 0.11f * (s.Seed & 7));
            float j1 = l + span * Frac(0.71f + 0.37f * row + 0.11f * (s.Seed & 7));
            Joint(ref b, j0, l, r, y, y1, Mul(s.Planks, 0.68f));
            Joint(ref b, j1, l, r, y, y1, Mul(s.Planks, 0.68f));
        }
        // A darker cap board along the top.
        b.Rect(l - 1f, t - 2f, r + 1f, t + 1f, Mul(s.Wood, 0.85f));
    }

    private static void Joint(ref Builder b, float jx, float l, float r, float y, float y1, Color c)
    {
        if (jx > l + 1f && jx < r - 1f) b.Rect(jx, y + 1f, jx + 1f, y1 - 1f, c);
    }

    private static void WoodFrame(ref Builder b, in DoorArtState s, BoundingBox o)
    {
        const float post = 3f, lintel = 4f;
        Color w = s.Wood, dark = Mul(s.Wood, 0.6f), light = Lerp(s.Wood, Color.White, 0.18f);
        // Posts.
        b.Rect(o.Left - post, o.Top - 1f, o.Left, o.Bottom, w);
        b.Rect(o.Right, o.Top - 1f, o.Right + post, o.Bottom, w);
        b.Rect(o.Left - post, o.Top - 1f, o.Left - post + 1f, o.Bottom, light);
        b.Rect(o.Left - 1f, o.Top, o.Left, o.Bottom, dark);
        b.Rect(o.Right, o.Top, o.Right + 1f, o.Bottom, light);
        b.Rect(o.Right + post - 1f, o.Top - 1f, o.Right + post, o.Bottom, dark);
        // Lintel, overhanging the posts.
        b.Rect(o.Left - post - 1f, o.Top - lintel, o.Right + post + 1f, o.Top, w);
        b.Rect(o.Left - post - 1f, o.Top - lintel, o.Right + post + 1f, o.Top - lintel + 1f, light);
        b.Rect(o.Left - post - 1f, o.Top - 1f, o.Right + post + 1f, o.Top, dark);
    }

    // ── Dirt ─────────────────────────────────────────────────────────────────────

    private const int MoundPoints = 11;

    private static void DirtSurround(ref Builder b, in DoorArtState s, BoundingBox o)
    {
        // A mound: an arch polyline over the opening, fanned from the floor centre.
        float cx = o.CenterX, w = o.Width * 0.5f + 8f, top = o.Top - 9f, bot = o.Bottom;
        Span<Vector2> arc = stackalloc Vector2[MoundPoints];
        for (int i = 0; i < MoundPoints; i++)
        {
            float a = MathF.PI * i / (MoundPoints - 1);           // 0 = right foot, pi = left foot
            float jitter = 1.6f * (Hash(s.Seed, i) - 0.5f);
            float rx = w + jitter, ry = (bot - top) + jitter;
            // Squarer than an ellipse, so the sides stand up like a bank.
            float c = MathF.Cos(a), sn = MathF.Sin(a);
            float px = MathF.Sign(c) * MathF.Pow(MathF.Abs(c), 0.6f) * rx;
            float py = MathF.Pow(sn, 0.45f) * ry;
            arc[i] = new Vector2(cx + px, bot - py);
        }
        arc[0].Y = bot; arc[MoundPoints - 1].Y = bot;
        var hub = new Vector2(cx, bot);
        Color edge = Mul(s.Dirt, 0.6f);
        // Darker rim first (grown 1.5 px), then the face.
        for (int i = 0; i < MoundPoints - 1; i++)
            b.Tri(hub, Grow(arc[i], hub, 1.5f), Grow(arc[i + 1], hub, 1.5f), edge);
        for (int i = 0; i < MoundPoints - 1; i++)
            b.Tri(hub, arc[i], arc[i + 1], s.Dirt);
        // Speckles: darker clods, lighter grains, a few pebbles in the band round the opening.
        for (int k = 0; k < 14; k++)
        {
            float u = Hash(s.Seed, 100 + k), v = Hash(s.Seed, 200 + k);
            int side = k % 3;   // 0 left bank, 1 right bank, 2 over the top
            Vector2 p = side switch
            {
                0 => new(o.Left - 2f - u * 6f, o.Top + v * (o.Height - 3f)),
                1 => new(o.Right + 2f + u * 6f, o.Top + v * (o.Height - 3f)),
                _ => new(o.Left - 2f + u * (o.Width + 4f), o.Top - 2f - v * 6f),
            };
            float sz = 1f + Hash(s.Seed, 300 + k) * 1.4f;
            Color c = (k % 5) switch
            {
                0 => s.Stone,
                1 or 3 => Lerp(s.Dirt, Color.White, 0.14f),
                _ => Mul(s.Dirt, 0.74f),
            };
            b.Rect(p.X, p.Y, p.X + sz, p.Y + sz * 0.8f, c);
        }
    }

    private static void DirtLip(ref Builder b, in DoorArtState s, BoundingBox o)
    {
        // Round the opening's top corners with earth, then a shadowed lip round the edge.
        const float cut = 5f;
        b.Tri(new(o.Left, o.Top), new(o.Left + cut, o.Top), new(o.Left, o.Top + cut), s.Dirt);
        b.Tri(new(o.Right, o.Top), new(o.Right - cut, o.Top), new(o.Right, o.Top + cut), s.Dirt);
        Color lip = Mul(s.Dirt, 0.55f);
        b.Quad(new(o.Left + cut, o.Top), new(o.Right - cut, o.Top), new(o.Right - cut, o.Top + 1.5f), new(o.Left + cut, o.Top + 1.5f), lip);
        b.Quad(new(o.Left, o.Top + cut), new(o.Left + cut, o.Top), new(o.Left + cut + 1f, o.Top + 1.2f), new(o.Left + 1.2f, o.Top + cut + 1f), lip);
        b.Quad(new(o.Right, o.Top + cut), new(o.Right - cut, o.Top), new(o.Right - cut - 1f, o.Top + 1.2f), new(o.Right - 1.2f, o.Top + cut + 1f), lip);
        b.Rect(o.Left, o.Top + cut, o.Left + 1.5f, o.Bottom - 2f, lip);
        b.Rect(o.Right - 1.5f, o.Top + cut, o.Right, o.Bottom - 2f, Mul(s.Dirt, 0.45f));
    }

    // ── Sealed ───────────────────────────────────────────────────────────────────

    private static readonly float[] BoardRows = { 0.12f, 0.36f, 0.60f, 0.84f };

    private static void Boards(ref Builder b, in DoorArtState s, BoundingBox o)
    {
        const float h = 6.5f;
        Color face = s.Planks, edge = Mul(s.Planks, 0.62f), nail = Mul(s.Wood, 0.35f);
        for (int i = 0; i < BoardRows.Length; i++)
        {
            float cy = o.Top + o.Height * BoardRows[i];
            float tilt = (Hash(s.Seed, 400 + i) - 0.5f) * 3f;   // px of rise across the board
            float l = o.Left - 2f, r = o.Right + 2f;
            var a  = new Vector2(l, cy - h * 0.5f + tilt);
            var c  = new Vector2(r, cy - h * 0.5f - tilt);
            var d  = new Vector2(r, cy + h * 0.5f - tilt);
            var e  = new Vector2(l, cy + h * 0.5f + tilt);
            b.Quad(a - new Vector2(0, 0.8f), c - new Vector2(0, 0.8f), d + new Vector2(0, 0.8f), e + new Vector2(0, 0.8f), edge);
            b.Quad(a, c, d, e, face);
            b.Quad(a, c, c + new Vector2(0, 1f), a + new Vector2(0, 1f), Lerp(face, Color.White, 0.15f));
            b.Rect(l + 2f, cy - 0.8f + tilt * 0.8f, l + 3.2f, cy + 0.4f + tilt * 0.8f, nail);
            b.Rect(r - 3.2f, cy - 0.8f - tilt * 0.8f, r - 2f, cy + 0.4f - tilt * 0.8f, nail);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    private ref struct Builder
    {
        private readonly Span<Vector2> _v;
        private readonly Span<Color>   _c;
        private readonly float _light;
        public int Count;

        public Builder(Span<Vector2> v, Span<Color> c, float light) { _v = v; _c = c; _light = light; Count = 0; }

        public void Tri(Vector2 a, Vector2 b, Vector2 c, Color col)
        {
            if (Count >= _c.Length || Count * 3 + 2 >= _v.Length) return;
            _v[Count * 3] = a; _v[Count * 3 + 1] = b; _v[Count * 3 + 2] = c;
            _c[Count] = _light >= 0.999f ? col : Mul(col, _light);
            Count++;
        }

        public void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color col) { Tri(a, b, c, col); Tri(a, c, d, col); }

        public void Rect(float l, float t, float r, float bot, Color col)
            => Quad(new(l, t), new(r, t), new(r, bot), new(l, bot), col);
    }

    private static Color Mul(Color c, float k)
        => new((byte)Math.Clamp(c.R * k, 0f, 255f), (byte)Math.Clamp(c.G * k, 0f, 255f), (byte)Math.Clamp(c.B * k, 0f, 255f), c.A);

    private static Color Lerp(Color a, Color b, float t) => Color.Lerp(a, b, t);

    private static Vector2 Grow(Vector2 p, Vector2 from, float by)
    {
        var d = p - from;
        float len = d.Length();
        return len < 1e-3f ? p : p + d / len * by;
    }

    private static float Frac(float x) => x - MathF.Floor(x);

    // Deterministic 0..1 hash (render-only variation; no RNG state).
    private static float Hash(int seed, int i)
    {
        unchecked
        {
            uint h = (uint)seed * 0x9E3779B1u ^ (uint)i * 0x85EBCA77u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
