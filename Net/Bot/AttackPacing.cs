using System;

namespace MTile.Net;

// Per-bot attack pacing: one scale that slows how often a bot ATTACKS while leaving its
// movement, spacing, guard/parry, dodges and terrain defence at stock timing (the
// tutorial's surface duel, Stage.BotAttackCooldownScale; Plans/TUTORIAL_PLAN.md §7).
//
// A maneuver is an attack when BotManeuver.IsAttack says so. When one finishes (or is
// aborted), two things stretch with Scale:
//   * its own cooldown: round(Cooldown * Scale);
//   * a shared gap, round((Scale - 1) * GapFramesPerScale) frames, during which NO attack
//     maneuver may start. Without it the scale would do little: the melee families pace
//     their strings with a few-frame cooldown (BulldogString's is 4) and rotate between
//     attacks, so stretching per-maneuver cooldowns alone leaves no visible gap.
// Scale == 1 touches nothing: cooldowns come back unchanged and the gap never opens, so a
// stock bot is bit-identical to one that has no pacing at all.
//
// Owned by one bot instance and set before its first Poll; nothing static, nothing
// random, so a paced bot stays deterministic.
public sealed class AttackPacing
{
    // Shared no-attack gap per unit of scale above 1, frames. Starting point, tune by feel.
    public const float GapFramesPerScale = 30f;

    public float Scale = 1f;

    private int _gapLeft;
    // Frames until any attack may start again (0 = free).
    public int GapLeft => _gapLeft;

    // Once per Poll, alongside the brain's cooldown tick.
    public void Tick() { if (_gapLeft > 0) _gapLeft--; }

    // True ⇒ the brain must not consider this maneuver this frame.
    public bool Blocks(bool isAttack) => isAttack && _gapLeft > 0;

    // The cooldown to set when a maneuver releases; opens the shared gap for an attack.
    public int CooldownOnFinish(int stock, bool isAttack)
    {
        if (!isAttack || Scale == 1f) return stock;
        int gap = (int)MathF.Round((Scale - 1f) * GapFramesPerScale);
        if (gap > _gapLeft) _gapLeft = gap;
        return Math.Max(0, (int)MathF.Round(stock * Scale));
    }
}

// A bot whose attack cadence can be stretched (Game1 sets it from Stage.BotAttackCooldownScale
// right after creating the bot, before the first Poll).
public interface IAttackPacedBot
{
    float AttackCooldownScale { get; set; }
}
