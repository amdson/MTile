using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The look of the absorb heal (Character/Action/AbsorbAction.cs). Art direction by Gemini,
// 2026-12-22: the ground itself carries it, no circle and no boxes.
//
//   wind-up — every claimed block cracks along its own fracture (TileFracture), starting at the
//             face nearest the player, with sap light in the cracks; one ink-and-jade contour
//             runs round the whole claimed patch, which is the crater to come. Sap streams from
//             the blocks to the chest. How close it is: the cracks and the light on the chest
//             go from jade to hot sap, and in the last tenth the cracks open a little.
//             They are hairlines the light barely shows through (user), not a drawn pattern.
//   payoff  — the blocks' real painted fragments pop up and whip into the chest, turning to
//             light on the way; one flash, a few motes.
//   broken off — the light dies and the cracks close again, in BreakSeconds.
//
// Render-only. It reads AbsorbState once per stepped frame and keeps its own clocks, so
// the payoff plays out whatever the player does the moment it is paid.
// Two layers: DrawGround (alpha, over the terrain and under the characters, called by
// ChunkRenderer.DrawOverlays) and DrawGlow (light, over everything, called by Game1).
public sealed class AbsorbRenderer
{
    private static readonly Color Ink     = new(30, 36, 32);
    private static readonly Color Emerald = new(28, 86, 62);
    private static readonly Color Jade    = new(66, 176, 118);
    private static readonly Color Sap     = AbsorbAction.Glow;
    private static readonly Color Ash     = new(96, 114, 98);

    private const float BreakSeconds = 0.22f;
    private const float PopSeconds   = 0.06f;   // fragments lift out of the ground
    private const float FlySeconds   = 0.18f;   // and fly in
    private const float FarDelay     = 0.05f;   // the farthest block leaves this much later
    private const float HitTime      = 0.20f;   // when the flash on the chest peaks
    private const float RipSeconds   = 0.65f;   // all of it, light on the chest included
    private const int   N            = AbsorbAction.CellCount;

    private sealed class Track
    {
        public int     Start = int.MinValue;    // AbsorbState.StartFrame of the wind-up being shown
        public float   Show;                    // 1 winding up, runs to 0 when broken off
        public float   Rip = -1f;               // seconds since the payoff, -1 = none
        public bool    Hit;                     // the motes at HitTime have been spawned
        public float   Progress, Fill, Flow, NextFrac;
        public int     Next = -1;
        public Vector2 Origin, Chest, Feet;
        public readonly float[]    Age   = new float[N];      // seconds since claimed, -1 = not claimed
        public readonly TileType[] Type  = new TileType[N];
        public readonly float[]    Shade = new float[N];
        public readonly Point[]    Cell  = new Point[N];
        public readonly bool[]     Wall  = new bool[N * 4];   // at the payoff: solid ground beyond this side

        public void Clear()
        {
            Show = 0f; Rip = -1f; Hit = false; Progress = Fill = Flow = NextFrac = 0f; Next = -1;
            Array.Fill(Age, -1f);
            Array.Fill(Shade, 1f);
        }
    }

    private readonly List<Track> _tracks = new();
    private readonly Random _rng = new(7);
    public bool ReducedFlashes { get; set; }

    public bool Active
    {
        get
        {
            foreach (var t in _tracks) if (t.Show > 0f || t.Rip >= 0f) return true;
            return false;
        }
    }

    public void Clear()
    {
        foreach (var t in _tracks) { t.Clear(); t.Start = int.MinValue; }
    }

    // Was the block at this spot torn out by an absorb just now? Its fragments are drawn here, so
    // the ordinary tile-break debris is left out.
    public bool Ate(Vector2 pos)
    {
        var cell = new Point((int)MathF.Floor(pos.X / Chunk.TileSize), (int)MathF.Floor(pos.Y / Chunk.TileSize));
        foreach (var t in _tracks)
        {
            if (t.Rip < 0f || t.Rip > 0.1f) continue;
            for (int i = 0; i < N; i++) if (t.Age[i] >= 0f && t.Cell[i] == cell) return true;
        }
        return false;
    }

    // Once per rendered frame that stepped the sim; `dt` is sim time.
    public void Update(Simulation sim, float dt, CharacterAnimator primary, List<CharacterAnimator> secondary,
                       float scale, ParticleSystem ps)
    {
        Step(0, sim.Player, primary, sim.Chunks, dt, scale, ps);
        for (int i = 0; i < sim.SecondaryPlayers.Count; i++)
            Step(i + 1, sim.SecondaryPlayers[i].Player, i < secondary.Count ? secondary[i] : null, sim.Chunks, dt, scale, ps);
    }

    private void Step(int index, PlayerCharacter p, CharacterAnimator anim, ChunkMap chunks, float dt, float scale, ParticleSystem ps)
    {
        while (_tracks.Count <= index) { var n = new Track(); n.Clear(); _tracks.Add(n); }
        var t = _tracks[index];
        t.Chest = p.Body.Position;
        if (anim != null) anim.TryDrawnBoneOrigin("chest", AttackGlowSystem.RigRoot(p, anim, scale), anim.DisplayFacing, out t.Chest);
        t.Feet = new Vector2(p.Body.Position.X, p.Body.Bounds.Bottom);

        var  heal   = p.Abilities.Absorb;
        bool acting = p.IsAlive && heal.On && heal.Progress > 0f;
        if (acting && !heal.Gulped)
        {
            if (t.Start != heal.StartFrame) { t.Clear(); t.Start = heal.StartFrame; }
            t.Show     = 1f;
            t.Progress = heal.Progress;
            t.Fill     = heal.Fill;
            t.Origin   = heal.Origin;
            t.Next     = heal.Next;
            t.NextFrac = heal.NextFrac;
            t.Flow    += dt * MathHelper.Lerp(0.9f, 2.2f, t.Progress);
            for (int i = 0; i < N; i++)
            {
                bool taken = AbsorbAction.IsTaken(in heal, i);
                if (!taken) t.Age[i] = -1f;
                if (!taken && i != t.Next) continue;
                Remember(t, in heal, i, chunks);
                if (!taken) continue;
                if (t.Age[i] < 0f) { t.Age[i] = 0f; Chips(ps, t, i); }
                else t.Age[i] += dt;
            }
        }
        else if (acting && t.Rip < 0f && t.Start == heal.StartFrame)
        {
            // The last block is claimed on the very frame it goes, so its type is the one
            // remembered while it was next.
            for (int i = 0; i < N; i++)
                if (AbsorbAction.IsTaken(in heal, i) && t.Age[i] < 0f)
                {
                    t.Age[i] = 0f;
                    if (i != t.Next) Remember(t, in heal, i, null);
                }
            for (int i = 0; i < N * 4; i++)
                t.Wall[i] = t.Age[i / 4] >= 0f && chunks.GetCellState(t.Cell[i / 4].X + SideX(i & 3), t.Cell[i / 4].Y + SideY(i & 3)) == TileState.Solid;
            t.Rip = 0f; t.Hit = false; t.Show = 0f; t.Progress = 1f; t.Fill = heal.Fill; t.Next = -1;
            Grit(ps, t);
        }
        else if (t.Rip < 0f && t.Show > 0f)
        {
            if (t.Show >= 1f) Sag(ps, t);
            t.Show = MathF.Max(0f, t.Show - dt / BreakSeconds);
        }

        if (t.Rip < 0f) return;
        t.Rip += dt;
        if (!t.Hit && t.Rip >= HitTime) { t.Hit = true; Motes(ps, t); }
        if (t.Rip >= RipSeconds) t.Clear();
    }

    private static void Remember(Track t, in AbsorbState heal, int i, ChunkMap chunks)
    {
        var (x, y) = AbsorbAction.Cell(in heal, i);
        t.Cell[i] = new Point(x, y);
        t.Type[i] = chunks != null ? chunks.GetCellType(x, y) : TileType.Dirt;
    }

    // ── Over the terrain, under the characters ──────────────────────────────────
    internal void DrawGround(in CellOverlayRenderer overlay, PrimitiveBatch batch, TerrainLightField light)
    {
        foreach (var t in _tracks)
        {
            if (t.Rip >= 0f) { Fragments(t, in overlay, glow: false); overlay.Plain(); continue; }
            if (t.Show <= 0f) continue;
            for (int i = 0; i < N; i++)
                if (t.Age[i] >= 0f || i == t.Next) t.Shade[i] = light.ShadeAt(t.Cell[i].X, t.Cell[i].Y);

            for (int i = 0; i < N; i++)
                if (t.Age[i] >= 0f) Contour(batch, t, i, wash: true, t.Show);
            var   core = Color.Lerp(Ash, Heat(t.Progress), t.Show);
            float hot  = Smooth((t.Progress - 0.25f) / 0.75f);
            for (int i = 0; i < N; i++)
            {
                float grow = Crack(t, i);
                if (grow <= 0f) continue;
                // Hairlines: the block's own colour gone dark, and a thread of light down in it.
                float w    = CrackWidth(t);
                var   rock = TilePalette.BaseColor(t.Type[i]);
                var   dark = Color.Lerp(rock, Color.Black, 0.78f - 0.42f * rock.G / 255f);   // less on snow
                Cracks(batch, t, i, grow, w,         dark * (0.34f * t.Show));
                Cracks(batch, t, i, grow, w * 0.45f, core * (MathHelper.Lerp(0.18f, 0.34f, hot) * t.Show), patchy: true);
            }
            for (int i = 0; i < N; i++)
                if (t.Age[i] >= 0f) Contour(batch, t, i, wash: false, t.Show);
        }
    }

    // ── Light, over everything ──────────────────────────────────────────────────
    public void DrawGlow(PrimitiveBatch batch, Matrix camera)
    {
        if (!Active) return;
        batch.Begin(camera);
        var overlay = new CellOverlayRenderer(batch, camera.M11, null, null);
        foreach (var t in _tracks)
        {
            if (t.Rip >= 0f) Payoff(batch, t, in overlay);
            else if (t.Show > 0f) WindUp(batch, t);
        }
        batch.End();
    }

    private void WindUp(PrimitiveBatch batch, Track t)
    {
        float lit  = t.Show * t.Show;
        float hot  = Smooth((t.Progress - 0.25f) / 0.65f);
        float last = Smooth((t.Progress - 0.9f) / 0.1f);
        var   heat = Heat(t.Progress);
        for (int i = 0; i < N; i++)
        {
            float grow = Crack(t, i);
            if (grow <= 0f) continue;
            // Lit from inside: a soft light along the cracks. DrawGround paints the cracks themselves.
            float flash = t.Age[i] >= 0f ? 0.5f * (1f - Smooth(t.Age[i] / 0.18f)) : 0f;
            float beat  = 0.85f + 0.15f * MathF.Sin(t.Flow * MathHelper.TwoPi * 1.5f + i);
            float w     = CrackWidth(t);
            Cracks(batch, t, i, grow, w * 5f, Light(heat, lit * (0.03f + 0.07f * hot + 0.09f * last + 0.10f * flash) * beat), soft: true, patchy: true);
        }

        for (int i = 0; i < N; i++)
        {
            if (t.Age[i] < 0.1f || (i & 1) != 0) continue;     // every other block: enough to see where it goes
            float phase = t.Flow + Hash(t, i, 3);
            phase -= MathF.Floor(phase);
            Stream(batch, t, i, phase, heat, lit * (0.45f + 0.35f * hot));
        }

        // On the chest: grows with progress, then draws in just before the payoff.
        float size = MathHelper.Lerp(3f, 11f, t.Progress * t.Progress) * (0.65f + 0.35f * t.Fill);
        size = MathHelper.Lerp(size, size * 0.6f, last);
        float a = lit * MathHelper.Lerp(0.12f, 0.6f, t.Progress * t.Progress) + 0.25f * last * lit;
        Disc(batch, t.Chest, size * 1.8f, 1f, Light(heat, a * 0.6f));
        Disc(batch, t.Chest, size * 0.7f, 1f, Light(Sap, a));
        Disc(batch, t.Feet, MathHelper.Lerp(8f, 22f, t.Progress), 0.38f, Light(heat, lit * MathHelper.Lerp(0.12f, 0.45f, t.Progress)));
    }

    private void Payoff(PrimitiveBatch batch, Track t, in CellOverlayRenderer overlay)
    {
        Fragments(t, in overlay, glow: true);
        // The rim of the crater stays lit a moment.
        float rim = 1f - Smooth(t.Rip / 0.3f);
        if (rim > 0f)
            for (int i = 0; i < N; i++)
                if (t.Age[i] >= 0f) Contour(batch, t, i, wash: false, rim * 0.5f, light: true);

        float power = 0.65f + 0.35f * t.Fill;
        float flash = (ReducedFlashes ? 0.45f : 1f) * Smooth((t.Rip - 0.12f) / (HitTime - 0.12f)) * (1f - Smooth((t.Rip - HitTime) / 0.14f));
        Disc(batch, t.Chest, 26f * power, 1f, Light(Sap, 0.4f * flash));
        Disc(batch, t.Chest, 11f * power, 1f, Light(Sap, 0.4f * flash));
        float held = 1f - Smooth((t.Rip - 0.1f) / 0.12f);
        Disc(batch, t.Chest, 11f * power, 1f, Light(Sap, 0.35f * held));
        float after = Smooth((t.Rip - HitTime) / 0.05f) * (1f - Smooth((t.Rip - HitTime) / (RipSeconds - HitTime)));
        Disc(batch, t.Chest, MathHelper.Lerp(8f, 15f, after), 1f, Light(Jade, 0.45f * after));
    }

    // The torn-out blocks. Painted stone and earth while they lift, light by the time they land.
    private static void Fragments(Track t, in CellOverlayRenderer overlay, bool glow)
    {
        if (t.Rip >= PopSeconds + FlySeconds + FarDelay) return;
        float far = 1f;
        for (int i = 0; i < N; i++) if (t.Age[i] >= 0f) far = MathF.Max(far, Vector2.Distance(Middle(t.Cell[i]), t.Origin));
        for (int i = 0; i < N; i++)
        {
            if (t.Age[i] < 0f) continue;
            var   tile = Tile(t, i);
            float age  = t.Rip - FarDelay * Vector2.Distance(tile.Center, t.Origin) / far;
            float pop  = MathHelper.Clamp(t.Rip / PopSeconds, 0f, 1f);     // all of it parts at once
            pop = 1f - (1f - pop) * (1f - pop);
            for (int k = 0; k < tile.Pattern.Pieces.Length; k++)
            {
                float fly = MathHelper.Clamp((age - PopSeconds * 0.7f) / (FlySeconds * (0.85f + 0.15f * tile.Sample(k + 5))), 0f, 1f);
                if (fly >= 1f) continue;
                fly *= fly;
                float bright = Smooth((fly - 0.15f) / 0.5f);
                var home  = tile.World(tile.Pattern.Pieces[k].Center);
                var up    = home + (home - tile.Center) * 0.5f * pop + new Vector2(0f, -(3f + 4f * tile.Sample(k + 30)) * pop);
                var to    = t.Chest - up;
                var side  = new Vector2(-to.Y, to.X) * ((tile.Sample(k + 60) - 0.5f) * 0.9f);
                var at    = Curve(up, (up + t.Chest) * 0.5f + side + new Vector2(0f, -6f), t.Chest, fly);
                float spin  = (tile.Sample(k + 18) - 0.5f) * (pop * 0.7f + fly * 5f);
                float scale = MathHelper.Lerp(1f, 0.3f, fly);
                if (glow)
                {
                    if (bright > 0f) overlay.Fragment(tile, k, at, spin, scale, Light(Color.Lerp(Jade, Sap, bright), (0.18f + 0.14f * t.Fill) * bright * (1f - Smooth((fly - 0.7f) / 0.3f))));
                }
                else if (bright < 1f)
                    overlay.Fragment(tile, k, at, spin, scale, t.Cell[i].X, t.Cell[i].Y, t.Type[i], t.Shade[i], 1f - bright);
            }
        }
    }

    // One drop of sap on its way from a block to the chest, with a tail.
    private static void Stream(PrimitiveBatch batch, Track t, int i, float phase, Color color, float alpha)
    {
        var from = Middle(t.Cell[i]) + new Vector2(Hash(t, i, 11) - 0.5f, Hash(t, i, 12) - 0.5f) * 8f;
        var to   = t.Chest - from;
        var ctrl = (from + t.Chest) * 0.5f + new Vector2(-to.Y, to.X) * ((Hash(t, i, 13) - 0.5f) * 0.6f) + new Vector2(0f, -10f);
        float fade = Smooth(phase / 0.15f) * (1f - Smooth((phase - 0.88f) / 0.12f));
        const int Segs = 10;
        static float Ease(float p) => MathHelper.Lerp(p, p * p, 0.35f);
        for (int k = 0; k < Segs; k++)
        {
            float u0 = k / (float)Segs, u1 = (k + 1) / (float)Segs;
            float p0 = MathF.Max(0f, phase - 0.4f * (1f - u0)), p1 = MathF.Max(0f, phase - 0.4f * (1f - u1));
            if (p1 <= p0) continue;
            Stroke(batch, Curve(from, ctrl, t.Chest, Ease(p0)), Curve(from, ctrl, t.Chest, Ease(p1)),
                   0.9f * u0, 0.9f * u1, Light(color, alpha * fade * u0), Light(color, alpha * fade * u1));
        }
        Disc(batch, Curve(from, ctrl, t.Chest, Ease(phase)), 2.4f, 1f, Light(color, alpha * fade));
    }

    // How far a block's cracks have grown. While it is being claimed they creep in; once it is
    // claimed they run on with the whole wind-up. Broken off, they close again.
    private static float Crack(Track t, int i)
    {
        if (t.Age[i] < 0f) return i == t.Next ? 0.4f * t.NextFrac * t.Show : 0f;
        float snap = 1f - MathHelper.Clamp(t.Age[i] / 0.14f, 0f, 1f);
        return (MathHelper.Lerp(0.62f, 0.4f, snap * snap * snap) + 0.38f * Smooth((t.Progress - 0.3f) / 0.6f))
             * MathHelper.Lerp(0.78f, 1.05f, Hash(t, i, 31)) * t.Show;
    }

    private static float CrackWidth(Track t)      // px, at the root
        => MathHelper.Lerp(0.75f, 0.95f, t.Progress) + 0.35f * Smooth((t.Progress - 0.9f) / 0.1f);

    // Every block leaves out a few limbs of its fracture, so the patch does not read as one stamp
    // repeated. Limb: the branch each one grows from, so nothing is left hanging in mid-block.
    private static readonly int[] Limb = { -1, 0, 0, 0, 1, 0, 0, 2, 1, 3 };
    private static bool Bare(Track t, int i, int n) => n > 0 && Hash(t, i, 40 + n) < 0.3f;

    // `patchy`: light that shows through in some places and not in others, drifting along the crack.
    private static void Cracks(PrimitiveBatch batch, Track t, int i, float grow, float width, Color color, bool soft = false, bool patchy = false)
    {
        var tile = Tile(t, i);
        for (int n = 0; n < tile.Pattern.Branches.Length; n++)
        {
            var b = tile.Pattern.Branches[n];
            if (grow <= b.Start || Bare(t, i, n) || (Limb[n] > 0 && Bare(t, i, Limb[n]))) continue;
            float end = MathF.Min(1f, (grow - b.Start) / b.Duration) * (b.Points.Length - 1);
            float drift = Hash(t, i, 60 + n) * MathHelper.TwoPi + t.Flow * 1.6f;
            float Patch(float s) => patchy ? 0.1f + 0.9f * Smooth(0.5f + 0.75f * MathF.Sin(drift - s * 1.1f)) : 1f;
            float Half(float s) => 0.5f * width * b.Width * (1f - 0.55f * s / end) * MathHelper.Clamp((end - s) * 1.8f, 0f, 1f);
            for (int k = 0; k < end; k++)
            {
                float u = MathF.Min(1f, end - k);
                var a = tile.World(b.Points[k]);
                Stroke(batch, a, Vector2.Lerp(a, tile.World(b.Points[k + 1]), u), Half(k), Half(k + u), color * Patch(k), color * Patch(k + u), soft);
            }
        }
    }

    // The claimed patch's outline: only the sides that face a block (or air) not claimed, a hand
    // wobble in the stroke, and an emerald wash fading inward from it.
    private static void Contour(PrimitiveBatch batch, Track t, int i, bool wash, float alpha, bool light = false)
    {
        var  cell = t.Cell[i];
        float T = Chunk.TileSize, x = cell.X * T, y = cell.Y * T;
        float ease = Smooth(t.Age[i] / 0.14f + (light ? 1f : 0f));
        for (int s = 0; s < 4; s++)
        {
            int dx = SideX(s), dy = SideY(s);
            if (Claimed(t, cell.X + dx, cell.Y + dy) || (light && !t.Wall[i * 4 + s])) continue;
            var a = s switch { 0 => new Vector2(x, y), 1 => new Vector2(x + T, y), 2 => new Vector2(x + T, y + T), _ => new Vector2(x, y + T) };
            var b = s switch { 0 => new Vector2(x + T, y), 1 => new Vector2(x + T, y + T), 2 => new Vector2(x, y + T), _ => new Vector2(x, y) };
            var inward = new Vector2(-dx, -dy);
            if (wash)
            {
                var c = Emerald * (0.36f * ease * alpha);
                batch.Quad(a, b, b + inward * 6f, a + inward * 6f, c, c, Color.Transparent, Color.Transparent);
                continue;
            }
            var prev = a;
            for (int k = 1; k <= 4; k++)
            {
                var next = Vector2.Lerp(a, b, k / 4f);
                if (k < 4) next += inward * ((Hash(t, i, 20 + s * 4 + k) - 0.35f) * 1.3f);
                if (light) Stroke(batch, prev, next, 0.8f, 0.8f, Light(Sap, alpha), Light(Sap, alpha));
                else
                {
                    var ink = Ink * (0.42f * ease * alpha);
                    var jade = Color.Lerp(Ash, Heat(t.Progress), t.Show) * (0.5f * ease * alpha);
                    Stroke(batch, prev, next, 0.55f, 0.55f, ink, ink);
                    Stroke(batch, prev, next, 0.2f, 0.2f, jade, jade);
                }
                prev = next;
            }
        }
    }

    private static int SideX(int s) => s == 1 ? 1 : s == 3 ? -1 : 0;   // top, right, bottom, left
    private static int SideY(int s) => s == 2 ? 1 : s == 0 ? -1 : 0;

    private static bool Claimed(Track t, int x, int y)
    {
        for (int i = 0; i < N; i++) if (t.Age[i] >= 0f && t.Cell[i].X == x && t.Cell[i].Y == y) return true;
        return false;
    }

    // ── Particles ───────────────────────────────────────────────────────────────
    private float R() => (float)_rng.NextDouble();

    private void Chips(ParticleSystem ps, Track t, int i)
    {
        for (int k = 0; k < 2; k++)
            Speck(ps, Middle(t.Cell[i]) + new Vector2(R() - 0.5f, R() - 0.5f) * 10f, new Vector2((R() - 0.5f) * 30f, -20f - 25f * R()),
                  70f, 0.35f + 0.15f * R(), Jade, 2.6f);
    }

    private void Sag(ParticleSystem ps, Track t)
    {
        for (int k = 0; k < 7; k++)
            Speck(ps, Vector2.Lerp(t.Chest, t.Feet, R()) + new Vector2((R() - 0.5f) * 18f, 0f), new Vector2((R() - 0.5f) * 20f, -8f), 110f, 0.4f, Ash, 2.6f);
    }

    private void Motes(ParticleSystem ps, Track t)
    {
        int n = 5 + (int)(7f * t.Fill);
        for (int k = 0; k < n; k++)
            Speck(ps, t.Chest + new Vector2((R() - 0.5f) * 16f, (R() - 0.5f) * 14f), new Vector2((R() - 0.5f) * 26f, -30f - 40f * R()),
                  -10f, 0.45f + 0.35f * R(), Sap, 3.6f);
    }

    // A little of the ground falls back; the rest went into the player.
    private void Grit(ParticleSystem ps, Track t)
    {
        for (int i = 0; i < N; i++)
        {
            if (t.Age[i] < 0f) continue;
            ref var p = ref ps.Spawn();
            p.Position     = Middle(t.Cell[i]) + new Vector2(R() - 0.5f, R() - 0.5f) * 10f;
            p.Velocity     = new Vector2((R() - 0.5f) * 50f, -40f - 40f * R());
            p.Acceleration = new Vector2(0f, 420f);
            p.MaxLife      = p.Life = 0.45f + 0.2f * R();
            p.StartColor   = Color.Lerp(TilePalette.BaseColor(t.Type[i]), Color.Black, 0.25f);
            p.EndColor     = p.StartColor * 0f;
            p.StartSize    = 1.6f + 1.2f * R();
            p.EndSize      = 1f;
            p.Rotation     = R() * MathHelper.TwoPi;
            p.AngularVelocity = (R() - 0.5f) * 12f;
            p.Kind         = ParticleKind.Square;
        }
    }

    private static void Speck(ParticleSystem ps, Vector2 pos, Vector2 vel, float gravity, float life, Color color, float size)
    {
        ref var p = ref ps.Spawn();
        p.Position = pos; p.Velocity = vel; p.Acceleration = new Vector2(0f, gravity);
        p.MaxLife = p.Life = life;
        p.StartColor = Light(color, 0.9f); p.EndColor = Color.Transparent;
        p.StartSize = size; p.EndSize = size * 0.4f;
        p.Kind = ParticleKind.Glow;
    }

    // ── Drawing helpers ─────────────────────────────────────────────────────────
    private static Color Heat(float progress) => Color.Lerp(Jade, Sap, Smooth((progress - 0.4f) / 0.6f));

    // Adds light instead of covering (premultiplied, zero alpha), so both layers' colours share a batch.
    private static Color Light(Color c, float a)
    {
        a = MathHelper.Clamp(a, 0f, 1f);
        return new Color((byte)(c.R * a), (byte)(c.G * a), (byte)(c.B * a), (byte)0);
    }

    // A tapered stroke. Hard: a quarter-pixel feather. Soft: fades from the middle to the edge.
    private static void Stroke(PrimitiveBatch batch, Vector2 a, Vector2 b, float ra, float rb, Color ca, Color cb, bool soft = false)
    {
        var n = new Vector2(a.Y - b.Y, b.X - a.X);
        float len = n.Length();
        if (len < 1e-4f || (ra <= 0f && rb <= 0f)) return;
        n /= len;
        float ia = soft ? 0f : ra, ib = soft ? 0f : rb, f = soft ? 0f : 0.22f;
        if (!soft) batch.Quad(a - n * ia, a + n * ia, b + n * ib, b - n * ib, ca, ca, cb, cb);
        batch.Quad(a + n * ia, a + n * (ra + f), b + n * (rb + f), b + n * ib, ca, Color.Transparent, Color.Transparent, cb);
        batch.Quad(a - n * ia, a - n * (ra + f), b - n * (rb + f), b - n * ib, ca, Color.Transparent, Color.Transparent, cb);
    }

    // Round light, full in the middle; `flat` squashes it onto the ground.
    private static void Disc(PrimitiveBatch batch, Vector2 c, float r, float flat, Color color)
    {
        if (r <= 0.1f || color == Color.Transparent) return;
        const int Segs = 24;
        var half = color * 0.35f;
        var squash = new Vector2(1f, flat);
        for (int k = 0; k < Segs; k++)
        {
            var d0 = Dir(k * MathHelper.TwoPi / Segs) * squash * r;
            var d1 = Dir((k + 1) * MathHelper.TwoPi / Segs) * squash * r;
            batch.Triangle(c, c + d0 * 0.45f, c + d1 * 0.45f, color, half, half);
            batch.Quad(c + d0 * 0.45f, c + d0, c + d1, c + d1 * 0.45f, half, Color.Transparent, Color.Transparent, half);
        }
    }

    // The fracture starts from the face nearest the player.
    private static OverlayTile Tile(Track t, int i)
    {
        var d = t.Origin - Middle(t.Cell[i]);
        byte from = MathF.Abs(d.Y) >= MathF.Abs(d.X)
            ? (d.Y < 0f ? BlockEaterInfection.FromAbove : BlockEaterInfection.FromBelow)
            : (d.X < 0f ? BlockEaterInfection.FromLeft : BlockEaterInfection.FromRight);
        return new OverlayTile(t.Cell[i].X, t.Cell[i].Y, from);
    }

    private static Vector2 Middle(Point c) => new Vector2(c.X + 0.5f, c.Y + 0.5f) * Chunk.TileSize;
    private static Vector2 Dir(float a) => new(MathF.Cos(a), MathF.Sin(a));
    private static Vector2 Curve(Vector2 a, Vector2 b, Vector2 c, float u) => Vector2.Lerp(Vector2.Lerp(a, b, u), Vector2.Lerp(b, c, u), u);
    private static float Smooth(float u) => MathHelper.SmoothStep(0f, 1f, MathHelper.Clamp(u, 0f, 1f));
    private static float Hash(Track t, int i, int salt) => (TerrainInk.Hash(t.Cell[i].X, t.Cell[i].Y, (uint)(0xAB50 + salt)) & 0xffff) / 65536f;
}
