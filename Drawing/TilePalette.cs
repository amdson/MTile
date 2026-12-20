using Microsoft.Xna.Framework;

namespace MTile;

// Single source of truth for tile base colors. Shared by the chunk renderer (tile
// fills), the HUD (block-picker swatches), and the tile-break particle burst tint.
public static class TilePalette
{
    // The active biome skin (Drawing/TerrainBiome.cs), or null for the flat palette.
    // Set by the host when a stage loads. Render-only: nothing in the sim reads colour.
    public static BiomeSkin Skin;

    // A painted material answers with its texture's mean colour, so every flat-colour
    // consumer (swatches, particles, clods) follows the biome without knowing about it.
    public static Color BaseColor(TileType type)
        => Skin != null && Skin.IsPainted(type) ? Skin.Average(type) : FlatColor(type);

    public static Color FlatColor(TileType type) => type switch
    {
        TileType.Sand  => new Color(228, 190, 100),  // golden yellow (backdrop highlights)
        TileType.Dirt  => new Color(190, 130,  85),  // tan clay (backdrop foreground ridges)
        TileType.Stone => new Color(115,  82,  56),  // sandy dark brown (backdrop shadows)
        TileType.Foam  => new Color(235, 240, 250),  // near-white, faint blue tint
        // Darkened stone: the same brown pulled most of the way to black and cooled
        // slightly, so it reads as stone that has been compacted rather than as a
        // different rock. Dark enough that a hardened seam is obvious against Stone
        // (115,82,56) at a glance, which is the whole point — the player needs to know
        // not to swing at it.
        TileType.Hardened    => new Color( 44,  38,  40),
        TileType.Spike       => new Color(200, 235, 255),  // the spike-mode ball tint
        // Root wood: a warm, reddish dark brown — redder and darker than Stone, far
        // darker than Dirt, warmer than Hardened — so a root wall reads as wood.
        TileType.Root        => new Color( 96,  50,  28),
        TileType.Wood        => new Color(124,  90,  62),
        TileType.Leaves      => new Color( 74, 118,  62),
        TileType.Planks      => new Color(176, 134,  88),
        TileType.Cobblestone => new Color(126, 122, 116),
        TileType.Mud         => new Color( 92,  72,  56),
        TileType.Gravel      => new Color(138, 132, 122),
        TileType.Brick       => new Color(164,  84,  64),
        TileType.Ore         => new Color(136, 128, 110),
        TileType.Obsidian    => new Color( 44,  36,  58),
        TileType.Magma       => new Color(156,  72,  40),
        TileType.Doorframe   => new Color(126, 122, 116),   // = Cobblestone
        TileType.Glowstone   => new Color(255, 222, 132),
        _                    => Color.Gray,
    };

    // Spike tint by owning team, so a player can tell their own spikes (safe) from an
    // opponent's (not) at a glance. Saturated and light so the teeth read against
    // every material fill, dark stone included. Teams: 0 = P1, 1 = P2, 2 = enemies.
    public static Color SpikeColor(int team) => team switch
    {
        0 => new Color(120, 200, 255),   // cool blue
        1 => new Color(255, 120, 110),   // warm red
        2 => new Color(200, 120, 255),   // violet
        3 => new Color(140, 235, 130),   // green
        _ => new Color(230, 230, 230),
    };
}
