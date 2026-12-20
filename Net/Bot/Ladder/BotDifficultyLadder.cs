using System;
using System.Collections.Generic;

namespace MTile.Net;

// Public entry point for the 4-tier bot difficulty ladder.
//
// Pluggability contract:
//   * Swap DefaultChampion / DefaultVoidChampion (two lines below) to upgrade the entire
//     4-tier ladder automatically whenever a stronger bot is built in the future.
//   * Or pass `championOverride` on any Create(...) / Factory(...) call to wrap ANY DuelBot
//     (Apex, Pivot, Bulldog, Brawler, etc.) at any difficulty rung.
//
// Roster integration:
//   * RosterChoices lists all 4 tiers in ascending order (Novice -> Master).
//   * TryCreateByRosterName resolves roster keys ("LadderNovice", "LadderFighter",
//     "LadderVeteran", "LadderMaster") so BotRoster.cs only needs a tiny hook.
public static class BotDifficultyLadder
{
    // ── Single-point champion configuration ──────────────────────────────────────
    // Paragon is natively void-aware (VoidGuard + AstraCrossing + SpikeGuard), so it serves
    // as both the standard and void-stage champion across all 4 ladder tiers.
    public static readonly DuelBot DefaultChampion     = ParagonBot.Create;
    public static readonly DuelBot DefaultVoidChampion = ParagonBot.Create;

    public static IReadOnlyList<BotDifficultyProfile> Profiles => BotDifficultyProfile.All;

    public static readonly (string Name, string Label)[] RosterChoices =
    {
        (BotDifficultyProfile.Novice.RosterName,  BotDifficultyProfile.Novice.RosterLabel),
        (BotDifficultyProfile.Fighter.RosterName, BotDifficultyProfile.Fighter.RosterLabel),
        (BotDifficultyProfile.Veteran.RosterName, BotDifficultyProfile.Veteran.RosterLabel),
        (BotDifficultyProfile.Master.RosterName,  BotDifficultyProfile.Master.RosterLabel),
    };

    public static BotDifficultyProfile GetProfile(BotDifficulty level)
        => BotDifficultyProfile.For(level);

    // Creates a deterministic ladder bot at the requested difficulty rung.
    //   level            : Novice (Tier 1) .. Master (Tier 4)
    //   selfIndex        : 0 = P2 (default), -1 = P1 (BotDuel)
    //   seed             : deterministic RNG seed
    //   voidAware        : true uses DefaultVoidChampion + live outer VoidGuard safety pass
    //                      (inert on stages without VoidY, prevents cliff suicides on island)
    //   championOverride : optional custom DuelBot factory to wrap instead of the default champion
    public static SkillCappedBot Create(
        BotDifficulty level,
        int selfIndex = 0,
        int seed = 1234,
        bool voidAware = true,
        DuelBot championOverride = null)
        => Create(BotDifficultyProfile.For(level), selfIndex, seed, voidAware, championOverride);

    // Overload accepting a custom BotDifficultyProfile for experiments or extra rungs.
    public static SkillCappedBot Create(
        BotDifficultyProfile profile,
        int selfIndex = 0,
        int seed = 1234,
        bool voidAware = true,
        DuelBot championOverride = null)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        DuelBot champion = championOverride ?? (voidAware ? DefaultVoidChampion : DefaultChampion);
        IRemoteInputSource inner = champion(selfIndex, seed);
        return new SkillCappedBot(inner, profile, selfIndex, seed, voidAware);
    }

    // Convenience DuelBot delegate builder for BotDuel.Run / BotDuel.RoundRobin.
    public static DuelBot Factory(
        BotDifficulty level,
        bool voidAware = true,
        DuelBot championOverride = null)
        => (selfIndex, seed) => Create(level, selfIndex, seed, voidAware, championOverride);

    // Resolves a BotRoster key (or friendly alias such as "easy"/"medium"/"hard"/"master",
    // "tier1".."tier4", "novice".."master") into a BotDifficulty level.
    public static bool TryParse(string name, out BotDifficulty level)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            level = default;
            return false;
        }

        switch (name.Trim().ToLowerInvariant())
        {
            case "laddernovice":
            case "ladder:novice":
            case "novice":
            case "easy":
            case "tier1":
            case "1":
                level = BotDifficulty.Novice;
                return true;

            case "ladderfighter":
            case "ladder:fighter":
            case "fighter":
            case "medium":
            case "tier2":
            case "2":
                level = BotDifficulty.Fighter;
                return true;

            case "ladderveteran":
            case "ladder:veteran":
            case "veteran":
            case "hard":
            case "tier3":
            case "3":
                level = BotDifficulty.Veteran;
                return true;

            case "laddermaster":
            case "ladder:master":
            case "master":
            case "expert":
            case "tier4":
            case "4":
                level = BotDifficulty.Master;
                return true;

            default:
                level = default;
                return false;
        }
    }

    // Roster lookup helper for BotRoster.Create: returns true if `name` matches one of the
    // ladder roster keys and instantiates the corresponding void-aware ladder bot.
    public static bool TryCreateByRosterName(
        string name,
        out IRemoteInputSource bot,
        int selfIndex = 0,
        int seed = 1234,
        bool voidAware = true)
    {
        if (TryParse(name, out var level))
        {
            bot = Create(level, selfIndex, seed, voidAware);
            return true;
        }
        bot = null;
        return false;
    }
}
