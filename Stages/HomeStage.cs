using System;
using Microsoft.Xna.Framework;

namespace MTile;

// home: the adventure hub, where adventure mode starts (the web lobby's "Adventure" entry).
// A calm hand-authored valley (Levels/home.json + home_*.txt): a west meadow, the spawn
// meadow among trees, a low wooded rise, a stone cliff whose west face is a ledge-by-ledge
// climb, a little cave through the cliff's foot, and a lake under the cliff's sheer east
// face. Scattered through it are StagePortal openings to other stages.
//
// Travel is an OFFLINE feature: Game1 only acts on Simulation.OnStageTravel without a
// NetSetup, so in a netplay session the doors are scenery. Every stage reached through a
// door gets a return door to home beside its spawn (StagePortal.PlaceReturn, from Game1).
//
// Adding a destination is one line in HomePortals: the stage name, its label, and the
// door's top-left tile (doors are 3 x 4 tiles; the row under the door must be ground).
public static partial class Stages
{
    public const string HomeStageName = "home";

    // Destination null = a sealed door (drawn, never fires).
    public sealed record HomePortal(string Destination, string Label, int X, int Y);

    public static readonly HomePortal[] HomePortals =
    {
        new("adventure", "Endless Hills", -43,  -4),   // west meadow, by the wall: the road out
        new("tutorial",  "Tutorial",      -27,  -4),   // spawn meadow, first thing you see
        new("forest",    "Forest",          7,  -6),   // among the trees on the wooded rise
        new("gauntlet",  "Gauntlet",       28,  -3),   // in the cave chamber
        // SPARE SLOT: the hand-boss stage (built in parallel) goes here after merging —
        // set Destination to its stage name and Label to its title.
        new(null,        "Sealed",         33,  -3),   // in the cave chamber, beside the gauntlet
        new("training",  "Training",       57,  -5),   // across the lake, on the beach
        new("bird_cliff","Bird Cliff",     41, -28),   // top of the cliff, at its sheer edge
    };

    // Body centre standing on the spawn meadow's low bump (ground top row -1 at x -19..-14).
    internal const int HomeSpawnX = -16, HomeSpawnFloor = -1;

    private static void RegisterHome() => Register(new Stage {
        Name          = HomeStageName,
        TerrainConfig = "home.json",
        PlayerSpawn   = DuelSpawn(HomeSpawnX, HomeSpawnFloor),
        Solo          = true,
        Populate      = PopulateHome,
    });

    private static void PopulateHome(Simulation g)
    {
        foreach (var p in HomePortals)
            g.SpawnEntity(StagePortal.Create(p.X, p.Y, p.Destination));
    }
}

// Labels for portal destinations (render-only: the floating marker over each door).
public static class StagePortals
{
    public static string Label(string destination)
    {
        if (string.IsNullOrEmpty(destination)) return "Sealed";
        if (string.Equals(destination, Stages.HomeStageName, StringComparison.OrdinalIgnoreCase)) return "Home";
        foreach (var p in Stages.HomePortals)
            if (string.Equals(p.Destination, destination, StringComparison.OrdinalIgnoreCase)) return p.Label;
        return LobbyStages.Find(destination)?.Label ?? destination;
    }

    // The floating label for one portal: centred above its lintel.
    public static TutorialMarker Marker(StagePortal p)
    {
        var b = p.Region;
        string text = p.Sealed ? "Sealed" : Label(p.Destination);
        return new TutorialMarker(new Vector2(b.CenterX, b.Top - 6f), text, RadiusTiles: 5f);
    }
}
