using System;

namespace MTile;

// The player's volume slider (0..1, as shown) -> AudioMixer.MasterVolume.
// Perceptual curve: gain = slider², because a straight scale bunches all the useful
// change at the bottom of the slider (Plans/GAMEPLAY_VISUAL_POLISH.md §7F). Scaled so
// the 70% default lands exactly on the loudness the game shipped with (MasterVolume 0.8).
// Pure, so it is testable without a game window. Render-only: never read by the sim.
public static class AudioVolume
{
    public const float DefaultSlider   = 0.7f;
    public const float ReferenceMaster = 0.8f;   // MasterVolume before the slider existed
    // Top of the slider: 0.8 / 0.49 ≈ 1.63. Per-voice volume is still clamped to 1 in
    // AudioMixer.EndFrame, so this only lifts quiet/distant voices, never past full scale.
    public const float MaxMaster       = ReferenceMaster / (DefaultSlider * DefaultSlider);

    // NaN / infinity fall back to the default; everything else is clamped into 0..1.
    public static float ClampSlider(float slider)
        => float.IsFinite(slider) ? Math.Clamp(slider, 0f, 1f) : DefaultSlider;

    public static float ToMasterVolume(float slider)
    {
        float s = ClampSlider(slider);
        return Math.Clamp(s * s * MaxMaster, 0f, MaxMaster);
    }
}
