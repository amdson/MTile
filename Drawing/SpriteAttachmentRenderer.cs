using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// A shared strip asset. Pixels are converted to rig units before the bone's full
// affine transform (including facing and stretch) is applied.
public sealed class SpriteAttachmentAsset
{
    public string Image { get; set; }
    public int FrameWidth { get; set; }
    public int FrameHeight { get; set; }
    public int FrameCount { get; set; }
    public float PivotX { get; set; }
    public float PivotY { get; set; }
    public float RigUnitsPerPixel { get; set; }
    public float[] TipPixels { get; set; }
    public float TrailSeconds { get; set; }

    public bool IsValid(int width, int height)
        => FrameWidth > 0 && FrameHeight > 0 && FrameCount > 0
           && (long)FrameWidth * FrameCount == width && FrameHeight == height
           && float.IsFinite(PivotX) && PivotX >= 0 && PivotX < FrameWidth
           && float.IsFinite(PivotY) && PivotY >= 0 && PivotY < FrameHeight
           && float.IsFinite(RigUnitsPerPixel) && RigUnitsPerPixel > 0
           && float.IsFinite(TrailSeconds) && TrailSeconds >= 0 && TrailSeconds <= 1
           && (TipPixels == null || (TipPixels.Length == FrameCount
               && Array.TrueForAll(TipPixels, t => float.IsFinite(t) && t >= 0 && t + PivotX < FrameWidth)));

    public int FrameAt(float progress)
        => Math.Clamp((int)(progress * FrameCount), 0, FrameCount - 1);
}

// History contains blade base/tip pairs, not a glowing dot. Each segment sweeps
// the actual blade span, tapering in opacity as it ages in world space.
public sealed class AttachmentTrail
{
    public readonly record struct Point(Vector2 Base, Vector2 Tip, float Age, float Weight);
    public readonly List<Point> Points = new();
    private AnimationDocument _clip;
    private float _time;
    private int _facing;
    private bool _feeding;

    public void Clear() { Points.Clear(); _feeding = false; _clip = null; }
    public void Age(float dt, float lifetime)
    {
        for (int i = Points.Count - 1; i >= 0; i--)
        {
            var p = Points[i];
            if (p.Age + dt >= lifetime) Points.RemoveAt(i);
            else Points[i] = p with { Age = p.Age + dt };
        }
        _feeding = false;
    }
    public void Push(AnimationDocument clip, float time, int facing, Vector2 start, Vector2 tip, float weight)
    {
        // Clip switches, rewinds, flips and teleports cannot connect two swings.
        if (!ReferenceEquals(clip, _clip) || time < _time || facing != _facing
            || (Points.Count > 0 && Vector2.Distance(Points[^1].Base, start)
                > MathF.Max(48, Vector2.Distance(start, tip) * 12)))
            Points.Clear();
        _clip = clip; _time = time; _facing = facing;
        Points.Add(new Point(start, tip, 0, weight));
        if (Points.Count > 32) Points.RemoveAt(0);
        _feeding = true;
    }
    public void EndFrame()
    {
        if (!_feeding) _clip = null; // reactivation starts a fresh sweep, old samples may finish fading
    }
}

public sealed class SpriteAttachmentRenderer : IDisposable
{
    // A resolved effect: the sheet and play order, its size in RIG units per ORIGINAL art
    // pixel, its blend, art-forward angle (radians), and catalog offset (rig units).
    // Spec is the legacy strip behind it (blade tip + trail), or null.
    private sealed record Loaded(SpriteSheet Sheet, int[] Sequence, float Unit, Color Tint, float Glow,
                                 float ArtForward, float OffsetX, float OffsetY)
    {
        public SpriteAttachmentAsset Spec => Sheet.Data.Strip;
    }
    private sealed class History
    {
        public readonly AttachmentTrail Trail = new();
        public float Lifetime;
    }
    private readonly GraphicsDevice _device;
    private readonly BasicEffect _effect;
    private readonly SpriteSheetLibrary _sheets;
    private readonly bool _ownsSheets;
    private readonly Dictionary<string, VfxDefinition> _catalog;
    private readonly Dictionary<string, Loaded> _assets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<object, Dictionary<AnimAttachment, History>> _histories = new();
    private readonly VertexPositionColorTexture[] _quad = new VertexPositionColorTexture[4];
    private static readonly short[] Indices = { 0, 1, 2, 0, 2, 3 };
    // Batched ribbon geometry for DrawTrail: all sub-quads of a trail in one draw call.
    private VertexPositionColorTexture[] _trailVerts = Array.Empty<VertexPositionColorTexture>();
    private short[] _trailIndices = Array.Empty<short>();
    private readonly List<AttachmentSample> _samples = new();

    public SpriteSheetLibrary Sheets => _sheets;
    public IReadOnlyDictionary<string, VfxDefinition> Catalog => _catalog;

    // An attachment's Effect names either a vfx.json catalog entry (any sheet format, sized
    // and blended by the entry) or a legacy strip spec directly (sized by its own
    // RigUnitsPerPixel). Pass the host's library to share textures with VfxPlayer.
    public SpriteAttachmentRenderer(GraphicsDevice device, string assetDirectory = "Assets/AnimationEffects",
                                    SpriteSheetLibrary sheets = null)
    {
        _device = device;
        _sheets = sheets ?? new SpriteSheetLibrary(device, assetDirectory);
        _ownsSheets = sheets == null;
        _catalog = new Dictionary<string, VfxDefinition>(
            VfxPlayer.LoadCatalog(Path.Combine(assetDirectory, "vfx.json")), StringComparer.OrdinalIgnoreCase);
        _effect = new BasicEffect(device) { VertexColorEnabled = true, TextureEnabled = true,
            LightingEnabled = false, View = Matrix.Identity };
    }

    public void ReloadCatalog(string assetDirectory = "Assets/AnimationEffects")
    {
        _catalog.Clear();
        foreach (var kv in VfxPlayer.LoadCatalog(Path.Combine(assetDirectory, "vfx.json")))
            _catalog[kv.Key] = kv.Value;
        _assets.Clear();
    }

    public void SetDefinition(string key, VfxDefinition def)
    {
        if (string.IsNullOrWhiteSpace(key) || def == null) return;
        _catalog[key] = def;
        _assets.Clear();
    }

    public bool TryGetDefinition(string key, out VfxDefinition def)
    {
        if (!string.IsNullOrEmpty(key) && _catalog.TryGetValue(key, out def)) return true;
        def = null;
        return false;
    }

    private Loaded Load(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = VfxVariants.ResolveForStyle(name, _catalog);   // active VFX style / variant (cached per resolved name)
        if (_assets.TryGetValue(name, out var cached)) return cached;
        try
        {
            // Effect is a catalog name, never an arbitrary path from a clip.
            if (name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.Contains(".."))
                throw new InvalidDataException("Effect must be a catalog name.");
            if (_catalog.TryGetValue(name, out var def))
            {
                var sheet = _sheets.Get(def.Sheet) ?? throw new InvalidDataException($"Sheet '{def.Sheet}' did not load.");
                if (!(def.PixelSize > 0f)) throw new InvalidDataException("PixelSize must be positive.");
                // Catalog sizes & offsets are WORLD px; the attachment frame is rig space.
                return _assets[name] = new Loaded(sheet, sheet.Data.Sequence(def.Tag),
                    def.PixelSize / Game1.SkeletonScale, VfxPlayer.ParseTint(def.Tint), Math.Clamp(def.Glow, 0f, 1f),
                    MathHelper.ToRadians(def.ArtForward),
                    def.OffsetX / Game1.SkeletonScale, def.OffsetY / Game1.SkeletonScale);
            }
            var strip = _sheets.Get(name) ?? throw new InvalidDataException("Sheet did not load.");
            var spec = strip.Data.Strip
                ?? throw new InvalidDataException("An Aseprite sheet needs a vfx.json entry to give it a size.");
            if (!spec.IsValid(strip.Texture.Width, strip.Texture.Height))
                throw new InvalidDataException("Invalid strip dimensions or parameters.");
            return _assets[name] = new Loaded(strip, strip.Data.Sequence(null), spec.RigUnitsPerPixel, Color.White, 0f,
                0f, 0f, 0f);
        }
        catch (Exception e)
        {
            Console.WriteLine($"Attachment '{name}': {e.Message}");
            return _assets[name] = null;
        }
    }

    // Optional sink for flat-triangle spark macros (default VFX style). When set and
    // VfxVariants.Style == Sparks, attachments whose resolved effect name has a spark
    // macro emit into VfxPlayer's SparkVfxEngine instead of drawing a sprite quad.
    public VfxPlayer SparkSink { get; set; }

    // Includes a binding's inactive start/end so legacy glow cannot flash back
    // on during the same clip. Failed assets retain the old visual fallback.
    public bool ReplacesEffect(CharacterAnimator animator, string effect)
    {
        if (animator == null || string.IsNullOrEmpty(effect)) return false;
        animator.SampleAttachments(_samples);
        foreach (var s in _samples)
        {
            if (s.Attachment.Effect != effect) continue;
            if (SparkSink != null && VfxVariants.Style == VfxRenderStyle.Sparks &&
                SparkVfxEngine.HasRecipe(VfxVariants.Resolve(effect)))
                return true;
            if (Load(effect) != null) return true;
        }
        return false;
    }

    // Copies every telegraph shape from `src` into `dst`, suppressing any Sprite shape whose
    // Art matches `suppressedEffect` (along with its Fallback stand-ins). Used by Game1 when
    // the active clip already authors that swing effect as a clip attachment.
    public static void CopyFilteringEffect(TelegraphList src, TelegraphList dst, string suppressedEffect)
    {
        if (src == null || dst == null) return;
        for (int i = 0; i < src.Count; i++)
        {
            ref readonly var s = ref src[i];
            if (s.Kind == TelegraphKind.Sprite
                && !string.IsNullOrEmpty(suppressedEffect)
                && string.Equals(s.Art, suppressedEffect, StringComparison.OrdinalIgnoreCase))
            {
                i += s.Fallback;
                continue;
            }
            CopyShape(src, dst, ref i);
        }
    }

    private static void CopyShape(TelegraphList src, TelegraphList dst, ref int i)
    {
        ref readonly var s = ref src[i];
        switch (s.Kind)
        {
            case TelegraphKind.Line:
                dst.Line(s.A, s.B, s.Color, s.Thickness);
                break;
            case TelegraphKind.Box:
                dst.Box(s.A, s.B, s.Color);
                break;
            case TelegraphKind.RotatedRect:
                dst.RotatedRect(s.A, s.B, s.Rotation, s.Color);
                break;
            case TelegraphKind.Ring:
                dst.Ring(s.A, s.B.X, s.Color, s.Segments, s.Thickness);
                break;
            case TelegraphKind.Sprite:
                int mark = dst.Sprite(s.Art, s.Tag, s.Progress, s.A, s.Rotation, s.Color, s.Mirror, s.Scale);
                int end = Math.Min(src.Count - 1, i + s.Fallback);
                while (i < end)
                {
                    i++;
                    CopyShape(src, dst, ref i);
                }
                if (s.Fallback > 0) dst.EndFallback(mark);
                break;
        }
    }

    public void DrawAnimator(Matrix camera, CharacterAnimator animator, in Affine2 root, float dt)
    {
        animator.SampleAttachments(_samples);
        Draw(camera, animator.Pose, root, _samples, animator, dt);
    }

    // Call outside SpriteBatch. owner identifies one actor; null gives a pure,
    // history-free sample suitable for a scrubber or still-frame exporter.
    public void Draw(Matrix camera, SkeletonPose pose, in Affine2 root,
                     IReadOnlyList<AttachmentSample> samples, object owner = null, float dt = 0)
    {
        Dictionary<AnimAttachment, History> history = null;
        bool hasTrail = false;
        if (owner != null)
        {
            if (_histories.TryGetValue(owner, out history))
            {
                float clampedDt = Math.Clamp(dt, 0, 1);
                foreach (var h in history.Values)
                {
                    h.Trail.Age(clampedDt, h.Lifetime);
                    if (h.Trail.Points.Count > 1) hasTrail = true;
                }
            }
            else if (samples.Count > 0)
            {
                _histories[owner] = history = new();
            }
        }
        if (samples.Count == 0 && !hasTrail)
        {
            if (history != null)
                foreach (var h in history.Values) h.Trail.EndFrame();
            return;
        }

        var world = pose.ComputeWorld(root);
        int facing = root.M11 * root.M22 - root.M12 * root.M21 < 0 ? -1 : 1;
        Prepare(camera);
        // First feed all histories, then draw the trail under the current blades.
        foreach (var sample in samples)
        {
            var a = sample.Attachment;
            var asset = Load(a.Effect);
            // The anchor was resolved by AttachmentSampling.Append, which had the clip in hand
            // — a clip-local point is not resolvable from here.
            if (asset == null || !a.TryProgress(sample.Time, out float t)) continue;
            var spec = asset.Spec;
            var transform = AttachmentSampling.Transform(world, root, pose.Skeleton, sample.Point, a);
            if (history != null && spec != null && spec.TrailSeconds > 0 && spec.TipPixels != null && a.EmitsTrail(sample.Time))
            {
                if (!history.TryGetValue(a, out var h)) history[a] = h = new History();
                h.Lifetime = spec.TrailSeconds;
                float length = spec.TipPixels[a.FrameAt(sample.Time, t, spec.FrameCount)] * spec.RigUnitsPerPixel;
                var start = transform.TransformPoint(new Vector2(length * (1 - Math.Clamp(a.TrailWidth, 0, 1)), 0));
                h.Trail.Push(sample.Clip, sample.Time, facing, start,
                    transform.TransformPoint(new Vector2(length, 0)), sample.Weight * Math.Clamp(a.TrailOpacity, 0, 1)
                    * Math.Clamp((1 - t) * 3, 0, 1));
            }
        }
        if (history != null)
            foreach (var h in history.Values)
            {
                DrawTrail(h);
                h.Trail.EndFrame();
            }
        _effect.TextureEnabled = true;
        Span<Vector2> corners = stackalloc Vector2[4];
        Span<Vector2> uvs = stackalloc Vector2[4];
        foreach (var sample in samples)
        {
            var a = sample.Attachment;
            if (!a.TryProgress(sample.Time, out float t)) continue;
            // When flat-triangle spark mode is active, route spark-macro attachments (e.g.
            // stab_streak) into VfxPlayer's SparkVfxEngine instead of drawing a sprite quad.
            if (SparkSink != null && VfxVariants.Style == VfxRenderStyle.Sparks)
            {
                string resolved = VfxVariants.Resolve(a.Effect);
                if (SparkVfxEngine.HasRecipe(resolved))
                {
                    var xform = AttachmentSampling.Transform(world, root, pose.Skeleton, sample.Point, a);
                    var origin = xform.TransformPoint(Vector2.Zero);
                    var axisX = xform.TransformPoint(Vector2.UnitX) - origin;
                    var axisY = xform.TransformPoint(Vector2.UnitY) - origin;
                    float rot = axisX.LengthSquared() > 1e-6f ? MathF.Atan2(axisX.Y, axisX.X) : 0f;
                    bool mirrored = (axisX.X * axisY.Y - axisX.Y * axisY.X) < 0f;
                    float sparkRot = mirrored ? rot + MathF.PI : rot;
                    SparkSink.DriveAttachmentSpark(resolved, t, origin, sparkRot, mirrorX: mirrored, Color.White, scale: a.Scale);
                    continue;
                }
            }
            var asset = Load(a.Effect);
            if (asset == null) continue;
            // Honor Aseprite frame durations when no custom Progress curve or FrameTimes schedule
            // is authored on a catalog sheet; keep FrameAt for custom schedules and legacy strips.
            int frame = (a.Progress == null && a.FrameTimes == null && asset.Spec == null)
                ? asset.Sheet.Data.FrameAtProgress(asset.Sequence, t)
                : asset.Sequence[a.FrameAt(sample.Time, t, asset.Sequence.Length)];
            var transform = AttachmentSampling.Transform(world, root, pose.Skeleton, sample.Point, a);
            if (asset.ArtForward != 0f || asset.OffsetX != 0f || asset.OffsetY != 0f)
                transform = transform * Affine2.FromTRS(
                    new Vector2(asset.OffsetX, asset.OffsetY), -asset.ArtForward, Vector2.One);
            asset.Sheet.Quad(frame, asset.Unit, corners, uvs);
            // Premultiplied: vertex alpha is how much the effect occludes, so Glow (→ 0 alpha)
            // adds instead of covering — VfxPlayer's convention.
            var color = new Color(asset.Tint.ToVector3() * sample.Weight);
            color.A = (byte)MathF.Round(255f * sample.Weight * (1f - asset.Glow));
            for (int i = 0; i < 4; i++)
                _quad[i] = Vertex(transform.TransformPoint(corners[i]), color, uvs[i].X, uvs[i].Y);
            _effect.Texture = asset.Sheet.Texture;
            Submit(_quad);
        }
    }

    private void Prepare(Matrix camera)
    {
        _effect.World = camera;
        var vp = _device.Viewport;
        _effect.Projection = Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, 1);
        _device.BlendState = BlendState.AlphaBlend;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SamplerStates[0] = SamplerState.LinearClamp;
    }
    private static VertexPositionColorTexture Vertex(Vector2 p, Color c, float u = 0, float v = 0)
        => new(new Vector3(p, 0), c, new Vector2(u, v));
    // Streak look: an additive pale-blue sheet over the swept blade span (faint at the
    // hand, bright at the tip), plus a hot white band hugging the tip path so the cutting
    // edge reads as a crisp arc. Both fade with sample age.
    private static readonly Color TrailSheet = new(150, 200, 255);
    private static readonly Color TrailEdge  = new(235, 248, 255);
    private const float EdgeBand = .22f;   // fraction of the blade, measured in from the tip

    private void DrawTrail(History h)
    {
        var points = h.Trail.Points;
        if (points.Count < 2) return;

        // 2 quads (sheet + edge band) × 6 Catmull-Rom steps per point segment.
        int maxQuads = (points.Count - 1) * 6 * 2;
        EnsureTrailCapacity(maxQuads);
        int v = 0, q = 0;

        for (int i = 1; i < points.Count; i++)
        {
            var a = points[i - 1]; var b = points[i];
            var prev = points[Math.Max(0, i - 2)];
            var next = points[Math.Min(points.Count - 1, i + 1)];
            // Smooth the ribbon between real pose samples; a fast swing often has
            // only a few rendered poses, and straight quads make its arc polygonal.
            Vector2 start = a.Base, tip = a.Tip;
            float Opacity(float t) => MathF.Pow(Math.Clamp(1 - MathHelper.Lerp(a.Age, b.Age, t) / h.Lifetime, 0, 1), 1.5f)
                                      * MathHelper.Lerp(a.Weight, b.Weight, t);
            float wa = Opacity(0);
            for (int step = 1; step <= 6; step++)
            {
                float t = step / 6f;
                var end = Vector2.CatmullRom(prev.Base, a.Base, b.Base, next.Base, t);
                var endTip = Vector2.CatmullRom(prev.Tip, a.Tip, b.Tip, next.Tip, t);
                float wb = Opacity(t);
                _trailVerts[v++] = Vertex(start,  TrailSheet * (wa * .1f));
                _trailVerts[v++] = Vertex(tip,    TrailSheet * (wa * .8f));
                _trailVerts[v++] = Vertex(endTip, TrailSheet * (wb * .8f));
                _trailVerts[v++] = Vertex(end,    TrailSheet * (wb * .1f));
                q++;
                // Edge band: the outer slice of the blade, solid at the tip, fading inward.
                var inA = Vector2.Lerp(tip, start, EdgeBand);
                var inB = Vector2.Lerp(endTip, end, EdgeBand);
                _trailVerts[v++] = Vertex(inA,    TrailEdge * 0f);
                _trailVerts[v++] = Vertex(tip,    TrailEdge * wa);
                _trailVerts[v++] = Vertex(endTip, TrailEdge * wb);
                _trailVerts[v++] = Vertex(inB,    TrailEdge * 0f);
                q++;
                start = end; tip = endTip; wa = wb;
            }
        }
        if (q == 0) return;

        _effect.TextureEnabled = false;
        _device.BlendState = BlendState.Additive;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _trailVerts, 0, v, _trailIndices, 0, q * 2);
        }
        _device.BlendState = BlendState.AlphaBlend;
    }

    private void EnsureTrailCapacity(int quads)
    {
        int needVerts = quads * 4;
        if (_trailVerts.Length >= needVerts) return;
        int capQuads = Math.Max(quads, Math.Max(64, (_trailVerts.Length / 4) * 2));
        _trailVerts   = new VertexPositionColorTexture[capQuads * 4];
        _trailIndices = new short[capQuads * 6];
        for (int i = 0; i < capQuads; i++)
        {
            int bv = i * 4, bi = i * 6;
            _trailIndices[bi]     = (short)bv;
            _trailIndices[bi + 1] = (short)(bv + 1);
            _trailIndices[bi + 2] = (short)(bv + 2);
            _trailIndices[bi + 3] = (short)bv;
            _trailIndices[bi + 4] = (short)(bv + 2);
            _trailIndices[bi + 5] = (short)(bv + 3);
        }
    }
    private void Submit(VertexPositionColorTexture[] vertices)
    {
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, vertices, 0, 4, Indices, 0, 2);
        }
    }
    public void ClearHistory() => _histories.Clear();
    public void Dispose()
    {
        if (_ownsSheets) _sheets.Dispose();
        _effect.Dispose();
        _histories.Clear();
    }
}
