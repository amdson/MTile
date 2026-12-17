using Microsoft.Xna.Framework;

namespace MTile;

// The interface palette shared by the canvas HUD and the website
// (MTile.Web/wwwroot/mtile-theme.css holds the same values under the same names).
// Plans/GAMEPLAY_VISUAL_POLISH.md section 7A.
public static class UiPalette
{
    public static readonly Color Ink900     = new(0x1B, 0x15, 0x12);
    public static readonly Color Ink800     = new(0x2A, 0x21, 0x1B);
    public static readonly Color Ink700     = new(0x38, 0x2C, 0x24);
    public static readonly Color Line       = new(0x6B, 0x57, 0x45);
    public static readonly Color LineStrong = new(0x8A, 0x72, 0x59);
    public static readonly Color Linen      = new(0xE5, 0xD6, 0xAE);
    public static readonly Color LinenDim   = new(0xB5, 0xA5, 0x82);
    public static readonly Color Honey      = new(0xD9, 0x9E, 0x39);
    public static readonly Color Madder     = new(0xA1, 0x4C, 0x37);
    public static readonly Color MadderHi   = new(0xE0, 0x8A, 0x70);
    public static readonly Color Slate      = new(0x52, 0x6B, 0x81);
    public static readonly Color SlateHi    = new(0x9D, 0xB6, 0xCB);
    public static readonly Color Moss       = new(0xA9, 0xBF, 0x7A);

    // Behind any HUD text: dark enough to read over a bright sky, still see-through.
    public static readonly Color Panel = Ink900 * 0.78f;
}
