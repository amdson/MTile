namespace MTile;

// The curated stage list the browser lobby offers (MTile.Web/Pages/Index.razor). Plain
// data on purpose: the lobby renders before Game1 exists, and touching Stages there would
// run its static constructor — which builds the depths map — behind the menu. Names must
// be registered Stages, and Coop / Duel must match the Stage's own Coop / Versus flags;
// MTile.Tests/LobbyStageCatalogTests.cs checks all of them. First entry is the lobby default.
public sealed record LobbyStage(
    string Name,
    string Label,
    bool Coop,
    string Summary = "",
    bool Duel = false);

public static class LobbyStages
{
    public static readonly LobbyStage[] All =
    {
        new("home",       "Adventure",  false, "Home: trees, a lake, a cave, and doors to other places"),
        new("adventure",  "Endless Hills", false, "Endless hills"),
        new("island",     "Island",     false, "Floating island over a drop", Duel: true),
        new("garden",     "Garden",     false, "Walled field, good for plants",      Duel: true),
        new("duel_hall",  "Duel Hall",  false, "Stone hall with a roof",                   Duel: true),
        new("duel_plain", "Duel Plain", false, "Flat and open",               Duel: true),
        new("forest",     "Forest",     false, "Trees, bridges and ruins"),
        new("depths",     "Depths",     true,  "Underground rooms for two players"),
        new("arena",      "Arena",      false, "Turrets and stalkers"),
        new("prism",      "Prism",      false, "Boss fight"),
        new("hand",       "The Hand",   false, "Boss fight: a hand that builds"),
        new("gauntlet",   "Gauntlet",   false, "Eight rooms of enemies"),
        new("bird_cliff", "Bird Cliff", false, "Hold a narrow cliff against diving birds"),
        new("training",   "Training",   false, "A dummy to hit"),
    };

    public static LobbyStage Find(string name)
    {
        foreach (var s in All)
            if (string.Equals(s.Name, name, System.StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }
}
