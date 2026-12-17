using Microsoft.Xna.Framework;

namespace MTile;

// menu: the Garden terrain with one oak and the rabbit beside it. The website's title menu
// shows a picture of this stage, never the stage itself: after changing it, the terrain art
// or the rabbit, retake the picture with MTile.Web/smoke/menu_scene.py. Not a playable stage.
public static partial class Stages
{
    public const string MenuStageName = "menu";
    internal const int MenuTreeX = 41;   // = LoneTreeX in Levels/menu.json; the ground is level from 37 to 48

    private static void RegisterMenu() => Register(new Stage {
        Name          = MenuStageName,
        TerrainConfig = "menu.json",
        PlayerSpawn   = new Vector2((MenuTreeX + 6) * Chunk.TileSize, 0f),
        Solo          = true,
        Scene         = new StageScene { TileX = MenuTreeX + 1, AboveGround = 72f, ViewHeight = 235f },
        Populate      = _ => { },
    });
}

// Render-only fixed shot of a stage: the camera ignores the player and there is no HUD.
// Never read by the simulation.
public sealed class StageScene
{
    public int   TileX;            // column the shot is centred on
    public float AboveGround;      // world px from that column's ground up to the shot's centre
    public float ViewHeight;       // world px visible from top to bottom
    public float ScreenX = 0.76f;  // where the column sits across the shot; = --scene-tree in mtile-theme.css
}
