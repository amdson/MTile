using System;
using System.Collections.Generic;

namespace MTile.Net;

// Four-rung bot difficulty ladder. Each level maps to a data-driven BotDifficultyProfile
// that caps ANY underlying champion bot (defaulting to Apex / ApexIsland) through principled,
// human-like input limiters rather than hard-coding per-bot hacks.
public enum BotDifficulty
{
    Novice  = 0,  // Tier 1 (Easy)   — approachable for new players, slow reflexes, readable habits
    Fighter = 1,  // Tier 2 (Medium) — casual duel with moderate reflexes and clear openings
    Veteran = 2,  // Tier 3 (Hard)   — full-kit challenger with modestly capped reaction and cadence
    Master  = 3,  // Tier 4 (Master) — uncapped champion bot at full strength
}

// Principled strength-capping parameters applied by SkillCappedBot to any IRemoteInputSource.
// Pure immutable data: tuning a tier or adding a new rung requires zero wrapper code changes.
public sealed class BotDifficultyProfile
{
    public BotDifficulty Level       { get; init; }
    public string        Id          { get; init; } = "";
    public string        DisplayName { get; init; } = "";
    public string        RosterName  { get; init; } = "";
    public string        RosterLabel { get; init; } = "";
    public string        Summary     { get; init; } = "";

    // ── 1. Reflex & Reaction Latency ─────────────────────────────────────────────
    // Additional input-pipeline latency on top of the champion bot's base perception lag
    // (ApexSense.ReactionFrames = 6f). Emergency void recovery bypasses this delay.
    public int ExtraReactionFrames { get; init; }

    // Minimum frames to hold a horizontal walk direction change before reassessing,
    // softening frame-perfect 60 Hz micro-spacing into human-cadence movement chunks.
    public int DecisionHoldFrames  { get; init; }

    // ── 2. Move-Spam Limiting ────────────────────────────────────────────────────
    // Applied to IAttackPacedBot.AttackCooldownScale when supported by the underlying bot
    // (1.0f = stock cooldowns; > 1.0f stretches attack cooldowns and shared no-attack gap).
    public float AttackCooldownScale { get; init; } = 1f;

    // Input-layer minimum frames between new attack button starts (LMB / RMB). Enforced
    // even if the underlying champion bot does not implement IAttackPacedBot.
    public int MinAttackGapFrames  { get; init; }

    // Maximum accepted attack starts within BurstWindowFrames before triggering a natural
    // breathing pause (BurstRestFrames) where movement continues but attack buttons rest.
    // 0 disables burst resting.
    public int MaxBurstAttacks     { get; init; }
    public int BurstWindowFrames   { get; init; } = 90;
    public int BurstRestFrames     { get; init; }

    // ── 3. Repetitive / Readable Behavior Patterns ───────────────────────────────
    // Probability [0..1] on a movement/guard/attack transition of committing to a readable
    // human habit (linear drift, over-held shield, or brief post-attack pause).
    public float HabitLockChance     { get; init; }
    public int   HabitRepeatFrames   { get; init; }
    public int   HabitCooldownFrames { get; init; }

    // Probability [0..1] of dropping/missing a reactive pure guard (Shift alone) so attacks
    // can land without getting frame-perfectly parried on lower rungs.
    public float DefenseDropChance   { get; init; }

    // Probability [0..1] of softening advanced Shift chords (Shift+Space ground dash -> jump,
    // Shift+LMB grab/clod peel suppressed) on lower tiers.
    public float ShiftChordSuppressChance { get; init; }

    // ── 4. Aim & Precision Softening ─────────────────────────────────────────────
    // Low-pass filter alpha (0..1] for player-relative cursor tracking (1.0f = exact/instant).
    public float AimLagAlpha         { get; init; } = 1f;

    // Radius (px) of slow, smoothly-wandering deterministic cursor drift (0f = laser-accurate).
    public float AimJitterPx         { get; init; }

    // Acceptance probability (0..1] for RightClick block-building / terrain maneuvers.
    public float BlockBuildRateScale { get; init; } = 1f;

    // True when every limiter is neutral — SkillCappedBot acts as a zero-handicap pass-through.
    public bool IsUncapped =>
        ExtraReactionFrames <= 0
        && DecisionHoldFrames <= 0
        && MathF.Abs(AttackCooldownScale - 1f) < 1e-4f
        && MinAttackGapFrames <= 0
        && MaxBurstAttacks <= 0
        && BurstRestFrames <= 0
        && HabitLockChance <= 0f
        && DefenseDropChance <= 0f
        && ShiftChordSuppressChance <= 0f
        && AimLagAlpha >= 1f
        && AimJitterPx <= 0f
        && BlockBuildRateScale >= 1f;

    // Approximate total reaction latency in frames, combining a champion's base delay + cap.
    public int ApproximateTotalReactionFrames(int baseReactionFrames = ApexSense.ReactionFrames)
        => baseReactionFrames + Math.Max(0, ExtraReactionFrames);

    // ── Curated 4-Tier Ladder Profiles ───────────────────────────────────────────

    public static readonly BotDifficultyProfile Novice = new()
    {
        Level                    = BotDifficulty.Novice,
        Id                       = "novice",
        DisplayName              = "Novice",
        RosterName               = "LadderNovice",
        RosterLabel              = "Tier 1: Novice (Easy — slow reflexes, readable habits)",
        Summary                  = "Approachable beginner opponent with relaxed reflexes, wide attack pauses, predictable habits, and softened aim — while still respecting cliffs.",
        ExtraReactionFrames      = 18,    // ~24f (~400 ms) total reaction
        DecisionHoldFrames       = 9,
        AttackCooldownScale      = 2.6f,
        MinAttackGapFrames       = 34,
        MaxBurstAttacks          = 2,
        BurstWindowFrames        = 100,
        BurstRestFrames          = 44,
        HabitLockChance          = 0.42f,
        HabitRepeatFrames        = 34,
        HabitCooldownFrames      = 80,
        DefenseDropChance        = 0.70f,
        ShiftChordSuppressChance = 0.40f,
        AimLagAlpha              = 0.24f,
        AimJitterPx              = 20f,
        BlockBuildRateScale      = 0.25f,
    };

    public static readonly BotDifficultyProfile Fighter = new()
    {
        Level                    = BotDifficulty.Fighter,
        Id                       = "fighter",
        DisplayName              = "Fighter",
        RosterName               = "LadderFighter",
        RosterLabel              = "Tier 2: Fighter (Medium — casual duel, clear openings)",
        Summary                  = "Solid casual duel with human-paced reflexes, moderate attack cadence, occasional telegraphed habits, and beatable defense.",
        ExtraReactionFrames      = 9,     // ~15f (~250 ms) total reaction
        DecisionHoldFrames       = 4,
        AttackCooldownScale      = 1.55f,
        MinAttackGapFrames       = 16,
        MaxBurstAttacks          = 4,
        BurstWindowFrames        = 85,
        BurstRestFrames          = 20,
        HabitLockChance          = 0.18f,
        HabitRepeatFrames        = 20,
        HabitCooldownFrames      = 120,
        DefenseDropChance        = 0.32f,
        ShiftChordSuppressChance = 0.10f,
        AimLagAlpha              = 0.55f,
        AimJitterPx              = 9f,
        BlockBuildRateScale      = 0.65f,
    };

    public static readonly BotDifficultyProfile Veteran = new()
    {
        Level                    = BotDifficulty.Veteran,
        Id                       = "veteran",
        DisplayName              = "Veteran",
        RosterName               = "LadderVeteran",
        RosterLabel              = "Tier 3: Veteran (Hard — crisp kit, fair counterplay)",
        Summary                  = "Strong full-kit challenger using spacing, clods, terrain, and edge play, with modestly capped reflexes and cadence for crisp counterplay.",
        ExtraReactionFrames      = 3,     // ~9f (~150 ms) total reaction
        DecisionHoldFrames       = 2,
        AttackCooldownScale      = 1.18f,
        MinAttackGapFrames       = 6,
        MaxBurstAttacks          = 6,
        BurstWindowFrames        = 70,
        BurstRestFrames          = 8,
        HabitLockChance          = 0.06f,
        HabitRepeatFrames        = 10,
        HabitCooldownFrames      = 180,
        DefenseDropChance        = 0.10f,
        ShiftChordSuppressChance = 0.0f,
        AimLagAlpha              = 0.84f,
        AimJitterPx              = 3f,
        BlockBuildRateScale      = 0.88f,
    };

    public static readonly BotDifficultyProfile Master = new()
    {
        Level                    = BotDifficulty.Master,
        Id                       = "master",
        DisplayName              = "Master",
        RosterName               = "LadderMaster",
        RosterLabel              = "Tier 4: Master (Full-strength champion)",
        Summary                  = "Uncapped champion bot at full reaction speed, cadence, precision, and edge play.",
        ExtraReactionFrames      = 0,     // 6f (100 ms) champion base reaction
        DecisionHoldFrames       = 0,
        AttackCooldownScale      = 1.0f,
        MinAttackGapFrames       = 0,
        MaxBurstAttacks          = 0,
        BurstWindowFrames        = 0,
        BurstRestFrames          = 0,
        HabitLockChance          = 0.0f,
        HabitRepeatFrames        = 0,
        HabitCooldownFrames      = 0,
        DefenseDropChance        = 0.0f,
        ShiftChordSuppressChance = 0.0f,
        AimLagAlpha              = 1.0f,
        AimJitterPx              = 0.0f,
        BlockBuildRateScale      = 1.0f,
    };

    public static readonly IReadOnlyList<BotDifficultyProfile> All = new[]
    {
        Novice,
        Fighter,
        Veteran,
        Master,
    };

    public static BotDifficultyProfile For(BotDifficulty level) => level switch
    {
        BotDifficulty.Novice  => Novice,
        BotDifficulty.Fighter => Fighter,
        BotDifficulty.Veteran => Veteran,
        BotDifficulty.Master  => Master,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown bot difficulty level."),
    };
}
