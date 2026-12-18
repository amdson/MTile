using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Vertex-colored triangle/line renderer built on GraphicsDevice.DrawUserPrimitives +
// BasicEffect. This is the portable (DesktopGL + KNI/WebGL) primitive layer that
// SpriteBatch can't do: gradients (per-vertex color), filled polygons, tessellated
// curves and parametric surfaces. No custom shaders, no content pipeline.
//
// Begin/End mirrors SpriteBatch: pass the SAME world->screen camera matrix SpriteBatch
// gets (Camera.GetTransform). BasicEffect maps that to clip space via an off-center
// ortho projection built from the current viewport (Y-down, top-left origin — matches
// SpriteBatch). Render-only; never touches the sim.
public sealed class PrimitiveBatch
{
    private readonly GraphicsDevice _gd;
    private readonly BasicEffect _effect;
    private readonly VertexPositionColorTexture[] _verts;
    private int _count;
    private PrimitiveType _type;
    private bool _active;

    public PrimitiveBatch(GraphicsDevice gd, int capacity = 4096)
    {
        _gd = gd;
        _effect = new BasicEffect(gd)
        {
            VertexColorEnabled = true,
            TextureEnabled     = false,
            LightingEnabled    = false,
            World              = Matrix.Identity,
            View               = Matrix.Identity,
        };
        // Flush on a whole primitive for both triangle and line lists.
        _verts = new VertexPositionColorTexture[Math.Max(capacity / 6, 1) * 6];
    }

    // `transform` is the world->screen-pixel matrix (Camera.GetTransform). Projection
    // is rebuilt each Begin from the live viewport so window resizes Just Work.
    public void Begin(Matrix transform, PrimitiveType type = PrimitiveType.TriangleList,
                      BlendState blend = null)
    {
        if (_active) throw new InvalidOperationException("PrimitiveBatch.Begin called twice without End.");
        var vp = _gd.Viewport;
        _effect.World      = transform;
        _effect.Projection = Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, 1);

        _gd.BlendState        = blend ?? BlendState.AlphaBlend;
        _gd.DepthStencilState = DepthStencilState.None;
        _gd.RasterizerState   = RasterizerState.CullNone;

        _type   = type;
        _count  = 0;
        _active = true;
    }

    // A textured run lets a broken piece keep the exact UVs of the original tile.
    // Switch back to null for vertex colours alone.
    internal void SetTexture(Texture2D texture)
    {
        if (!_active) throw new InvalidOperationException("Texture change outside Begin/End.");
        if (_effect.Texture == texture) return;
        Flush();
        _effect.Texture = texture;
        _effect.TextureEnabled = texture != null;
        if (texture != null) _gd.SamplerStates[0] = SamplerState.LinearClamp;
    }

    public void Vertex(Vector2 pos, Color color) => Vertex(pos, color, Vector2.Zero);

    internal void Vertex(Vector2 pos, Color color, Vector2 uv)
    {
        if (!_active) throw new InvalidOperationException("PrimitiveBatch.Vertex outside Begin/End.");
        if (_count == _verts.Length) Flush();
        _verts[_count++] = new VertexPositionColorTexture(new Vector3(pos, 0f), color, uv);
    }

    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Color ca, Color cb, Color cc)
    {
        Vertex(a, ca); Vertex(b, cb); Vertex(c, cc);
    }

    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Color color)
        => Triangle(a, b, c, color, color, color);

    // Two triangles (a,b,c)+(a,c,d). Corners wind consistently; CullNone means winding
    // doesn't matter for visibility anyway.
    public void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d,
                     Color ca, Color cb, Color cc, Color cd)
    {
        Triangle(a, b, c, ca, cb, cc);
        Triangle(a, c, d, ca, cc, cd);
    }


    private void Flush()
    {
        int stride = _type == PrimitiveType.TriangleList ? 3 : 2;
        int prims  = _count / stride;
        if (prims > 0)
            foreach (var pass in _effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                _gd.DrawUserPrimitives(_type, _verts, 0, prims);
            }
        _count = 0;
    }

    public void End()
    {
        if (!_active) throw new InvalidOperationException("PrimitiveBatch.End without Begin.");
        Flush();
        _effect.TextureEnabled = false;
        _effect.Texture = null;
        _active = false;
    }
}
