namespace MTile.Net;

// Single source of truth for named bot opponents shared by Game1 (Desktop/Web) and the
// Blazor lobby dropdown (MTile.Web/Pages/Index.razor.cs).
public static class BotRoster
{
    // Do bots plant seeds unless told otherwise? Off since 2026-12-15 (plants are not worth
    // their cost right now). Every bot that can plant (Apex, Vanguard, the Bulldog family)
    // starts from this and has a `Plants` switch; answering an OPPONENT's plants (striking,
    // burying, dodging a siege pod) is unaffected.
    public const bool PlantsByDefault = false;

    public static readonly (string Name, string Label)[] Choices =
    {
        ("",         "None"),
        ("Brawler",  "Brawler (stock)"),
        ("Bulldog",  "Bulldog (rushdown)"),
        ("Rampart",  "Rampart (terrain zoner)"),
        ("Riposte",  "Riposte (counter-fighter)"),
        ("Citadel",  "Citadel (terrain + melee)"),
        ("Ranger",   "Ranger (rushdown that chases)"),
        ("Vanguard", "Vanguard (fort + garden when plants are on)"),
        ("Apex",     "Apex (adaptive all-range)"),
        ("Pivot",    "Pivot (positional counter-fighter)"),
        ("Tactician", "Tactician (modular 2D spatial + dual-track)"),
        ("Astra", "Astra (independent all-rounder)"),
        ("AstraEdge", "AstraEdge (terrain-trap & ring-out specialist)"),
        ("Paragon", "Paragon (diverse grandmaster)"),
        ("ApexIsland", "Apex Island (Apex that respects the void)"),
    };

    public static IRemoteInputSource Create(string name, int selfIndex = 0, int seed = 1234) => name switch
    {
        "Bulldog"  => BulldogBot.Create(selfIndex, seed),
        "Rampart"  => RampartBot.Create(selfIndex, seed),
        "Riposte"  => RiposteBot.Create(selfIndex, seed),
        "Citadel"  => CitadelBot.Create(selfIndex, seed),
        "Ranger"   => RangerBot.Create(selfIndex, seed),
        "Vanguard" => VanguardBot.Create(selfIndex, seed),
        "Apex"     => ApexBot.Create(selfIndex, seed),
        "Pivot"    => PivotBot.Create(selfIndex, seed),
        "Tactician" => TacticianBot.Create(selfIndex, seed),
        "Astra"     => AstraBot.Create(selfIndex, seed),
        "AstraEdge" => AstraEdgeBot.Create(selfIndex, seed),
        "Paragon"   => ParagonBot.Create(selfIndex, seed),
        "ApexIsland" => ApexBot.CreateIsland(selfIndex, seed),
        // Difficulty-ladder keys (Net/Bot/Ladder): the lobby's "Play a bot" levels.
        _ when BotDifficultyLadder.TryCreateByRosterName(name, out var ladder, selfIndex, seed) => ladder,
        _          => BotDuel.Brawler(selfIndex, seed),
    };
}
