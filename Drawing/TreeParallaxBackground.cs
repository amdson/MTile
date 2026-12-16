using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Screen-space backdrop drawn before the world pass (same contract as ParallaxBackground).
public interface IBackdrop
{
    void Draw(SpriteBatch sb, Camera camera, Vector2 screenCenter);
}

/*
God rays
- angle
- width
- number of gradiations (god rays should be golden light of stacked layers of increasing brightness)
- layer (behind/before some trees)
- distance from screen
- should all appear to come from a point far upper right off screen (we may need trig to calculate start point / angle)
*/

// Procedural forest backdrop: one tree PNG scattered across several depth layers,
// each scrolling at its own fraction of the camera's motion. Tree placement is a
// periodic 1-D lattice of slots per layer; every per-tree choice (skip, height,
// aspect, flip, giant) is hashed from the slot index. Far layers are smaller,
// foggier, and slower; a small chance of "giant" trees on the horizon layers keeps
// the skyline from reading as a uniform hedge. Below the nearest tree line: grass,
// then dirt, then deep-rock fills so digging underground fades to dark.
//
// Each layer is BAKED ONCE into a horizontally-wrapping RenderTarget2D strip and
// then scrolled with 1:1 pixel mapping. Drawing the (huge) tree PNG directly every
// frame minifies it ~10-40x at subpixel positions, which shimmers under camera
// motion; baking rasterizes each tree exactly once so the field is pixel-stable.
public sealed class TreeParallaxBackground : IBackdrop, IDisposable
{
    // Tree art variants. Enum values are indices into _trees, so the order here
    // must match Game1's loading order: tree.png, redwood_tree.png,
    // deadwood_tree.png, trees_all_layers.png. Out-of-range values clamp.
    public enum TreeType
    {
        Pine      = 0, // tree.png — the original spruce/pine
        Broadleaf = 1, // redwood_tree.png — round deciduous canopy
        Snag      = 2, // deadwood_tree.png — bare dead trunk
        Conifer   = 3, // trees_all_layers.png — tall red-trunk conifer
    }

    private readonly GraphicsDevice _device;
    private readonly Texture2D[] _trees; // indexed by TreeType
    private readonly Texture2D _pixel;

    // ---- Atmospheric perspective (retune by eye) --------------------------------
    // The illustrated trees carry black outlines and saturated greens — more
    // contrast than the play layer in front of them, which flattens the picture.
    // Every plane is therefore pushed back at BAKE time (zero per-frame cost):
    // desaturated, then lerped toward Fog, both growing with depth as
    // t = 1 - Proj(Z) (0 at the play plane, -> 1 at the horizon), so the planes
    // separate from each other and none of them out-contrasts the gameplay.
    //
    // Colour the trees fade toward. Cool and a touch green so lifted outlines land
    // on grey-green rather than a chalky blue, and so the warm god rays still pop.
    public Color Fog        = new Color(146, 172, 176);
    // Fog fraction on a plane at the play depth (Z = 0): the floor every tree gets,
    // i.e. how far the black outlines of the NEAREST trunks are lifted.
    public const float FogNear = 0.28f;
    // Fog fraction a plane approaches at the horizon (Z -> inf).
    public const float FogFar  = 0.60f;
    // Saturation removed at the play depth / at the horizon (0 = art as drawn,
    // 1 = greyscale). Applied before the fog, so it bites the mid-tones the fog
    // lerp leaves most colourful.
    public const float DesatNear = 0.15f;
    public const float DesatFar  = 0.45f;
    // Vertical tilt of the bake-time fog: added to a layer's fog linearly
    // with height, 0 at the strip bottom (ground line) up to +FogSlope at the top,
    // so treetops fade into the sky first. 0 = uniform fog.
    public float FogSlope   = 0.3f;
    // -----------------------------------------------------------------------------

    public Color SkyTop     = new Color(120, 168, 214);
    public Color SkyHorizon = new Color(196, 214, 226);
    public Color Grass      = new Color(74, 110, 58);
    public Color Dirt       = new Color(72, 54, 40);
    public Color DeepRock   = new Color(34, 26, 22);
    public Color VoidMist   = new Color(132, 160, 168);
    public Color VoidDeep   = new Color(34, 46, 56);

    // Optional per-stage presentation overrides (surface Y anchor, damped vertical parallax,
    // ray strength, atmospheric wash, floating-island void mist). Null keeps default behavior.
    public StageBackdrop Backdrop { get; set; }

    // Perspective model: pinhole camera, depth measured in focal lengths. A plane
    // at depth Z projects with factor s = 1/(1+Z) (similar triangles) — and that
    // ONE factor is simultaneously the plane's parallax rate, its size scale, and
    // how far its ground line has converged toward the vanishing horizon. Z = 0
    // would be the play plane (s = 1); Z → ∞ pins to the horizon (s → 0).
    internal static float Proj(float z) => 1f / (1f + z);

    // Pure camera-relative vertical tracking helper shared by Draw and unit tests.
    // When `backdrop` is null, reproduces the legacy absolute cameraY formula identically.
    public static float ComputeCamYTrack(float cameraY, float zoom, int screenH,
                                         float baseParallaxY, StageBackdrop backdrop)
    {
        if (backdrop == null)
            return cameraY * baseParallaxY * zoom;
        float lift = screenH * backdrop.LiftFrac;
        return (cameraY - backdrop.SurfaceY) * zoom * (baseParallaxY * backdrop.ParallaxYScale) - lift;
    }

    public static float ComputeLayerGroundY(int screenH, float horizonFrac, float groundDrop,
                                            float camYTrack, float layerZ)
        => horizonFrac * screenH + (groundDrop - camYTrack) * Proj(layerZ);

    public static float ComputeRayScale(StageBackdrop backdrop)
        => backdrop == null ? 1f : Math.Clamp(backdrop.RayStrength, 0f, 1f);

    // Screen fraction of the VANISHING horizon (eye level) — the line all ground
    // planes converge to as Z → ∞.
    public float HorizonFrac = 0.575f;
    // World px the ground plane sits below eye level; each layer's ground line is
    // horizonBase + GroundDrop * Proj(Z), so nearer planes sit proportionally lower.
    public float GroundDrop = 184f;
    // Vertical parallax as a fraction of FULL perspective consistency. The world
    // pass shifts everything by -camY * Zoom screen px, so a consistent plane at
    // depth Z moves at -camY * Zoom * Proj(Z): at 1 a Z=0 plane tracks the real
    // terrain 1:1 (the zoom factor is applied at draw time from the live camera).
    // <1 deliberately damps the skyline's vertical pumping; 0 pins it.
    public float ParallaxY = 1f;
    // Depth shading: how much a plane darkens with distance. A plane at depth Z is
    // scaled by 1 - DepthShade*(1-Proj(Z)) — unshaded at the play plane, approaching
    // full DepthShade darkening at the horizon. 0 disables. Applied to tree tint
    // (bake time) and the grasa s bands, before fog.
    public float DepthShade = 0.75f;

    private Color Shade(Color c, float z)
    {
        float k = 1f - DepthShade * (1f - Proj(z));
        return new Color((int)(c.R * k), (int)(c.G * k), (int)(c.B * k), c.A);
    }

    // Depth-derived atmosphere for a plane; the layer's own FogAmount stacks on top
    // as a per-layer art override.
    private static float FogAt(in Layer layer, float z) =>
        Math.Clamp(FogNear + (FogFar - FogNear) * (1f - Proj(z)) + layer.FogAmount, 0f, 1f);
    private static float DesatAt(float z) =>
        Math.Clamp(DesatNear + (DesatFar - DesatNear) * (1f - Proj(z)), 0f, 1f);

    // Greyscale twin of a tree texture. A sprite tint can only multiply, so it
    // can't desaturate; drawing this twin over the original at alpha d is an exact
    // lerp toward luminance wherever the art is opaque. Luminance is linear, so
    // this is right whether the source is straight or premultiplied alpha.
    private Texture2D BuildGrey(Texture2D src)
    {
        var data = new Color[src.Width * src.Height];
        src.GetData(data);
        for (int i = 0; i < data.Length; i++)
        {
            var c = data[i];
            byte l = (byte)((c.R * 77 + c.G * 150 + c.B * 29) >> 8);
            data[i] = new Color(l, l, l, c.A);
        }
        var tex = new Texture2D(_device, src.Width, src.Height);
        tex.SetData(data);
        return tex;
    }

    private struct Layer
    {
        public TreeType Tree;    // which tree art this layer uses
        public float Z;          // depth in focal lengths; parallax + scale = Proj(Z)
        public float TreeHeight; // base tree height in WORLD px (play-plane scale)
        public float Spacing;    // slot spacing in WORLD px; on screen it's Spacing*Proj(Z)
        public int SlotCount;    // slots per baked strip; period = Spacing*Proj(Z)*SlotCount
        public int SkipPct;      // % of slots left empty (sparseness)
        public float FogAmount;  // EXTRA fog on top of the depth-derived FogAt (art override; 0 = none)
        public int Seed;
    }

    // Back to front (descending Z). Everything geometric — parallax, tree size,
    // spacing, ground-line height — derives from Z via Proj; only fog stays as an
    // art-directed knob. Z values converted from the previously tuned parallax
    // factors (Z = 1/Px - 1), so the composition is unchanged.
    // Tree indices: 0 = pine, 1 = broadleaf (redwood_tree.png), 2 = deadwood snag,
    // 3 = red-trunk conifer (trees_all_layers.png).
    //
    // Organized as depth BANDS, each holding several species at small Z offsets so
    // every distance shows a mixed forest. Within a band the layers use wider
    // spacing + higher skip than a solo layer would, so the combined density stays
    // in the same range while the species interleave.
    private readonly Layer[] _layers =
    {
        // -- Far horizon (Z ~ 5.0-4.2): giant silhouettes against the sky --------
        new Layer { Tree = TreeType.Pine, Z = 14.0f, TreeHeight = 19200f, Spacing = 300f, SlotCount = 48, SkipPct = 85, FogAmount = 0f, Seed = 11 },
    
        new Layer { Tree = TreeType.Pine, Z = 9.0f, TreeHeight = 8200f, Spacing = 300f, SlotCount = 48, SkipPct = 85, FogAmount = 0f, Seed = 101 },
        new Layer { Tree = TreeType.Pine, Z = 9.1f, TreeHeight = 2200f, Spacing = 300f, SlotCount = 48, SkipPct = 25, FogAmount = 0f, Seed = 102 },
        new Layer { Tree = TreeType.Conifer, Z = 9.2f, TreeHeight = 2200f, Spacing = 300f, SlotCount = 48, SkipPct = 25, FogAmount = 0f, Seed = 103 },

        // new Layer { Tree = TreeType.Conifer, Z = 4.7f, TreeHeight = 3600f, Spacing = 500f, SlotCount = 48, SkipPct = 55, GiantPct = 35, FogAmount = 0.71f, Seed = 131 },
        // new Layer { Tree = TreeType.Broadleaf, Z = 4.4f, TreeHeight = 3700f, Spacing = 500f, SlotCount = 40, SkipPct = 60, GiantPct = 35,  FogAmount = 0.70f, Seed = 149 },
        // -- Deep forest (Z ~ 3.6-2.8) -------------------------------------------

        new Layer { Tree = TreeType.Pine, Z = 6.6f, TreeHeight = 3800f, Spacing = 300f, SlotCount = 32, SkipPct = 60, FogAmount = 0f, Seed = 242 },
        // new Layer { Tree = TreeType.Conifer, Z = 3.4f, TreeHeight = 1950f, Spacing = 340f, SlotCount = 32, SkipPct = 45, FogAmount = 0f, Seed = 259 },
        // new Layer { Tree = TreeType.Broadleaf, Z = 3.1f, TreeHeight = 2800f, Spacing = 380f, SlotCount = 32, SkipPct = 55, FogAmount = 0f, Seed = 202 },
        new Layer { Tree = TreeType.Snag, Z = 6.9f, TreeHeight = 3400f, Spacing = 900f, SlotCount = 12, SkipPct = 70, FogAmount = 0f, Seed = 218 },


        new Layer { Tree = TreeType.Pine, Z = 4.6f, TreeHeight = 3300f, Spacing = 300f, SlotCount = 32, SkipPct = 60, FogAmount = 0f, Seed = 242 },
        new Layer { Tree = TreeType.Conifer, Z = 4.4f, TreeHeight = 2950f, Spacing = 340f, SlotCount = 32, SkipPct = 65, FogAmount = 0f, Seed = 259 },
        new Layer { Tree = TreeType.Broadleaf, Z = 4.1f, TreeHeight = 2800f, Spacing = 380f, SlotCount = 32, SkipPct = 65, FogAmount = 0f, Seed = 202 },
        new Layer { Tree = TreeType.Snag, Z = 3.9f, TreeHeight = 2800f, Spacing = 900f, SlotCount = 12, SkipPct = 70, FogAmount = 0f, Seed = 218 },

        // -- Mid-ground (Z ~ 2.4-1.6) --------------------------------------------
        new Layer { Tree = TreeType.Conifer, Z = 2.4f, TreeHeight = 2250f, Spacing = 260f, SlotCount = 48, SkipPct = 45, FogAmount = 0.0f, Seed = 303 },
        new Layer { Tree = TreeType.Pine, Z = 2.2f, TreeHeight = 2300f, Spacing = 280f, SlotCount = 48, SkipPct = 50, FogAmount = 0.0f, Seed = 317 },
        new Layer { Tree = TreeType.Broadleaf, Z = 2.0f, TreeHeight = 2400f, Spacing = 300f, SlotCount = 32, SkipPct = 60, FogAmount = 0.0f, Seed = 331 },
        new Layer { Tree = TreeType.Snag, Z = 1.9f, TreeHeight = 2500f, Spacing = 700f, SlotCount = 16, SkipPct = 70, FogAmount = 0.0f, Seed = 271 },
        new Layer { Tree = TreeType.Conifer, Z = 1.7f, TreeHeight = 1150f, Spacing = 270f, SlotCount = 48, SkipPct = 55, FogAmount = 0.0f, Seed = 383 },
        
        // // -- Near (Z ~ 1.2-0.6) --------------------------------------------------
        new Layer { Tree = TreeType.Conifer, Z = 1.2f, TreeHeight = 1850f, Spacing = 320f, SlotCount = 32, SkipPct = 55, FogAmount = 0.0f, Seed = 359 },
        new Layer { Tree = TreeType.Broadleaf, Z = 0.9f, TreeHeight = 1750f, Spacing = 360f, SlotCount = 32, SkipPct = 60, FogAmount = 0.0f, Seed = 386 },
        new Layer { Tree = TreeType.Pine, Z = 0.7f, TreeHeight = 1700f, Spacing = 340f, SlotCount = 32, SkipPct = 60, FogAmount = 0.0f, Seed = 397 },
        
        // // -- Front (Z ~ 0.45-0.25): the planes framing the play space ------------
        new Layer { Tree = TreeType.Snag, Z = 0.45f, TreeHeight = 900f, Spacing = 400f, SlotCount = 24, SkipPct = 60, FogAmount = 0.0f, Seed = 411 },
        new Layer { Tree = TreeType.Conifer, Z = 0.35f, TreeHeight = 1300f, Spacing = 160f, SlotCount = 48, SkipPct = 65, FogAmount = 0.0f, Seed = 404 },
        new Layer { Tree = TreeType.Pine, Z = 0.25f, TreeHeight =  1200f, Spacing = 300f, SlotCount = 32, SkipPct = 70, FogAmount = 0.0f, Seed = 423 },
        new Layer { Tree = TreeType.Pine, Z = 0.0f, TreeHeight =  1200f, Spacing = 300f, SlotCount = 32, SkipPct = 90, FogAmount = 0.0f, Seed = 423 },

    };

    // public BuildLayers

    private RenderTarget2D[] _strips;
    private int _builtScreenH; // rebuild trigger — strips are sized off the screen height

    public TreeParallaxBackground(GraphicsDevice device, Texture2D[] trees, Texture2D pixel)
    {
        _device = device;
        _trees = trees;
        _pixel = pixel;
    }

    // God rays: golden beams fanning out from a sun point far off the upper-right.
    // Each ray is a stack of Gradations rotated strips sharing one axis — outer
    // strips wide and dim, inner ones narrow and brighter — drawn additively so
    // the stack reads as a soft-edged shaft of light.
    public struct GodRay
    {
        public float AnchorX;   // where the ray crosses the screen bottom at camera 0, px
        public float Z;         // depth in focal lengths; parallax + width scale = Proj(Z)
        public float Width;     // outer shaft width in WORLD px; on screen it's Width*Proj(Z)
        public int Gradations;  // stacked brightness steps
        public float Alpha;     // total core brightness (summed over gradations)
    }

    // Sun position the rays converge on, as fractions of screen size (off-screen
    // upper right). The per-ray angle is derived from this point by trig in DrawRays.
    public Vector2 SunFrac = new Vector2(1.35f, -1.00f);
    // Screen-blended, so this is the hue the light pulls toward (screen saturates
    // toward white gracefully; brighter values than the old additive tuning are fine).
    public Color RayColor = new Color(255, 200, 110);
    // Transmission filter: inside a shaft the scene is multiplied toward this color
    // (light passing through, picking up warmth) before the screen pass adds glow.
    public Color RayTransmission = new Color(236, 202, 148);
    // 0 = no filtering, 1 = full multiply by RayTransmission inside the shaft.
    public float RayFilter = 0.20f;

    // Screen: out = src*(1-dst) + dst — light-on-light that saturates toward white
    // asymptotically instead of clipping like plain additive.
    private static readonly BlendState ScreenBlend = new BlendState
    {
        ColorSourceBlend      = Blend.InverseDestinationColor,
        ColorDestinationBlend = Blend.One,
        AlphaSourceBlend      = Blend.InverseDestinationAlpha,
        AlphaDestinationBlend = Blend.One,
    };
    // Multiply shaped by the (premultiplied) wedge alpha: out = dst*(a*tint + (1-a))
    // — full tint filter at the shaft core, untouched scene outside it.
    private static readonly BlendState MultiplyBlend = new BlendState
    {
        ColorSourceBlend      = Blend.DestinationColor,
        ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend      = Blend.DestinationAlpha,
        AlphaDestinationBlend = Blend.InverseSourceAlpha,
    };
    // True fog lerp, landing only where the target has content:
    // out = fogColor*f*dstA + dst*(1-f). Unlike a sprite tint (which multiplies and
    // can never brighten), this LIFTS dark texels toward the fog color — outlines
    // and deep greens actually fade with distance. Used on the baked strips.
    private static readonly BlendState FogLerpBlend = new BlendState
    {
        ColorSourceBlend      = Blend.DestinationAlpha,
        ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend      = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };
    // Scroll-space period the ray anchors repeat over, in screens.
    public float RayPeriodScreens = 2.5f;
    // How much the innermost (brightest) gradation narrows relative to the outer
    // cone: 0 = all gradations full width, 1 = innermost pinches to nothing.
    public float GradationTaper = 0.45f;

    // Hand-tunable, like _layers. Z pairs each ray with a tree-plane depth (same
    // Proj factor drives its parallax and on-screen widdth); AfterLayer slots it
    // between planes (in front of layers <= AfterLayer). Z and world Width values
    // converted from the previous screen-space tuning, so the look is unchanged.
    private readonly GodRay[] _rays =
    {
        new GodRay { AnchorX =  150f, Z = 1.4f, Width = 340f, Gradations = 4, Alpha = 0.9f  },
        new GodRay { AnchorX =  700f, Z = 1.3f, Width = 2250f, Gradations = 4, Alpha = 0.90f },
        new GodRay { AnchorX = 1250f, Z =  1.3f, Width = 1600f, Gradations = 3, Alpha = 0.95f },
        new GodRay { AnchorX =  450f, Z =  3.3f, Width = 1320f, Gradations = 5, Alpha = 0.98f },
        new GodRay { AnchorX = 1600f, Z =  3.3f, Width =  630f, Gradations = 4, Alpha = 0.90f },
        new GodRay { AnchorX = 1000f, Z =  3.3f, Width =  930f, Gradations = 5, Alpha = 0.95f },
        new GodRay { AnchorX = 1000f, Z =  0.3f, Width =  930f, Gradations = 5, Alpha = 0.95f },
    };

    // Layer indices in descending-Z draw order; built lazily (layer tables are fixed at runtime).
    private int[] _order;

    private int[] BuildOrder()
    {
        var order = new int[_layers.Length];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        for (int i = 1; i < order.Length; i++)  // stable insertion sort, desc Z
            for (int j = i; j > 0 && _layers[order[j]].Z > _layers[order[j - 1]].Z; j--)
                (order[j], order[j - 1]) = (order[j - 1], order[j]);
        return order;
    }

    // Draw-order slot for a light element at depth z: after the last plane at least
    // as deep (ties: plane occludes light); -1 = behind all planes.
    private int SlotOfZ(float z)
    {
        int slot = -1;
        for (int k = 0; k < _order.Length && _layers[_order[k]].Z >= z; k++) slot = k;
        return slot;
    }

    private bool HasLight(int slot)
    {
        foreach (var r in _rays) if (SlotOfZ(r.Z) == slot) return true;
        return false;
    }

    // Two passes, each in its own batch (callers End the main wrap batch around
    // this): first MULTIPLY filters the scene inside each shaft toward the warm
    // transmission color (light passing through, picking up hue), then SCREEN lays
    // the golden glow on top without clipping to white.
    private void DrawRays(SpriteBatch sb, int afterLayer, float camX, int screenW, int screenH)
    {
        _wedge ??= BuildWedge();
        var sun = new Vector2(SunFrac.X * screenW, SunFrac.Y * screenH);
        float period = RayPeriodScreens * screenW;

        Span<(int ray, float rot, float len)> vis =
            stackalloc (int, float, float)[_rays.Length * 3];
        int n = 0;
        for (int i = 0; i < _rays.Length; i++)
        {
            ref readonly var ray = ref _rays[i];
            if (SlotOfZ(ray.Z) != afterLayer) continue;

            float ax0 = ray.AnchorX - camX * Proj(ray.Z);
            ax0 = ((ax0 % period) + period) % period;
            float halfW = ray.Width * Proj(ray.Z) * 1.3f * 0.5f;

            for (int k = -1; k <= 1; k++)
            {
                float ax = ax0 + k * period;
                var d = new Vector2(ax, screenH) - sun;
                if (d.Y <= 0f) continue;
                float xTop = sun.X - d.X * sun.Y / d.Y;
                float lo = MathF.Min(xTop, ax) - halfW;
                float hi = MathF.Max(xTop, ax) + halfW;
                if (hi < 0f || lo > screenW) continue;
                vis[n++] = (i, MathF.Atan2(d.Y, d.X), d.Length() * 1.3f);
            }
        }
        if (n == 0) return;

        float rayScale = ComputeRayScale(Backdrop);
        if (rayScale <= 0f) return;

        float effFilter = RayFilter * rayScale;
        if (effFilter > 0f)
        {
            var filter = Color.Lerp(Color.White, RayTransmission, effFilter);
            sb.Begin(blendState: MultiplyBlend);
            for (int j = 0; j < n; j++)
            {
                ref readonly var ray = ref _rays[vis[j].ray];
                sb.Draw(_wedge, sun, null, filter, vis[j].rot,
                        new Vector2(0f, WedgeH / 2f),
                        new Vector2(vis[j].len / WedgeW, ray.Width * Proj(ray.Z) * 1.3f / WedgeH),
                        SpriteEffects.None, 0f);
            }
            sb.End();
        }

        sb.Begin(blendState: ScreenBlend);
        for (int j = 0; j < n; j++)
        {
            ref readonly var ray = ref _rays[vis[j].ray];
            float rs = Proj(ray.Z);

            for (int g = 0; g < ray.Gradations; g++)
            {
                float w = ray.Width * rs * (1f - GradationTaper * g / (float)ray.Gradations);
                float a = (ray.Alpha * rayScale) / ray.Gradations;
                sb.Draw(_wedge, sun, null, RayColor * a, vis[j].rot,
                        new Vector2(0f, WedgeH / 2f),
                        new Vector2(vis[j].len / WedgeW, w * 1.3f / WedgeH), SpriteEffects.None, 0f);
            }
        }
        sb.End();
    }

    // ---- Mist planes ------------------------------------------------------------
    // Fog with structure: translucent noise bands hanging IN the depth stack as
    // their own planes. Each one softens everything behind it (trees, bands, sky)
    // and leaves nearer planes crisp, scrolling at its own Proj(Z) parallax. This is
    // the spatial component of fog; the uniform contrast collapse on the tree
    // strips themselves (FogLerpBlend at bake) sits underneath it.
    public struct MistPlane
    {
        public float Z;        // depth: draw slot + parallax, like everything else
        public float Height;   // band height in WORLD px above its ground line
        public float Scale;    // world px per noise repeat (bigger = broader wisps)
        public float Strength; // peak opacity of the band
    }

    private readonly MistPlane[] _mists =
    {
        new MistPlane { Z = 3.8f,  Height = 2400f, Scale = 5200f, Strength = 0.01f },
        // new MistPlane { Z = 2.6f,  Height = 1700f, Scale = 4400f, Strength = 0.40f },
        // new MistPlane { Z = 1.5f,  Height = 1100f, Scale = 3600f, Strength = 0.30f },
        // new MistPlane { Z = 0.55f, Height =  700f, Scale = 1000f, Strength = 0.20f },
    };

    // Horizontally-seamless value noise (4 octaves, lattice wraps in x), with a
    // vertical envelope: transparent at the band top, densest at the ground line —
    // mist pools low. Baked once; premultiplied white, tinted Fog at draw.
    private const int MistW = 512, MistH = 256;
    private Texture2D _mist;

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private Texture2D BuildMistTexture()
    {
        var tex = new Texture2D(_device, MistW, MistH);
        var data = new Color[MistW * MistH];
        var noise = new float[MistW * MistH];
        var rng = new Random(9157);
        float total = 0f;
        for (int o = 0; o < 4; o++)
        {
            int gw = 6 << o, gh = 3 << o;
            // Flat-ish falloff: octave sums of noise concentrate hard around the
            // mean, which reads as a uniform sheet; keeping the high octaves strong
            // preserves granular variation for the threshold below to bite on.
            float amp = 1f / (1f + o);
            total += amp;
            var lat = new float[gw * (gh + 1)];
            for (int i = 0; i < lat.Length; i++) lat[i] = (float)rng.NextDouble();
            for (int y = 0; y < MistH; y++)
            {
                float fy = y / (float)MistH * gh;
                int gy = (int)fy;
                float ty = Smooth(fy - gy);
                for (int x = 0; x < MistW; x++)
                {
                    float fx = x / (float)MistW * gw;
                    int gx = (int)fx;
                    float tx = Smooth(fx - gx);
                    int gx1 = (gx + 1) % gw; // x wrap = seamless horizontal tiling
                    float a = lat[gy * gw + gx], b = lat[gy * gw + gx1];
                    float c = lat[(gy + 1) * gw + gx], d = lat[(gy + 1) * gw + gx1];
                    noise[y * MistW + x] += amp *
                        MathHelper.Lerp(MathHelper.Lerp(a, b, tx), MathHelper.Lerp(c, d, tx), ty);
                }
            }
        }
        for (int y = 0; y < MistH; y++)
        {
            float env = Smooth(y / (float)(MistH - 1));
            for (int x = 0; x < MistW; x++)
            {
                // Steep threshold around the mean: only noise PEAKS survive, so the
                // band becomes distinct cloud patches with true holes between them
                // instead of a translucent film (octave-summed noise clusters near
                // 0.5 — a gentle ramp maps it all to similar alpha).
                float n = noise[y * MistW + x] / total;
                float alpha = Math.Clamp((n - 0.52f) * 5f, 0f, 1f) * env;
                data[y * MistW + x] = Color.White * alpha; // premultiplied
            }
        }
        tex.SetData(data);
        return tex;
    }

    // Draws the mist planes assigned to this depth slot. Runs inside the main
    // alpha-blend batch (the texture is premultiplied); manual tiling like the
    // strips, since Reach forbids Wrap on NPOT textures.
    private void DrawMistSlot(SpriteBatch sb, int slot, float camX, float camYTrack,
                              int screenW, int screenH, float horizonBase)
    {
        foreach (var m in _mists)
        {
            if (SlotOfZ(m.Z) != slot) continue;
            float s = Proj(m.Z);
            float groundY = horizonBase + (GroundDrop - camYTrack) * s;
            int bandH = Math.Max(1, (int)(m.Height * s));
            int top = (int)groundY - bandH;
            if (top >= screenH || top + bandH <= 0) continue;

            float tileW = MathF.Max(64f, m.Scale * s);
            float offset = (camX * s) % tileW;
            if (offset < 0) offset += tileW;
            // Brighter than Fog on purpose: the scene behind is already lerped
            // toward Fog (layer FogAmount), so Fog-colored mist has no contrast
            // against it — push toward white so the patches actually read.
            var tint = Color.Lerp(Fog, Color.White, 0.75f) * m.Strength;
            int w = (int)MathF.Ceiling(tileW);
            for (float x = -offset; x < screenW; x += tileW)
                sb.Draw(_mist, new Rectangle((int)x, top, w + 1, bandH), tint);
        }
    }
    // -----------------------------------------------------------------------------

    // A horizontal wedge: apex at the left edge (the sun), linearly widening to the
    // full texture height at the right, with a ~1.5px antialiased edge. Drawn scaled
    // per gradation, so every ray is a true cone radiating from the sun point.
    private const int WedgeW = 256, WedgeH = 128;
    private Texture2D _wedge;

    private Texture2D BuildWedge()
    {
        var tex = new Texture2D(_device, WedgeW, WedgeH);
        var data = new Color[WedgeW * WedgeH];
        for (int x = 0; x < WedgeW; x++)
        {
            // Half-width of the cone at this distance from the apex, in px.
            float hw = (x + 0.5f) / WedgeW * (WedgeH / 2f);
            for (int y = 0; y < WedgeH; y++)
            {
                float dy = MathF.Abs(y + 0.5f - WedgeH / 2f);
                float a = Math.Clamp((hw - dy) / 1.5f + 0.5f, 0f, 1f);
                data[y * WedgeW + x] = Color.White * a; // premultiplied
            }
        }
        tex.SetData(data);
        return tex;
    }

    // Largest height multiplier a tree can get — must cover the top of the
    // height-jitter range in the slot loop (currently 0.7 + 0.10).
    private static float MaxScale(in Layer layer) => 0.8f;

    // Rasterize each layer's trees once into a wrapping strip. Called from Draw
    // (needs the screen height); re-baked only when the window is resized.
    private void BuildStrips(SpriteBatch sb, int screenH)
    {
        Dispose();
        // Draw may itself be running inside an offscreen target (screenshot capture, the
        // high-DPI backdrop layer) — put that back afterwards, not the backbuffer.
        var outerTargets = _device.GetRenderTargets();
        _strips = new RenderTarget2D[_layers.Length];
        _builtScreenH = screenH;
        // Bake-only scratch (freed below): one grey twin per tree species.
        var greys = new Texture2D[_trees.Length];
        for (int i = 0; i < greys.Length; i++) greys[i] = BuildGrey(_trees[i]);
        for (int li = 0; li < _layers.Length; li++)
        {
            ref readonly var layer = ref _layers[li];
            int ti = Math.Clamp((int)layer.Tree, 0, _trees.Length - 1);
            var tex = _trees[ti];
            var grey = greys[ti];
            float texAspect = tex.Width / (float)tex.Height;
            // Project world-space sizes to screen px at this plane's depth.
            float s = Proj(layer.Z);
            float baseH = layer.TreeHeight * s;
            float spacing = layer.Spacing * s;
            // Clamp the strip to the device's texture cap (Reach — the KNI/WebGL
            // profile — allows only 2048). The lattice is periodic, so dropping
            // slots just makes the strip repeat sooner instead of overflowing.
            int maxTex = _device.GraphicsProfile == GraphicsProfile.Reach ? 2048 : 4096;
            int slots  = layer.SlotCount;
            if ((int)(spacing * slots) > maxTex)
                slots = Math.Max(1, (int)(maxTex / spacing));
            int stripW = Math.Min(maxTex, (int)(spacing * slots));
            int stripH = Math.Min(maxTex, (int)MathF.Ceiling(baseH * MaxScale(layer)));

            var rt = new RenderTarget2D(_device, stripW, stripH);
            _strips[li] = rt;
            _device.SetRenderTarget(rt);
            _device.Clear(Color.Transparent);
            sb.Begin(samplerState: SamplerState.LinearClamp);

            var tint = Shade(Color.White, layer.Z);
            var greyTint = tint * DesatAt(layer.Z);
            float fog = FogAt(layer, layer.Z);
            // One seeded stream per layer, consumed at bake time only. Every slot
            // draws the SAME number of values — skipped slots included — so a
            // tree's look never depends on how many slots were skipped before it.
            var rng = new Random(layer.Seed);
            for (int i = 0; i < slots; i++)
            {
                bool skip     = rng.Next(100) < layer.SkipPct;
                float jitterT = (float)rng.NextDouble();
                float heightT = (float)rng.NextDouble();
                float aspectT = (float)rng.NextDouble();
                bool flip     = rng.Next(2) == 0;
                if (skip) continue;
                
                float jitter = (jitterT - 0.5f) * spacing * 0.8f;
                float x = i * spacing + jitter;

                float height = baseH * (0.7f + heightT * 0.10f);

                float aspect = 0.9f + aspectT * 0.2f;
                float width = height * texAspect * aspect;
                var fx = flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None;

                // Bottom-aligned to the strip's bottom edge; the ground-line sink is
                // applied when the strip is placed. A tree straddling the strip edge
                // is drawn again shifted by one period so the wrap seam is sd eamless.
                var dest = new Rectangle((int)(x - width / 2f), (int) (stripH - height),
                                         (int)width, (int)height);
                // Each copy is the art followed immediately by its grey twin, so
                // the desaturation belongs to THIS tree and not to whatever
                // overlaps it later in the strip.
                for (int shift = -1; shift <= 1; shift++)
                {
                    if (shift == -1 && dest.Right <= stripW) continue;
                    if (shift == 1 && dest.Left >= 0) continue;
                    var d = new Rectangle(dest.X + shift * stripW, dest.Y, dest.Width, dest.Height);
                    sb.Draw(tex, d, null, tint, 0f, Vector2.Zero, fx, 0f);
                    if (greyTint.A > 0)
                        sb.Draw(grey, d, null, greyTint, 0f, Vector2.Zero, fx, 0f);
                }
            }

            sb.End();

            // Fog pass: lerp every baked tree pixel toward Fog by FogAmount —
            // lands only where the strip has alpha, and lifts darks properly.
            // FogSlope tilts the amount linearly with height: the strip bottom
            // (ground line) fogs at FogAmount, rising toward FogAmount + FogSlope
            // at the top, so treetops melt into the sky before the trunks do.
            if (fog > 0f || FogSlope > 0f)
            {
                sb.Begin(blendState: FogLerpBlend);
                if (FogSlope == 0f)
                {
                    sb.Draw(_pixel, new Rectangle(0, 0, stripW, stripH), Fog * fog);
                }
                else
                {
                    const int step = 2; // px per gradient band (bake-time only)
                    for (int y = 0; y < stripH; y += step)
                    {
                        float t = 1f - y / (float)stripH; // 1 at top, 0 at bottom
                        float f = Math.Clamp(fog + FogSlope * t, 0f, 1f);
                        sb.Draw(_pixel, new Rectangle(0, y, stripW, Math.Min(step, stripH - y)),
                                Fog * f);
                    }
                }
                sb.End();
            }
        }
        // Backbuffer contents are undefined after the target swap, but Draw floods
        // the full screen with sky right after.
        _device.SetRenderTargets(outerTargets);
        foreach (var g in greys) g.Dispose();
    }

    public void Draw(SpriteBatch sb, Camera camera, Vector2 screenCenter)
    {
        int screenW = (int)(screenCenter.X * 2f);
        int screenH = (int)(screenCenter.Y * 2f);
        if (screenW <= 0 || screenH <= 0) return;
        if (_strips == null || _builtScreenH != screenH) BuildStrips(sb, screenH);

        var backdrop = Backdrop;
        bool floatingMist = backdrop?.FloatingVoidMist == true;

        // Each layer is a rigid plane at depth Z: ground line and trees share the
        // one projection factor Proj(Z), so they move together, and the lines
        // converge toward the vanishing horizon as Z grows.
        float horizonBase = HorizonFrac * screenH;
        // Single camera-relative vertical tracking term shared by trees, bands, and mist.
        float camYTrack = ComputeCamYTrack(camera.Position.Y, camera.Zoom, screenH, ParallaxY, backdrop);
        Span<float> groundYs = stackalloc float[_layers.Length];
        float minGroundY = float.MaxValue;
        for (int li = 0; li < _layers.Length; li++)
        {
            groundYs[li] = ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, camYTrack, _layers[li].Z);
            minGroundY = MathF.Min(minGroundY, groundYs[li]);
        }

        // Clamp sampling + manual tiling: Reach (the KNI/WebGL profile) forbids Wrap
        // on non-power-of-two textures, so the strips are drawn in segments instead
        // of via a source rect that runs past the texture edge.
        sb.Begin(samplerState: SamplerState.LinearClamp);

        _order ??= BuildOrder();
        _mist ??= BuildMistTexture();

        float nearGroundY = groundYs[_order[_order.Length - 1]];

        // Sky gradient. Digging stages draw sky down to the topmost ground band (the
        // opaque grass/dirt/rock bands cover the rest). Floating stages fade sky smoothly
        // through misty horizon air all the way down into an open-air void drop so no
        // horizontal band below the trees ever reads as a landable ledge.
        const int SkyBands = 48;
        if (floatingMist)
        {
            float horizonEnd = Math.Clamp(minGroundY + screenH * 0.08f, screenH * 0.25f, screenH * 0.85f);
            float voidStart  = MathF.Max(horizonEnd + screenH * 0.08f, MathF.Min(nearGroundY, screenH * 0.92f));
            var midMist = Color.Lerp(SkyHorizon, VoidMist, 0.55f);
            var lowerAbyss = Color.Lerp(VoidMist, VoidDeep, 0.72f);
            float bandH = screenH / (float)SkyBands;
            for (int i = 0; i < SkyBands; i++)
            {
                int y0 = (int)(i * bandH);
                int y1 = (int)((i + 1) * bandH);
                float yc = (y0 + y1) * 0.5f;
                Color c;
                if (yc <= horizonEnd)
                {
                    float t = horizonEnd > 1f ? Math.Clamp(yc / horizonEnd, 0f, 1f) : 1f;
                    c = Color.Lerp(SkyTop, SkyHorizon, t);
                }
                else if (yc <= voidStart)
                {
                    float t = Smooth(Math.Clamp((yc - horizonEnd) / MathF.Max(1f, voidStart - horizonEnd), 0f, 1f));
                    c = Color.Lerp(SkyHorizon, midMist, t);
                }
                else
                {
                    float t = Smooth(Math.Clamp((yc - voidStart) / MathF.Max(1f, screenH - voidStart), 0f, 1f));
                    c = Color.Lerp(midMist, lowerAbyss, t);
                }
                sb.Draw(_pixel, new Rectangle(0, y0, screenW, Math.Max(1, y1 - y0)), c);
            }
        }
        else
        {
            int skyBottom = Math.Max(0, (int)minGroundY);
            if (skyBottom > 0)
            {
                float bandH = skyBottom / (float)SkyBands;
                for (int i = 0; i < SkyBands; i++)
                {
                    var c = Color.Lerp(SkyTop, SkyHorizon, i / (float)(SkyBands - 1));
                    int y0 = (int)(i * bandH);
                    int y1 = (int)((i + 1) * bandH);
                    sb.Draw(_pixel, new Rectangle(0, y0, screenW, Math.Max(1, y1 - y0)), c);
                }
            }
        }

        // Mist, then light, behind every tree plane — rays shine over the mist.
        DrawMistSlot(sb, -1, camera.Position.X, camYTrack, screenW, screenH, horizonBase);
        if (HasLight(-1))
        {
            sb.End();
            DrawRays(sb, -1, camera.Position.X, screenW, screenH);
            sb.Begin(samplerState: SamplerState.LinearClamp);
        }

        int dirtTop = (int)(nearGroundY + 34f);
        int rockTop = (int)(nearGroundY + 260f);

        for (int k = 0; k < _order.Length; k++)
        {
            int li = _order[k];
            ref readonly var layer = ref _layers[li];
            float groundY = groundYs[li];

            if (!floatingMist)
            {
                // Clip each opaque ground band to where the next closer opaque band starts
                // (avoiding ~20× full-width bottom-half overdraw).
                var bandColor = Color.Lerp(Shade(Grass, layer.Z), Fog, FogAt(layer, layer.Z));
                int bandTop = Math.Max(0, (int)groundY);
                int nextTop = k + 1 < _order.Length
                    ? (int)groundYs[_order[k + 1]] + 1
                    : dirtTop + 1;
                int bandBot = Math.Min(screenH, nextTop);
                if (bandBot > bandTop)
                    sb.Draw(_pixel, new Rectangle(0, bandTop, screenW, bandBot - bandTop), bandColor);
            }

            // Scroll the baked strip at 1:1 pixels — no per-frame rescaling.
            var rt = _strips[li];
            const int SinkPx = 3; // bury the art's flat bottom edge in the band
            int srcX = (int)(camera.Position.X * Proj(layer.Z)) % rt.Width;
            if (srcX < 0) srcX += rt.Width;
            int destTop = (int)(groundY + SinkPx) - rt.Height;
            if (destTop < screenH && destTop + rt.Height > 0)
            {
                int destX = 0, sx = srcX;
                while (destX < screenW)
                {
                    int take = Math.Min(screenW - destX, rt.Width - sx);
                    sb.Draw(rt, new Rectangle(destX, destTop, take, rt.Height),
                            new Rectangle(sx, 0, take, rt.Height), Color.White);
                    destX += take;
                    sx = 0;
                }
            }

            if (floatingMist)
            {
                // Dissolve each tree strip's bottom edge into soft valley mist so no flat
                // horizontal line appears beneath the trunks at the rim or satellite heights.
                float s = Proj(layer.Z);
                float featherH = Math.Clamp(72f * s + 24f, 24f, 96f);
                var mistHue = Color.Lerp(VoidMist, Fog, 0.45f);
                float peakAlpha = MathHelper.Lerp(0.32f, 0.16f, s);
                DrawSoftMistSeam(sb, screenW, screenH, groundY + SinkPx, featherH, mistHue, peakAlpha);
            }

            // Mist, then light, slotted in front of this plane (light needs its
            // own batch; mist rides the main one).
            DrawMistSlot(sb, k, camera.Position.X, camYTrack, screenW, screenH, horizonBase);
            if (HasLight(k))
            {
                sb.End();
                DrawRays(sb, k, camera.Position.X, screenW, screenH);
                sb.Begin(samplerState: SamplerState.LinearClamp);
            }
        }

        if (floatingMist)
        {
            // Soft atmospheric void drop below the nearest tree line: gently darkens into
            // cool open-air mist when looking past the rim or falling toward VoidY.
            DrawFloatingVoidDrop(sb, camera.Position.X, screenW, screenH, nearGroundY);
        }
        else
        {
            // Underground: dirt just below the nearest (front-most) layer's ground line,
            // deep rock further down — clipped to avoid overdrawing rock beneath dirt.
            int dirtClampedTop = Math.Max(0, dirtTop);
            int dirtBot = Math.Min(screenH, rockTop + 1);
            if (dirtBot > dirtClampedTop)
                sb.Draw(_pixel, new Rectangle(0, dirtClampedTop, screenW, dirtBot - dirtClampedTop), Dirt);
            int rockClampedTop = Math.Max(0, rockTop);
            if (rockClampedTop < screenH)
                sb.Draw(_pixel, new Rectangle(0, rockClampedTop, screenW, screenH - rockClampedTop), DeepRock);
        }

        // Stage-level atmospheric wash over the backdrop before the playable terrain draws,
        // keeping dark tree silhouettes behind characters and bright shafts below pure white.
        if (backdrop != null && backdrop.WashAlpha > 0f)
        {
            float wa = Math.Clamp(backdrop.WashAlpha, 0f, 1f);
            sb.Draw(_pixel, new Rectangle(0, 0, screenW, screenH), backdrop.WashColor * wa);
        }

        sb.End();
    }

    // Feathered horizontal mist veil centered slightly below `seamY` to hide the baked
    // tree strip's straight bottom edge on floating stages without forming a solid shelf.
    private void DrawSoftMistSeam(SpriteBatch sb, int screenW, int screenH, float seamY,
                                  float halfHeight, Color tint, float peakAlpha)
    {
        int yMin = Math.Max(0, (int)(seamY - halfHeight));
        int yMax = Math.Min(screenH, (int)(seamY + halfHeight * 1.35f));
        if (yMax <= yMin) return;
        const int Steps = 10;
        float span = yMax - yMin;
        for (int i = 0; i < Steps; i++)
        {
            int y0 = yMin + (int)(i * span / Steps);
            int y1 = yMin + (int)((i + 1) * span / Steps);
            if (y1 <= y0) continue;
            float yc = (y0 + y1) * 0.5f;
            float dist = yc < seamY
                ? (seamY - yc) / MathF.Max(1f, halfHeight)
                : (yc - seamY) / MathF.Max(1f, halfHeight * 1.35f);
            float bell = Smooth(Math.Clamp(1f - dist, 0f, 1f));
            float a = peakAlpha * bell;
            if (a > 0.004f)
                sb.Draw(_pixel, new Rectangle(0, y0, screenW, y1 - y0), tint * a);
        }
    }

    // Continuous atmospheric mist-to-abyss gradient below the nearest tree line on floating
    // stages, plus slow drifting cloud wisps so the drop unmistakably reads as empty void.
    private void DrawFloatingVoidDrop(SpriteBatch sb, float camX, int screenW, int screenH, float nearGroundY)
    {
        float startY = nearGroundY - screenH * 0.10f;
        int yMin = Math.Max(0, (int)startY);
        if (yMin >= screenH) return;

        // Soft drifting mist wisps hanging below the island keel.
        float wispTop = MathF.Max(-screenH * 0.25f, nearGroundY - screenH * 0.22f);
        int wispH = Math.Max(64, (int)(screenH * 0.42f));
        float tileW = MathF.Max(256f, screenW * 0.9f);
        float offset = (camX * 0.22f) % tileW;
        if (offset < 0f) offset += tileW;
        var wispTint = Color.Lerp(VoidMist, Color.White, 0.35f) * 0.22f;
        int w = (int)MathF.Ceiling(tileW);
        for (float x = -offset; x < screenW; x += tileW)
            sb.Draw(_mist, new Rectangle((int)x, (int)wispTop, w + 1, wispH), wispTint);

        // Smooth transition from valley mist into deep cool void as you descend.
        const int Steps = 24;
        float fadeSpan = MathF.Max(140f, screenH * 0.55f);
        int spanPx = screenH - yMin;
        for (int i = 0; i < Steps; i++)
        {
            int y0 = yMin + (int)(i * spanPx / (float)Steps);
            int y1 = yMin + (int)((i + 1) * spanPx / (float)Steps);
            if (y1 <= y0) continue;
            float yc = (y0 + y1) * 0.5f;
            float t = Smooth(Math.Clamp((yc - startY) / fadeSpan, 0f, 1f));
            float deepT = Smooth(Math.Clamp((yc - (nearGroundY + screenH * 0.16f)) / (screenH * 0.50f), 0f, 1f));
            var c = Color.Lerp(VoidMist, VoidDeep, deepT);
            float a = MathHelper.Lerp(0f, 0.78f, t);
            if (a > 0.004f)
                sb.Draw(_pixel, new Rectangle(0, y0, screenW, y1 - y0), c * a);
        }
    }

    public void Dispose()
    {
        _wedge?.Dispose();
        _wedge = null;
        _mist?.Dispose();
        _mist = null;
        if (_strips == null) return;
        foreach (var rt in _strips) rt?.Dispose();
        _strips = null;
    }

}
