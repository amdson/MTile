using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Draws a bound PNG (SpriteBindings/<name>.json) deformed over the live skeleton pose:
// a coarse triangle mesh over the image, moved per frame by rigid MLS (MlsDeformer)
// from the binding's bind pose to the current pose. The solve runs in rig-local space
// (canonical facing); the caller's root Affine2 then places, scales, and mirrors the
// result — so facing flips never reach the MLS solve (rigid MLS can't represent a
// reflection). Built on DrawUserIndexedPrimitives + BasicEffect, same portable surface
// as PrimitiveBatch (DesktopGL + KNI). Render-only; never touches the sim.
//
// LAYERS: when the binding declares Layers, the sprite splits into independent regions
// drawn back-to-front. Each layer gets its own texture, its own mesh (so an arm and the
// torso never share triangles), and its own bone-filtered handle set (so only the arm's
// bones ever move arm pixels). A layer's pixels come from one of two sources, coexisting
// per layer: carved out of the shared doc Image by the color-coded Mask (non-layer
// pixels zeroed), or the layer's OWN Image placed on the shared canvas at OffsetX/Y
// (decomposed-limb art — see SPRITE_SKIN_PLAN.md §10). Without layers the whole doc
// image is one region deformed by every bone.
public sealed class SpriteSkin : IDisposable
{
    // One independently-deformed region of the sprite.
    private sealed class Layer
    {
        public string    Name;
        public SpriteSkinLayer Spec;            // for bone → layer lookups (draw-order overrides)
        public Texture2D Texture;
        public bool      OwnsTexture;
        public VertexPositionColorTexture[] Verts;
        public Color     BaseColor;             // the layer's unlit vertex colour (spec tint)
        public short[]           Indices;
        public Vector2[]         RigLocal;      // deformed vertex positions, rig-local
        public SkinHandleLayout  Handles;       // bone-filtered (null for single-bone rigid layers)
        public Vector2[]         PosedHandles;
        public MlsDeformer       Mls;
        // Single-bone rigid fast path (e.g. head): exact 4-vert similarity quad, skipping MLS.
        public int               RigidBone = -1, RigidParent = -1;
        public Vector2           RigidBindA, RigidBindDir;
        public float             RigidBindInvLen2;
        public Vector2[]         RestRig;
    }

    private readonly GraphicsDevice _gd;
    private readonly BasicEffect    _effect;
    private readonly Texture2D      _baseTexture;
    private readonly bool           _ownsBaseTexture;
    private readonly Skeleton       _skeleton;
    private readonly List<Layer>    _layers = new();
    private readonly Affine2[]      _world;    // identity-root forward pass (private —
                                               // never clobbers the pose's cached world)

    // The binding's always-on elements (Drawing/Elements.cs), or null.
    public IReadOnlyList<AnimAttachment> Elements { get; }

    // Each bone's rig-local direction (radians) in the bind pose the art was drawn in —
    // what an element that follows a bone measures its turn against.
    private readonly float[] _bindAngles;
    public float BindAngle(int bone) => _bindAngles[bone];

    public int VertexCount   { get; private set; }
    public int TriangleCount { get; private set; }

    // Load a binding + its PNG(s) (and mask, if mask-layered). Null (and silent) when
    // the .json is absent; loud on a present-but-broken binding. `skel` must be the rig
    // the binding was authored on.
    public static SpriteSkin TryLoad(GraphicsDevice gd, string bindingPath, Skeleton skel)
    {
        SpriteBindingDocument doc;
        try
        {
            doc = SpriteBindingDocument.Load(bindingPath);
            if (doc == null) return null;
        }
        catch { return null; }   // no filesystem (WASM) → no skin

        try
        {
            Texture2D tex = null;
            if (doc.ImagePath != null)   // absent for all-own-image bindings
            {
                using var fs = OpenRequired(doc.ImagePath);
                tex = Texture2D.FromStream(gd, fs);
            }
            return new SpriteSkin(gd, doc, skel, tex, ownsTexture: true);
        }
        catch (Exception e)
        {
            Console.WriteLine($"SpriteSkin: failed to load '{bindingPath}': {e.Message}");
            return null;
        }
    }

    // Open a PNG the binding names. Goes through TitleContent so a relative path (the
    // browser host's "SpriteBindings/<name>.json" and its siblings) resolves over HTTP
    // from wwwroot, while a rooted path is plain file I/O exactly as before. A named-but-
    // missing file throws rather than returning null: a present-but-broken binding must
    // stay loud (TryLoad logs it; the ctor's callers already handle exceptions).
    private static Stream OpenRequired(string path)
        => TitleContent.TryOpenRead(path)
           ?? throw new FileNotFoundException($"SpriteSkin: image '{path}' not found.", path);

    // Bakes everything up front: layer assignment from the mask, per-layer meshes from
    // each layer's image alpha, MLS weights from the bind pose. `texture` is the doc's
    // shared image — null when every layer brings its own. `premultiply` converts the
    // shared texture's alpha in place (SpriteBatch/AlphaBlend convention — raw
    // Texture2D.FromStream data is straight-alpha); pass false when the caller already
    // premultiplied it (e.g. the bind editor rebaking a preview). Per-layer images are
    // loaded here and always premultiplied.
    public SpriteSkin(GraphicsDevice gd, SpriteBindingDocument doc, Skeleton skel,
                      Texture2D texture, bool ownsTexture, bool premultiply = true)
    {
        _gd = gd; _baseTexture = texture; _ownsBaseTexture = ownsTexture; _skeleton = skel;
        Elements = doc.Elements;
        if (!string.Equals(doc.Skeleton, skel.Name, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"Binding is for rig '{doc.Skeleton}', got '{skel.Name}'.");

        int w = 0, h = 0;
        Color[] pixels = null;
        if (texture != null)
        {
            w = texture.Width; h = texture.Height;
            pixels = new Color[w * h];
            texture.GetData(pixels);
            if (premultiply)
            {
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = Color.FromNonPremultiplied(pixels[i].R, pixels[i].G, pixels[i].B, pixels[i].A);
                texture.SetData(pixels);
            }
        }

        // --- shared bind-pose world (bind handles are sampled per layer from this) ----
        _world = new Affine2[skel.Count];
        var bindPose = doc.CreateBindPose(skel);
        ComputeWorldLocal(bindPose);
        _bindAngles = new float[skel.Count];
        for (int i = 0; i < skel.Count; i++)
        {
            var d = _world[i].TransformVector(Vector2.UnitX);
            _bindAngles[i] = MathF.Atan2(d.Y, d.X);
        }

        int  step   = Math.Max(2, doc.MeshStep);
        byte thresh = (byte)Math.Clamp(doc.AlphaThreshold, 1, 255);

        if (doc.Layers == null || doc.Layers.Count == 0)
        {
            if (texture == null)
                throw new InvalidOperationException("SpriteSkin: binding has no Image and no layers.");
            var all = new SpriteSkinLayer { Name = "all" };   // no Bones → every bone
            BuildLayer(doc, all, CreateMipped(gd, pixels, w, h), ownsLayerTexture: true, pixels, w, h, Point.Zero, step, thresh);
        }
        else
        {
            int[]   assign = null;   // mask assignment, computed on first carved layer
            Color[] masked = null;
            for (int li = 0; li < doc.Layers.Count; li++)
            {
                var spec = doc.Layers[li];
                if (!string.IsNullOrEmpty(spec.Image))
                {
                    // The layer's own PNG, placed on the shared canvas at its offset.
                    Texture2D layerTex;
                    using (var fs = OpenRequired(doc.LayerImagePath(spec)))
                        layerTex = Texture2D.FromStream(gd, fs);
                    int lw = layerTex.Width, lh = layerTex.Height;
                    var lpx = new Color[lw * lh];
                    layerTex.GetData(lpx);
                    for (int i = 0; i < lpx.Length; i++)
                        lpx[i] = Color.FromNonPremultiplied(lpx[i].R, lpx[i].G, lpx[i].B, lpx[i].A);
                    layerTex.Dispose();
                    layerTex = CreateMipped(gd, lpx, lw, lh);
                    BuildLayer(doc, spec, layerTex, ownsLayerTexture: true, lpx, lw, lh,
                               new Point(spec.OffsetX, spec.OffsetY), step, thresh);
                    continue;
                }

                // Carved out of the shared image by mask color.
                if (texture == null || doc.Mask == null)
                    throw new InvalidOperationException(
                        $"SpriteSkin: layer '{spec.Name}' has no Image of its own and the " +
                        "binding has no doc Image + Mask to carve it from.");
                assign ??= AssignPixels(gd, doc, pixels, w, h);
                masked ??= new Color[w * h];
                Array.Clear(masked, 0, masked.Length);
                int count = 0;
                for (int i = 0; i < pixels.Length; i++)
                    if (assign[i] == li) { masked[i] = pixels[i]; count++; }
                if (count == 0)
                {
                    Console.WriteLine($"SpriteSkin: layer '{spec.Name}' has no pixels " +
                                      "(mask color unused?) — skipped.");
                    continue;
                }
                var carvedTex = CreateMipped(gd, masked, w, h);
                BuildLayer(doc, spec, carvedTex, ownsLayerTexture: true, masked, w, h, Point.Zero, step, thresh);
            }
            if (_layers.Count == 0)
                throw new InvalidOperationException("SpriteSkin: no layer produced any mesh.");
        }

        _effect = new BasicEffect(gd)
        {
            VertexColorEnabled = true,
            TextureEnabled     = true,
            LightingEnabled    = false,
            World              = Matrix.Identity,
            View               = Matrix.Identity,
        };
    }

    // A texture with a full box-filtered mip chain built from PREMULTIPLIED pixels
    // (filtering straight alpha would bleed the transparent texels' colour into the
    // edges). The art is authored well above its on-screen size — at the default zoom a
    // source texel covers under half a screen pixel — and bilinear alone reads only a
    // 2x2 block, so without mips thin outlines drop texels and shimmer in motion.
    // LinearClamp is trilinear once the levels exist. The image sits in the top-left of
    // a canvas padded out to power-of-two sides (transparent fill): the Reach profile
    // the browser build runs under (WebGL1) cannot mip anything else. So the texture is
    // LARGER than (w, h), and BuildLayer divides its UVs by the texture's size.
    private static Texture2D CreateMipped(GraphicsDevice gd, Color[] pixels, int w, int h)
    {
        int pw = 1, ph = 1;
        while (pw < w) pw <<= 1;
        while (ph < h) ph <<= 1;
        var src = pixels;
        if (pw != w || ph != h)
        {
            src = new Color[pw * ph];
            for (int y = 0; y < h; y++)
                Array.Copy(pixels, y * w, src, y * pw, w);
        }

        var tex = new Texture2D(gd, pw, ph, true, SurfaceFormat.Color);
        tex.SetData(0, null, src, 0, pw * ph);
        int sw = pw, sh = ph;
        for (int level = 1; level < tex.LevelCount; level++)
        {
            int dw = Math.Max(1, sw / 2), dh = Math.Max(1, sh / 2);
            var dst = new Color[dw * dh];
            for (int y = 0; y < dh; y++)
            {
                int y0 = Math.Min(y * 2, sh - 1), y1 = Math.Min(y * 2 + 1, sh - 1);
                for (int x = 0; x < dw; x++)
                {
                    int x0 = Math.Min(x * 2, sw - 1), x1 = Math.Min(x * 2 + 1, sw - 1);
                    Color a = src[y0 * sw + x0], b = src[y0 * sw + x1],
                          c = src[y1 * sw + x0], d = src[y1 * sw + x1];
                    dst[y * dw + x] = new Color(
                        (byte)((a.R + b.R + c.R + d.R + 2) / 4),
                        (byte)((a.G + b.G + c.G + d.G + 2) / 4),
                        (byte)((a.B + b.B + c.B + d.B + 2) / 4),
                        (byte)((a.A + b.A + c.A + d.A + 2) / 4));
                }
            }
            tex.SetData(level, null, dst, 0, dst.Length);
            src = dst; sw = dw; sh = dh;
        }
        return tex;
    }

    // Per-pixel layer index from the color-coded mask: each opaque sprite pixel goes to
    // the layer whose Color is nearest (RGB) at that mask pixel; mask-uncovered pixels
    // go to the catch-all (a layer with no Color), else to layer 0.
    private static int[] AssignPixels(GraphicsDevice gd, SpriteBindingDocument doc,
                                      Color[] sprite, int w, int h)
    {
        Color[] mask;
        using (var fs = OpenRequired(doc.MaskPath))
        using (var mtex = Texture2D.FromStream(gd, fs))
        {
            if (mtex.Width != w || mtex.Height != h)
                throw new InvalidOperationException(
                    $"Mask '{doc.Mask}' is {mtex.Width}x{mtex.Height}, image is {w}x{h} — must match.");
            mask = new Color[w * h];
            mtex.GetData(mask);
        }

        var colors = new (int r, int g, int b, bool has)[doc.Layers.Count];
        int catchAll = -1, firstCarved = -1;
        for (int li = 0; li < doc.Layers.Count; li++)
        {
            if (!string.IsNullOrEmpty(doc.Layers[li].Image)) continue;   // own-image layer:
            if (firstCarved < 0) firstCarved = li;                       // not mask-assigned
            string c = doc.Layers[li].Color;
            if (string.IsNullOrEmpty(c)) { catchAll = li; continue; }
            var (r, g, b) = ParseColor(c);
            colors[li] = (r, g, b, true);
        }
        if (catchAll < 0) catchAll = firstCarved;

        // A layer color claims a pixel only within MaskTolerance — mask pixels matching
        // nothing (unpainted areas, or the artwork itself when the mask was painted on a
        // copy of the sprite) fall to the catch-all.
        int tol = Math.Clamp(doc.MaskTolerance, 1, 255);
        int tolD = 3 * tol * tol;
        int unassigned = 0;
        var assign = new int[w * h];
        for (int i = 0; i < assign.Length; i++)
        {
            assign[i] = -1;
            if (sprite[i].A == 0) continue;
            var m = mask[i];
            if (m.A < 128) { assign[i] = catchAll; unassigned++; continue; }
            int best = catchAll, bestD = tolD;
            for (int li = 0; li < colors.Length; li++)
            {
                if (!colors[li].has) continue;
                int dr = m.R - colors[li].r, dg = m.G - colors[li].g, db = m.B - colors[li].b;
                int d = dr * dr + dg * dg + db * db;
                if (d <= bestD) { bestD = d; best = li; }
            }
            if (best == catchAll && bestD >= tolD) unassigned++;
            assign[i] = best;
        }
        if (unassigned > 0 && doc.Layers[catchAll].Color != null)
            Console.WriteLine($"SpriteSkin: {unassigned} opaque pixels uncovered by the mask " +
                              $"fell back to layer '{doc.Layers[catchAll].Name}'.");
        return assign;
    }

    private static (int r, int g, int b) ParseColor(string s)
    {
        s = s.TrimStart('#');
        if (s.Length != 6) throw new FormatException($"Layer color '{s}' — expected #RRGGBB.");
        return (Convert.ToInt32(s.Substring(0, 2), 16),
                Convert.ToInt32(s.Substring(2, 2), 16),
                Convert.ToInt32(s.Substring(4, 2), 16));
    }

    // Mesh one layer over its pixels and bake its MLS deformer against the layer's bone
    // subset. `w`/`h` are the layer image's own dimensions; `offset` places it on the
    // shared canvas (zero for carved layers, whose image IS the canvas). UVs stay in the
    // layer's own texture space — the offset shifts only the rig-space positions.
    // Requires the bind-pose _world to be resolved already.
    private bool TrySingleRigidBone(SpriteSkinLayer spec, out int bone, out int parent)
    {
        bone = -1; parent = -1;
        for (int i = 0; i < _skeleton.Count; i++)
        {
            if (!spec.IncludesBone(_skeleton.Bones[i].Name)) continue;
            if (bone >= 0) return false;   // multiple bones → needs MLS deformation
            bone = i;
        }
        if (bone < 0) return false;
        parent = _skeleton.Bones[bone].Parent;
        if (parent < 0) return false;
        return (_world[bone].Translation - _world[parent].Translation).LengthSquared() > 1e-6f;
    }

    private void BuildLayer(SpriteBindingDocument doc, SpriteSkinLayer spec,
                            Texture2D layerTex, bool ownsLayerTexture,
                            Color[] px, int w, int h, Point offset, int step, byte thresh)
    {
        Color vertColor = Color.White;
        if (!string.IsNullOrEmpty(spec.Tint))
        {
            var (tr, tg, tb) = ParseColor(spec.Tint);
            vertColor = new Color(tr, tg, tb);
        }

        // Single-bone rigid layer (e.g. head): exact 4-vertex quad over opaque pixels,
        // transformed directly by the bone's similarity transform without MLS.
        if (TrySingleRigidBone(spec, out int rigidBone, out int rigidParent))
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[y * w + x].A >= thresh)
                {
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            if (maxX < 0)
                throw new InvalidOperationException(
                    $"SpriteSkin layer '{spec.Name}': no pixels over AlphaThreshold.");
            // Include the outer edge of the furthest opaque pixel.
            float x0 = minX, y0 = minY, x1 = maxX + 1, y1 = maxY + 1;
            var corners = new[] { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };
            var rest = new Vector2[4];
            var verts = new VertexPositionColorTexture[4];
            for (int i = 0; i < 4; i++)
            {
                verts[i].Color = vertColor;
                verts[i].TextureCoordinate = new Vector2(corners[i].X / layerTex.Width, corners[i].Y / layerTex.Height);
                rest[i] = doc.ImageToRig(corners[i] + offset.ToVector2());
            }
            Vector2 bindA = _world[rigidParent].Translation;
            Vector2 bindDir = _world[rigidBone].Translation - bindA;
            var rigidLayer = new Layer
            {
                Name = spec.Name, Spec = spec, Texture = layerTex, OwnsTexture = ownsLayerTexture,
                BaseColor = vertColor,
                Verts = verts,
                Indices = new short[] { 0, 1, 2, 0, 2, 3 },
                RigLocal = new Vector2[4],
                RigidBone = rigidBone, RigidParent = rigidParent,
                RigidBindA = bindA, RigidBindDir = bindDir,
                RigidBindInvLen2 = 1f / bindDir.LengthSquared(),
                RestRig = rest,
            };
            _layers.Add(rigidLayer);
            VertexCount   += 4;
            TriangleCount += 2;
            return;
        }

        int cols = (w + step - 1) / step, rows = (h + step - 1) / step;
        var cornerIndex = new int[(cols + 1) * (rows + 1)];
        Array.Fill(cornerIndex, -1);
        var positions = new List<Vector2>();   // image px, corners deduped within the layer
        var indices   = new List<short>();

        int Corner(int cx, int cy)
        {
            int key = cy * (cols + 1) + cx;
            if (cornerIndex[key] >= 0) return cornerIndex[key];
            positions.Add(new Vector2(Math.Min(cx * step, w), Math.Min(cy * step, h)));
            cornerIndex[key] = positions.Count - 1;
            return cornerIndex[key];
        }

        for (int cy = 0; cy < rows; cy++)
        for (int cx = 0; cx < cols; cx++)
        {
            int x1 = Math.Min((cx + 1) * step, w), y1 = Math.Min((cy + 1) * step, h);
            bool keep = false;
            for (int y = cy * step; y < y1 && !keep; y++)
            for (int x = cx * step; x < x1; x++)
                if (px[y * w + x].A >= thresh) { keep = true; break; }
            if (!keep) continue;

            int a = Corner(cx, cy),         b = Corner(cx + 1, cy);
            int c = Corner(cx + 1, cy + 1), d = Corner(cx, cy + 1);
            if (positions.Count > short.MaxValue)
                throw new InvalidOperationException(
                    $"SpriteSkin layer '{spec.Name}' mesh too dense ({positions.Count} verts) — raise MeshStep.");
            indices.Add((short)a); indices.Add((short)b); indices.Add((short)c);
            indices.Add((short)a); indices.Add((short)c); indices.Add((short)d);
        }
        if (positions.Count == 0)
            throw new InvalidOperationException(
                $"SpriteSkin layer '{spec.Name}': no pixels over AlphaThreshold.");

        var layer = new Layer
        {
            Name = spec.Name, Spec = spec, Texture = layerTex, OwnsTexture = ownsLayerTexture,
            BaseColor = vertColor,
            Indices = indices.ToArray(),
            Verts = new VertexPositionColorTexture[positions.Count],
            RigLocal = new Vector2[positions.Count],
        };
        var restRig = new Vector2[positions.Count];
        for (int i = 0; i < positions.Count; i++)
        {
            layer.Verts[i].Color = vertColor;
            layer.Verts[i].TextureCoordinate = new Vector2(positions[i].X / layerTex.Width,
                                                             positions[i].Y / layerTex.Height);   // padded — see CreateMipped
            restRig[i] = doc.ImageToRig(positions[i] + offset.ToVector2());
        }

        layer.Handles = SkinHandleLayout.Create(_skeleton, step: doc.HandleStep, includeBone: spec.IncludesBone);
        if (layer.Handles.Count < 2)
            throw new InvalidOperationException(
                $"SpriteSkin layer '{spec.Name}': bone patterns match too few handles " +
                "(need ≥ 2 — check the Bones list against the rig).");
        var restHandles = new Vector2[layer.Handles.Count];
        layer.Handles.Sample(_world, restHandles);   // _world = bind pose here
        layer.Mls = MlsDeformer.Bake(restRig, restHandles,
                                     Math.Max(3, doc.MaxHandles), MathF.Max(0.5f, doc.WeightAlpha));
        layer.PosedHandles = new Vector2[layer.Handles.Count];

        _layers.Add(layer);
        VertexCount   += positions.Count;
        TriangleCount += layer.Indices.Length / 3;
    }

    // Identity-root forward pass into the private world buffer. Same math as
    // SkeletonPose.ComputeWorld, but does not touch the pose's cached world (the
    // animator and glow systems may still be reading theirs, resolved under the
    // real root).
    private void ComputeWorldLocal(SkeletonPose pose)
    {
        for (int i = 0; i < pose.Count; i++)
        {
            var local  = pose.Local[i].ToAffine();
            int parent = _skeleton.Bones[i].Parent;
            _world[i]  = parent < 0 ? local : _world[parent] * local;
        }
    }

    // Deform to `pose` and draw all layers back-to-front. `root` is the same whole-rig
    // placement the skeleton renderer gets (position, SkeletonScale, facing flip);
    // `cameraTransform` the same world→screen matrix SpriteBatch gets. Must be called
    // OUTSIDE SpriteBatch Begin/End (it issues its own device draws, PrimitiveBatch-
    // style). fill=false deforms without rendering — for a wireframe-only overlay.
    // `flash` (0..1) whitens the whole skin — the hit flash, driven by
    // Drawing/HitFlash.cs. It has to be a second additive pass rather than a tint:
    // BasicEffect outputs texture × vertex colour, which can darken artwork but never
    // brighten it.
    // `light` (optional) shades each vertex by the terrain light at its world position, so
    // the character darkens with the stage; null draws the artwork unlit.
    // `shade` (0..1) darkens the whole skin on top of that — the walk into a doorway's dark
    // (EnterDoorAction.DarkenFor); 1 = untouched.
    public void Draw(Matrix cameraTransform, SkeletonPose pose, in Affine2 root, bool fill = true,
                     float flash = 0f, IReadOnlyList<string> front = null,
                     TerrainLightField light = null, float shade = 1f)
    {
        OrderLayers(front);
        if (pose.Count != _skeleton.Count)
            throw new ArgumentException("Pose rig doesn't match the binding's rig.");

        ComputeWorldLocal(pose);
        foreach (var layer in _layers)
        {
            Vector2 centerRig;
            if (layer.RigidBone >= 0)
            {
                Vector2 a1 = _world[layer.RigidParent].Translation;
                Vector2 d1 = _world[layer.RigidBone].Translation - a1;
                float c = (layer.RigidBindDir.X * d1.X + layer.RigidBindDir.Y * d1.Y) * layer.RigidBindInvLen2;
                float s = (layer.RigidBindDir.X * d1.Y - layer.RigidBindDir.Y * d1.X) * layer.RigidBindInvLen2;
                Vector2 sum = Vector2.Zero;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 rel = layer.RestRig[i] - layer.RigidBindA;
                    Vector2 rl = new(a1.X + c * rel.X - s * rel.Y, a1.Y + s * rel.X + c * rel.Y);
                    layer.RigLocal[i] = rl;
                    sum += rl;
                }
                centerRig = sum * 0.25f;
            }
            else
            {
                layer.Handles.Sample(_world, layer.PosedHandles);
                layer.Mls.Deform(layer.PosedHandles, layer.RigLocal);
                Vector2 sum = Vector2.Zero;
                for (int i = 0; i < layer.PosedHandles.Length; i++) sum += layer.PosedHandles[i];
                centerRig = sum / layer.PosedHandles.Length;
            }

            // Sample terrain light once per layer (~1 tile wide) rather than per vertex.
            Color col = layer.BaseColor;
            float b = light != null ? light.BrightnessAtWorld(root.TransformPoint(centerRig)) : 1f;
            b *= Math.Clamp(shade, 0f, 1f);
            if (b < 1f)
                col = new Color((byte)(col.R * b), (byte)(col.G * b), (byte)(col.B * b), col.A);
            for (int i = 0; i < layer.Verts.Length; i++)
            {
                Vector2 p = root.TransformPoint(layer.RigLocal[i]);
                layer.Verts[i].Position = new Vector3(p, 0f);
                layer.Verts[i].Color = col;
            }
        }
        if (!fill) return;

        var vp = _gd.Viewport;
        _effect.World      = cameraTransform;
        _effect.Projection = Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, 1);

        _gd.BlendState        = BlendState.AlphaBlend;
        _gd.DepthStencilState = DepthStencilState.None;
        _gd.RasterizerState   = RasterizerState.CullNone;
        _gd.SamplerStates[0]  = SamplerState.LinearClamp;

        DrawLayers();

        if (flash <= 0f) return;

        float diffuse = ComputeFlashDiffuse(flash, ReducedFlashes);
        if (diffuse <= 0f) return;

        _gd.BlendState = AdditivePremultiplied;
        _effect.DiffuseColor = new Vector3(diffuse);
        DrawLayers();
        _effect.DiffuseColor = Vector3.One;
        _gd.BlendState       = BlendState.AlphaBlend;
    }

    private void DrawLayers()
    {
        foreach (var layer in _order)
        {
            _effect.Texture = layer.Texture;
            foreach (var pass in _effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                _gd.DrawUserIndexedPrimitives(PrimitiveType.TriangleList,
                    layer.Verts, 0, layer.Verts.Length, layer.Indices, 0, layer.Indices.Length / 3);
            }
        }
    }

    // Back-to-front draw order for this frame: the bound order, except that a layer owning
    // any bone in `front` (a clip's InFront window) moves forward: a layer behind the torso
    // moves to just above the torso ("chest"), while a layer already above the torso (e.g.,
    // an arm drawn under scarf/head during ledge hang) promotes to the very front so the
    // helmet/head does not swallow the raised limb. Single-layer skins are left alone.
    private readonly List<Layer> _order = new();
    private void OrderLayers(IReadOnlyList<string> front)
    {
        _order.Clear();
        _order.AddRange(_layers);
        if (front == null || front.Count == 0 || _layers.Count < 2) return;
        Layer torso = null;
        foreach (var l in _layers)
            if (l.Spec?.Bones is { Count: > 0 } && l.Spec.IncludesBone("chest")) { torso = l; break; }
        if (torso == null) return;
        foreach (var l in _layers)
        {
            if (l == torso || l.Spec?.Bones is not { Count: > 0 }) continue;
            bool wanted = false;
            foreach (var b in front) if (l.Spec.IncludesBone(b)) { wanted = true; break; }
            if (!wanted) continue;
            int at = _order.IndexOf(l);
            int torsoAt = _order.IndexOf(torso);
            _order.RemoveAt(at);
            if (at < torsoAt)
                _order.Insert(_order.IndexOf(torso) + 1, l);
            else
                _order.Add(l);
        }
    }

    // §5B.2: lowered from 2.5 to 0.9 so additive hit flashes highlight the character
    // cleanly without washing out the scarf, ears, or dark ink contours.
    public const float FlashGain              = 0.9f;
    public const float ReducedFlashMaxDiffuse = 0.35f;

    // §7F accessibility hook: caps additive skin flash brightness gently when enabled.
    public static bool ReducedFlashes { get; set; }

    public static float ComputeFlashDiffuse(float flash, bool reducedFlashes)
    {
        float clamped = MathHelper.Clamp(flash, 0f, 1f);
        if (clamped <= 0f) return 0f;
        float diffuse = clamped * FlashGain;
        return reducedFlashes ? MathF.Min(diffuse, ReducedFlashMaxDiffuse) : diffuse;
    }

    public static float ComputeFlashDiffuse(float flash)
        => ComputeFlashDiffuse(flash, ReducedFlashes);

    private static readonly BlendState AdditivePremultiplied = new()
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.One,
    };

    // Bounds of the last Draw's deformed mesh, including art beyond the rig (ears,
    // weapons, clothing). Draw(..., fill: false) measures without submitting triangles.
    public void GetDrawBounds(out Vector2 min, out Vector2 max)
    {
        min = new Vector2(float.MaxValue);
        max = new Vector2(float.MinValue);
        foreach (var layer in _layers)
        foreach (var vertex in layer.Verts)
        {
            var p = new Vector2(vertex.Position.X, vertex.Position.Y);
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
    }

    // Overlay layer triangle edges as SpriteBatch lines. Positions come from the
    // last Draw (fill:false for wireframe-only); onlyLayer selects an editor layer.
    public void DrawWireframe(DrawContext ctx, Color color, float thickness = 1f, string onlyLayer = null)
    {
        foreach (var layer in _layers)
        {
            if (onlyLayer != null && !string.Equals(layer.Name, onlyLayer, StringComparison.OrdinalIgnoreCase))
                continue;
            for (int t = 0; t < layer.Indices.Length; t += 3)
            {
                var pa = layer.Verts[layer.Indices[t]].Position;
                var pb = layer.Verts[layer.Indices[t + 1]].Position;
                var pc = layer.Verts[layer.Indices[t + 2]].Position;
                Vector2 a = new(pa.X, pa.Y), b = new(pb.X, pb.Y), c = new(pc.X, pc.Y);
                ctx.Line(a, b, color, thickness);
                ctx.Line(b, c, color, thickness);
                ctx.Line(c, a, color, thickness);
            }
        }
    }

    public void Dispose()
    {
        _effect.Dispose();
        foreach (var layer in _layers)
            if (layer.OwnsTexture) layer.Texture.Dispose();
        if (_ownsBaseTexture) _baseTexture?.Dispose();
    }
}
