using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// One entry of the effect catalog (Assets/AnimationEffects/vfx.json): which sheet plays,
// how long, how big, which way it faces, and how it blends.
public sealed class VfxDefinition
{
    public string Sheet { get; set; }
    public string Tag { get; set; }             // null = every frame
    public float? Seconds { get; set; }         // null = the tag's authored frame durations
    // World px per ORIGINAL art pixel — for a one-shot spawn and for a clip attachment
    // alike (SpriteAttachmentRenderer converts through the rig scale), so one entry looks
    // the same size wherever it plays.
    public float PixelSize { get; set; } = 0.09f;
    // "Direction": sheet +X along the spawn direction. "AgainstDirection": sheet +X
    // opposite it (a spray drawn flying toward −X then flies along the direction).
    // "Random": any angle. "None": upright.
    public string Align { get; set; } = "Direction";
    public bool RandomMirror { get; set; }      // flip across the facing axis half the time
    public float ScaleJitter { get; set; }      // ± fraction, per spawn
    public string Tint { get; set; }            // "#rrggbb"; null = the art's own color
    public float Glow { get; set; }             // 0 = alpha blend … 1 = fully additive
    // Which way the art itself points, in degrees in sheet space (0 = right, −90 = up).
    // Spawn/draw rotations aim the art's forward, so art drawn pointing up needs −90.
    public float ArtForward { get; set; }
    // Where a telegraph-driven swing sits relative to the point its action declares, in
    // world px at scale 1, in SHEET space (+X = the art's own right, before ArtForward and
    // mirrored with the art) - so one entry can sit closer to or further from the body than
    // another drawn at the same call site.
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
}

public enum VfxRenderStyle : byte
{
    Sparks,    // Default: flat-triangle particle spark macros (SparkVfxEngine)
    Sprites,   // Cel-shaded spritesheets (Assets/AnimationEffects/fx_*.png)
    Clipsheet, // Hand-drawn clipsheet animations (Assets/AnimationEffects/cs_*.png)
}

// Which catalog entry an effect name currently draws. Effects are referred to by one stable
// name from code and clips ("slash_crescent"); a variant is another catalog entry named
// <effect>_<x>, and choosing one redirects the stable name to it everywhere that name is
// drawn (telegraph sprites, clip attachments, one-shot spawns). Render-only and
// process-wide, like the catalog itself - never read by the sim.
public static class VfxVariants
{
    public const string ClipPrefix = "clip_";
    private static readonly Dictionary<string, string> _chosen = Initial();

    // One-shot impacts/blocks/parries/clashes use dynamic SparkVfxEngine particles in
    // Clipsheet mode rather than static 4-frame stamp sprites, while swings/kicks use
    // the hand-drawn clipsheet sheets.
    private static readonly HashSet<string> _clipsheetParticleImpacts = new(StringComparer.OrdinalIgnoreCase)
    {
        "body_hit", "body_hit_heavy", "body_hit_sweet", "armor_hit",
        "terrain_strike",
        "guard_block", "parry", "guard_break",
        "clank_blade", "clank_blunt",
    };

    // Default VFX presentation style: flat-triangle spark macros. Override with
    // MTILE_VFX_STYLE=sprites|clipsheet (or Shift+\ in game) to compare styles.
    public static VfxRenderStyle Style { get; set; } = InitialStyle();

    public static bool TryParseStyle(string raw, out VfxRenderStyle style)
    {
        var s = (raw ?? "").Trim();
        if (s.Equals("sparks", StringComparison.OrdinalIgnoreCase))
        {
            style = VfxRenderStyle.Sparks;
            return true;
        }
        if (s.Equals("sprites", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("sheets", StringComparison.OrdinalIgnoreCase))
        {
            style = VfxRenderStyle.Sprites;
            return true;
        }
        if (s.Equals("clipsheet", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("clips", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("handdrawn", StringComparison.OrdinalIgnoreCase))
        {
            style = VfxRenderStyle.Clipsheet;
            return true;
        }
        style = default;
        return false;
    }

    private static VfxRenderStyle InitialStyle()
    {
        if (OperatingSystem.IsBrowser()) return VfxRenderStyle.Sparks;
        return TryParseStyle(Environment.GetEnvironmentVariable("MTILE_VFX_STYLE"), out var parsed)
            ? parsed : VfxRenderStyle.Sparks;
    }

    public static VfxRenderStyle ToggleStyle()
    {
        Style = Style switch
        {
            VfxRenderStyle.Sparks    => VfxRenderStyle.Sprites,
            VfxRenderStyle.Sprites   => VfxRenderStyle.Clipsheet,
            _                        => VfxRenderStyle.Sparks,
        };
        return Style;
    }

    // MTILE_VFX_VARIANT="slash_crescent=slash_crescent_a,stab_streak=stab_streak_b" preselects
    // variants for an unattended capture (MTILE_SCREENSHOT / MTILE_SHOT), where no key can be pressed.
    private static Dictionary<string, string> Initial()
    {
        var chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsBrowser()) return chosen;
        foreach (var pair in (Environment.GetEnvironmentVariable("MTILE_VFX_VARIANT") ?? "").Split(','))
        {
            var kv = pair.Split('=');
            if (kv.Length == 2 && kv[0].Trim().Length > 0) chosen[kv[0].Trim()] = kv[1].Trim();
        }
        return chosen;
    }

    public static string Resolve(string name)
        => name != null && _chosen.TryGetValue(name, out var to) ? to : name;

    // Resolves an effect name for the active VFX style. In Clipsheet mode, prefers
    // "clip_<name>" for swings/kicks whenever it exists in the catalog, while leaving
    // one-shot impacts on their base name so SparkVfxEngine drives them as particles.
    public static string ResolveForStyle<T>(string name, IReadOnlyDictionary<string, T> catalog)
    {
        if (name == null) return null;
        if (Style == VfxRenderStyle.Clipsheet && catalog != null && !_clipsheetParticleImpacts.Contains(name))
        {
            string clipName = ClipPrefix + name;
            if (catalog.ContainsKey(clipName)) return clipName;
        }
        return Resolve(name);
    }

    // Whether the active VFX style renders this resolved effect name via SparkVfxEngine
    // particles instead of a spritesheet.
    public static bool UsesSparksInActiveStyle(string resolvedName)
    {
        if (!SparkVfxEngine.HasRecipe(resolvedName)) return false;
        if (Style == VfxRenderStyle.Sparks) return true;
        if (Style == VfxRenderStyle.Clipsheet && _clipsheetParticleImpacts.Contains(resolvedName)) return true;
        return false;
    }

    // The effect itself first, then its variants in name order.
    public static List<string> Of(string effect, IEnumerable<string> catalogNames)
    {
        var list = new List<string>();
        foreach (var n in catalogNames)
            if (n.StartsWith(effect + "_", StringComparison.OrdinalIgnoreCase)) list.Add(n);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        list.Insert(0, effect);
        return list;
    }

    // Step the effect to its next (or previous) variant, wrapping; returns the entry now drawn.
    public static string Cycle(string effect, IEnumerable<string> catalogNames, int step, out int index, out int count)
    {
        var list = Of(effect, catalogNames);
        count = list.Count;
        int at = list.FindIndex(n => string.Equals(n, Resolve(effect), StringComparison.OrdinalIgnoreCase));
        index = ((Math.Max(at, 0) + step) % count + count) % count;
        if (index == 0) _chosen.Remove(effect); else _chosen[effect] = list[index];
        return list[index];
    }
}

// One-shot sprite effects in world space, named in a data catalog and fired from the
// presentation seam (Game1.PresentThisFrame, HitFeelSystem). Render-only: aged by real
// dt, never read by the sim, so random variation here is fine.
//
// Blending without a state change per effect: textures are premultiplied, the pass uses
// premultiplied AlphaBlend (One, InvSrcAlpha), and the vertex color's alpha scales how
// much the effect OCCLUDES. Alpha 1 is ordinary compositing; alpha 0 adds the color
// on top — so Glow is just 1 − vertex alpha.
public sealed class VfxPlayer : IDisposable
{
    public const string CatalogPath = "Assets/AnimationEffects/vfx.json";

    private struct Instance
    {
        public SpriteSheet Sheet; public int[] Sequence; public VfxDefinition Def;
        public Vector2 Pos; public float Rotation, Scale, MirrorX, MirrorY, Age, Life;
        public Color Color;
    }

    // Tracks a telegraph-driven DrawInBatch swing whose catalog entry declares an authored
    // Seconds longer than the caller's telegraph window (e.g. 6-frame clipsheet slashes):
    // plays in lockstep with the action while active (so hitstop holds it), then hands off
    // seamlessly to `_live` when the action exits so the trailing fade frames finish cleanly.
    private struct TrackedSwing
    {
        public string ResolvedName;
        public SpriteSheet Sheet;
        public int[] Sequence;
        public VfxDefinition Def;
        public Vector2 Pos;
        public float Rotation, Scale, MirrorX, Age, Life, LastCallerProgress;
        public Color Color;
        public bool SeenThisFrame;
    }

    public const float DefaultSwingWindowSeconds = 8f / 60f;

    private readonly GraphicsDevice _device;
    private readonly SpriteSheetLibrary _sheets;
    private readonly BasicEffect _effect;
    private readonly PrimitiveBatch _primitives;
    private readonly SparkVfxEngine _sparks = new();
    private readonly Dictionary<string, VfxDefinition> _catalog;
    private readonly HashSet<string> _warned = new();
    private readonly List<Instance> _live = new();
    private readonly List<TrackedSwing> _trackedSwings = new();
    private readonly Random _rng = new();
    private VertexPositionColorTexture[] _verts = Array.Empty<VertexPositionColorTexture>();
    private short[] _indices = Array.Empty<short>();

    public SparkVfxEngine Sparks => _sparks;

    public VfxPlayer(GraphicsDevice device, SpriteSheetLibrary sheets, string catalogPath = CatalogPath)
    {
        _device = device;
        _sheets = sheets;
        _effect = new BasicEffect(device) { VertexColorEnabled = true, TextureEnabled = true,
            LightingEnabled = false, View = Matrix.Identity };
        _primitives = new PrimitiveBatch(device, capacity: 8192);
        _catalog = LoadCatalog(catalogPath);
    }

    public static Dictionary<string, VfxDefinition> ParseCatalog(string json)
        => JsonSerializer.Deserialize<Dictionary<string, VfxDefinition>>(json, new JsonSerializerOptions
           {
               ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
           }) ?? new();

    // Missing or broken → empty (logged): a bad catalog costs effects, never the frame.
    public static Dictionary<string, VfxDefinition> LoadCatalog(string path)
    {
        try
        {
            using var stream = TitleContent.TryOpenRead(path);
            if (stream == null) { Console.WriteLine($"VFX catalog missing: {path}"); return new(); }
            using var reader = new StreamReader(stream);
            return new Dictionary<string, VfxDefinition>(ParseCatalog(reader.ReadToEnd()),
                                                         StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e)
        {
            Console.WriteLine($"VFX catalog '{path}': {e.Message}");
            return new();
        }
    }

    private static bool UseSparksFor(string resolvedName)
        => VfxVariants.UsesSparksInActiveStyle(resolvedName);

    public bool Has(string name)
    {
        var resolved = VfxVariants.ResolveForStyle(name, _catalog);
        return _catalog.ContainsKey(resolved) || UseSparksFor(resolved) || SparkVfxEngine.HasRecipe(resolved);
    }

    public IEnumerable<string> Names => _catalog.Keys;

    // Loads every sheet the active style can draw, up front. SpriteSheetLibrary.Get is lazy
    // and synchronous - PNG decode, a GPU readback, a per-pixel premultiply and a re-upload -
    // so the first use of each effect otherwise stalls the frame it lands on: measured
    // 30-40 ms per sheet in the browser build (2026-12-19), i.e. two dropped frames on the
    // first burst, the first block break, the first of every move. Call once at boot; the
    // lazy path stays as the fallback for a style or catalog changed at runtime.
    public int PreloadSheets()
    {
        int n = 0;
        foreach (var kv in _catalog)
        {
            // Only names the active style resolves to itself: a base name that redirects to
            // its styled variant is drawn through that variant's own entry.
            if (!string.Equals(VfxVariants.ResolveForStyle(kv.Key, _catalog), kv.Key, StringComparison.OrdinalIgnoreCase)) continue;
            if (UseSparksFor(kv.Key)) continue;
            if (_sheets.Get(kv.Value.Sheet) != null) n++;
        }
        return n;
    }

    public bool TryGetDefinition(string name, out VfxDefinition def)
    {
        if (name != null && _catalog.TryGetValue(name, out def)) return true;
        def = null;
        return false;
    }

    public string ResolveName(string name) => VfxVariants.ResolveForStyle(name, _catalog);

    public void SetDefinition(string name, VfxDefinition def)
    {
        if (string.IsNullOrEmpty(name) || def == null) return;
        _catalog[name] = def;
        _warned.Remove(name);
    }

    public void ReloadCatalog(string catalogPath = CatalogPath)
    {
        _catalog.Clear();
        _warned.Clear();
        foreach (var kv in LoadCatalog(catalogPath))
            _catalog[kv.Key] = kv.Value;
    }

    // In the catalog AND its sheet loaded (or covered by a spark macro when spark style
    // is active) — what DrawInBatch needs to succeed, so a caller can decide up front
    // whether this art replaces an older visual.
    public bool CanDraw(string name)
    {
        if (name == null) return false;
        var resolved = VfxVariants.ResolveForStyle(name, _catalog);
        if (UseSparksFor(resolved)) return true;
        if (_catalog.TryGetValue(resolved, out var def)) return _sheets.Get(def.Sheet) != null;
        return SparkVfxEngine.HasRecipe(resolved);
    }

    // `dir` orients the effect per its Align; `tint` multiplies over the catalog tint.
    public void Spawn(string name, Vector2 pos, Vector2 dir, float scale = 1f, Color? tint = null)
    {
        name = VfxVariants.ResolveForStyle(name, _catalog);
        bool inCatalog = _catalog.TryGetValue(name, out var def);
        if (UseSparksFor(name) || (!inCatalog && SparkVfxEngine.HasRecipe(name)))
        {
            float aimS = dir.LengthSquared() > 1e-6f ? MathF.Atan2(dir.Y, dir.X) : 0f;
            float rotS = (def?.Align?.ToLowerInvariant()) switch
            {
                "againstdirection" => aimS + MathF.PI,
                "random"           => (float)(_rng.NextDouble() * MathHelper.TwoPi),
                "none"             => 0f,
                _                  => aimS,
            };
            rotS -= MathHelper.ToRadians(def?.ArtForward ?? 0f);
            float jitterS = 1f + (def?.ScaleJitter ?? 0f) * (float)(_rng.NextDouble() * 2.0 - 1.0);
            float mirrorY = (def?.RandomMirror ?? false) && _rng.Next(2) == 0 ? -1f : 1f;
            var sparkColor = ParseTint(def?.Tint);
            if (tint is Color tS)
                sparkColor = new Color(sparkColor.ToVector3() * tS.ToVector3());
            sparkColor.A = 255;
            _sparks.SpawnOneShot(name, pos, rotS, mirrorY, scale * jitterS, def?.Seconds ?? 0f, sparkColor);
            return;
        }
        if (!inCatalog)
        {
            if (_warned.Add(name)) Console.WriteLine($"VFX '{name}': not in the catalog.");
            return;
        }
        var sheet = _sheets.Get(def.Sheet);
        if (sheet == null) return;   // the library already logged why

        var seq = sheet.Data.Sequence(def.Tag);
        float life = def.Seconds ?? sheet.Data.Duration(seq);
        if (!(life > 0f)) return;

        float aim = dir.LengthSquared() > 1e-6f ? MathF.Atan2(dir.Y, dir.X) : 0f;
        float rot = def.Align?.ToLowerInvariant() switch
        {
            "againstdirection" => aim + MathF.PI,
            "random"           => (float)(_rng.NextDouble() * MathHelper.TwoPi),
            "none"             => 0f,
            _                  => aim,
        };
        rot -= MathHelper.ToRadians(def.ArtForward);
        float jitter = 1f + def.ScaleJitter * (float)(_rng.NextDouble() * 2.0 - 1.0);

        var color = ParseTint(def.Tint);
        if (tint is Color t)
            color = new Color(color.ToVector3() * t.ToVector3());
        color.A = (byte)MathF.Round(255f * (1f - Math.Clamp(def.Glow, 0f, 1f)));

        _live.Add(new Instance
        {
            Sheet = sheet, Sequence = seq, Def = def, Pos = pos, Rotation = rot,
            Scale = scale * jitter, MirrorX = 1f, MirrorY = def.RandomMirror && _rng.Next(2) == 0 ? -1f : 1f,
            Life = life, Color = color,
        });
    }

    public void Update(float dt)
    {
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var v = _live[i];
            v.Age += dt;
            if (v.Age >= v.Life) _live.RemoveAt(i);
            else _live[i] = v;
        }
        // Any tracked swing no longer driven by Telegraph this frame hands off its
        // remaining fade tail into `_live` seamlessly with zero dropped or double frames.
        for (int i = _trackedSwings.Count - 1; i >= 0; i--)
        {
            var tr = _trackedSwings[i];
            if (tr.SeenThisFrame)
            {
                tr.SeenThisFrame = false;
                _trackedSwings[i] = tr;
                continue;
            }
            _trackedSwings.RemoveAt(i);
            float nextAge = tr.Age + dt;
            if (nextAge < tr.Life)
            {
                _live.Add(new Instance
                {
                    Sheet = tr.Sheet, Sequence = tr.Sequence, Def = tr.Def,
                    Pos = tr.Pos, Rotation = tr.Rotation, Scale = tr.Scale,
                    MirrorX = tr.MirrorX, MirrorY = 1f, Age = nextAge, Life = tr.Life,
                    Color = tr.Color,
                });
            }
        }
        _sparks.Update(dt);
    }

    public void Clear()
    {
        _live.Clear();
        _trackedSwings.Clear();
        _sparks.Clear();
    }

    // Call outside SpriteBatch, in the world-space effects pass.
    public void Draw(Matrix camera)
    {
        if (_live.Count > 0)
        {
            _effect.World = camera;
            var vp = _device.Viewport;
            _effect.Projection = Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, 1);
            _device.BlendState = BlendState.AlphaBlend;
            _device.DepthStencilState = DepthStencilState.None;
            _device.RasterizerState = RasterizerState.CullNone;
            _device.SamplerStates[0] = SamplerState.LinearClamp;

            EnsureBatchCapacity(_live.Count);
            Span<Vector2> corners = stackalloc Vector2[4];
            Span<Vector2> uvs = stackalloc Vector2[4];
            Texture2D currentTex = null;
            int quadCount = 0;

            void Flush()
            {
                if (quadCount == 0) return;
                _effect.Texture = currentTex;
                foreach (var pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _verts, 0, quadCount * 4, _indices, 0, quadCount * 2);
                }
                quadCount = 0;
            }

            foreach (var v in _live)
            {
                if (!ReferenceEquals(v.Sheet.Texture, currentTex))
                {
                    Flush();
                    currentTex = v.Sheet.Texture;
                }
                int frame = v.Sheet.Data.FrameAtProgress(v.Sequence, v.Age / v.Life);
                v.Sheet.Quad(frame, v.Def.PixelSize * v.Scale, corners, uvs);
                var xf = Matrix.CreateScale(v.MirrorX, v.MirrorY, 1f) * Matrix.CreateRotationZ(v.Rotation)
                       * Matrix.CreateTranslation(v.Pos.X, v.Pos.Y, 0);
                int baseV = quadCount * 4;
                for (int i = 0; i < 4; i++)
                    _verts[baseV + i] = new VertexPositionColorTexture(
                        new Vector3(Vector2.Transform(corners[i], xf), 0), v.Color, uvs[i]);
                quadCount++;
            }
            Flush();
        }

        _sparks.Draw(_primitives, camera);
    }

    private void EnsureBatchCapacity(int quads)
    {
        if (_verts.Length >= quads * 4) return;
        int cap = Math.Max(quads, Math.Max(16, (_verts.Length / 4) * 2));
        _verts   = new VertexPositionColorTexture[cap * 4];
        _indices = new short[cap * 6];
        for (int i = 0; i < cap; i++)
        {
            int bv = i * 4, bi = i * 6;
            _indices[bi]     = (short)bv;
            _indices[bi + 1] = (short)(bv + 1);
            _indices[bi + 2] = (short)(bv + 2);
            _indices[bi + 3] = (short)bv;
            _indices[bi + 4] = (short)(bv + 2);
            _indices[bi + 5] = (short)(bv + 3);
        }
    }

    public static Color ParseTint(string hex)
    {
        if (string.IsNullOrEmpty(hex)) return Color.White;
        var s = hex.TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
            return Color.White;
        return new Color((int)(rgb >> 16) & 255, (int)(rgb >> 8) & 255, (int)rgb & 255);
    }

    // A catalog entry drawn immediately into an open SpriteBatch (world pass) — for art
    // whose placement the caller recomputes every frame, like a telegraph's weapon.
    // False when the entry or its sheet is unavailable, so the caller can fall back.
    // When triangle-spark mode is active and the resolved name has a spark macro, drives
    // the live SparkVfxEngine instead (rendered in VfxPlayer.Draw outside SpriteBatch).
    public bool DrawInBatch(SpriteBatch batch, string name, string tag, float progress, Vector2 at,
                            float rotation, bool mirror, Color tint, float scale = 1f)
    {
        if (name == null) return false;
        string resolved = VfxVariants.ResolveForStyle(name, _catalog);
        _catalog.TryGetValue(resolved, out var def);
        if (UseSparksFor(resolved))
        {
            float rot = rotation - MathHelper.ToRadians(def?.ArtForward ?? 0f);
            var sparkColor = new Color(ParseTint(def?.Tint).ToVector3() * tint.ToVector3());
            sparkColor.A = 255;
            return _sparks.DriveTracked(resolved, progress, at, rot, mirror, scale, def?.Seconds ?? 0f, sparkColor);
        }
        if (def == null) return false;
        var sheet = _sheets.Get(def.Sheet);
        if (sheet == null) return false;
        var seq = sheet.Data.Sequence(tag ?? def.Tag);
        float drawRot = rotation - MathHelper.ToRadians(def.ArtForward);
        at += SwingOffset(def, drawRot, mirror, scale);
        var color = new Color(ParseTint(def.Tint).ToVector3() * tint.ToVector3() * (tint.A / 255f));
        color.A = (byte)MathF.Round(tint.A * (1f - Math.Clamp(def.Glow, 0f, 1f)));

        float sampleProgress = SwingSheetProgress(def, progress);
        if (def.Seconds is float authoredSeconds && authoredSeconds > DefaultSwingWindowSeconds)
        {
            float clamped = Math.Clamp(progress, 0f, 1f);
            TrackSwingLinger(resolved, sheet, seq, def, at, drawRot, mirror ? -1f : 1f, scale,
                             clamped * DefaultSwingWindowSeconds, authoredSeconds, clamped, color);
        }

        int frame = sheet.Data.FrameAtProgress(seq, sampleProgress);
        SheetBatch.Draw(batch, sheet, frame, at, drawRot,
                        def.PixelSize * scale / sheet.Data.Scale, mirror, color);
        return true;
    }

    // The entry's OffsetX/Y in world space for a swing drawn at `drawRot` (ArtForward applied).
    public static Vector2 SwingOffset(VfxDefinition def, float drawRot, bool mirror, float scale)
    {
        if (def.OffsetX == 0f && def.OffsetY == 0f) return Vector2.Zero;
        float ox = (mirror ? -def.OffsetX : def.OffsetX) * scale, oy = def.OffsetY * scale;
        float c = MathF.Cos(drawRot), s = MathF.Sin(drawRot);
        return new Vector2(ox * c - oy * s, ox * s + oy * c);
    }

    // Where in its sheet a telegraph-driven swing is, given the caller's progress through
    // the standard swing window. An entry whose authored Seconds outlasts that window plays
    // at its own pace (and lingers past the window - see TrackedSwing); anything else is
    // stretched over the window. Shared with the strip exporter so its panels show the
    // frame the game would.
    public static float SwingSheetProgress(VfxDefinition def, float callerProgress)
    {
        if (def.Seconds is float authored && authored > DefaultSwingWindowSeconds)
            return Math.Clamp(Math.Max(callerProgress, 0f) * DefaultSwingWindowSeconds / authored, 0f, 0.9999f);
        return callerProgress;
    }

    private void TrackSwingLinger(string resolvedName, SpriteSheet sheet, int[] seq, VfxDefinition def,
                                  Vector2 pos, float rot, float mirrorX, float scale,
                                  float age, float life, float callerProgress, Color color)
    {
        int match = -1;
        float bestDistSq = 90f * 90f;
        for (int i = 0; i < _trackedSwings.Count; i++)
        {
            var tr = _trackedSwings[i];
            if (tr.SeenThisFrame) continue;
            if (!string.Equals(tr.ResolvedName, resolvedName, StringComparison.OrdinalIgnoreCase)) continue;
            if (callerProgress < tr.LastCallerProgress - 0.02f) continue;
            float dSq = Vector2.DistanceSquared(tr.Pos, pos);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                match = i;
            }
        }
        var updated = new TrackedSwing
        {
            ResolvedName = resolvedName,
            Sheet = sheet,
            Sequence = seq,
            Def = def,
            Pos = pos,
            Rotation = rot,
            Scale = scale,
            MirrorX = mirrorX,
            Age = age,
            Life = life,
            LastCallerProgress = callerProgress,
            Color = color,
            SeenThisFrame = true,
        };
        if (match >= 0) _trackedSwings[match] = updated;
        else _trackedSwings.Add(updated);
    }

    // Drives a clip-attached spark macro (e.g. stab_streak on knife_tip) from
    // SpriteAttachmentRenderer, feeding into the same SparkVfxEngine drawn in Draw().
    public bool DriveAttachmentSpark(string resolvedName, float progress, Vector2 at,
                                     float rotation, bool mirrorX, Color tint, float scale = 1f)
    {
        if (!UseSparksFor(resolvedName)) return false;
        _catalog.TryGetValue(resolvedName, out var def);
        float rot = rotation - MathHelper.ToRadians(def?.ArtForward ?? 0f);
        var sparkColor = new Color(ParseTint(def?.Tint).ToVector3() * tint.ToVector3());
        sparkColor.A = 255;
        return _sparks.DriveTracked(resolvedName, progress, at, rot, mirrorX, scale, def?.Seconds ?? 0f, sparkColor);
    }

    public void Dispose()
    {
        _effect.Dispose();
        _live.Clear();
        _trackedSwings.Clear();
        _sparks.Clear();
    }
}
