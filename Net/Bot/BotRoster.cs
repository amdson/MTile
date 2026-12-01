namespace MTile.Net;

// Single source of truth for named bot opponents shared by Game1 (Desktop/Web) and the
// Blazor lobby dropdown (MTile.Web/Pages/Index.razor.cs).
public static class BotRoster
{
    public static readonly (string Name, string Label)[] Choices =
    {
        ("",         "None"),
        ("Brawler",  "Brawler (stock)"),
        ("Bulldog",  "Bulldog (rushdown)"),
        ("Rampart",  "Rampart (terrain zoner)"),
        ("Riposte",  "Riposte (counter-fighter)"),
        ("Citadel",  "Citadel (terrain + melee)"),
        ("Ranger",   "Ranger (rushdown that chases)"),
        ("Vanguard", "Vanguard (fort + garden)"),
        ("Apex",     "Apex (adaptive all-range, strongest)"),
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
        _          => BotDuel.Brawler(selfIndex, seed),
    };
}
