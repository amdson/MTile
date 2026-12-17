using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Presentation;

// The web settings volume slider -> AudioMixer.MasterVolume mapping, and the two mixer
// behaviours the pause menu leans on (a volume change reaches live voices; a loop nobody
// sustains — as while paused — fades out and stops).
public class AudioVolumeTests
{
    private sealed class FakeVoice : IAudioVoice
    {
        public float LastVolume;
        public bool  Stopped;
        public bool  IsStopped => Stopped;
        public float Volume { set => LastVolume = value; }
        public float Pitch  { set { } }
        public float Pan    { set { } }
        public void  Stop() => Stopped = true;
    }

    private sealed class FakeBackend : IAudioBackend
    {
        public readonly List<FakeVoice> Started = new();
        public bool Has(SoundKind kind) => kind != SoundKind.None;
        public IAudioVoice Start(SoundKind kind, int variantSeed, bool loop, float pitch)
        {
            var v = new FakeVoice();
            Started.Add(v);
            return v;
        }
    }

    [Fact]
    public void DefaultSliderGivesTheShippedLoudness()
    {
        Assert.Equal(0.8f, AudioVolume.ToMasterVolume(AudioVolume.DefaultSlider), 4);
        Assert.Equal(0.8f, new AudioMixer(new FakeBackend()).MasterVolume, 4);
    }

    [Fact]
    public void CurveIsSquareOfSlider()
    {
        Assert.Equal(0f, AudioVolume.ToMasterVolume(0f));
        float full = AudioVolume.ToMasterVolume(1f);
        Assert.Equal(AudioVolume.MaxMaster, full, 5);
        Assert.Equal(full * 0.25f, AudioVolume.ToMasterVolume(0.5f), 5);
        Assert.Equal(full * 0.01f, AudioVolume.ToMasterVolume(0.1f), 5);
    }

    [Fact]
    public void CurveIsMonotonic()
    {
        float prev = -1f;
        for (int i = 0; i <= 100; i++)
        {
            float g = AudioVolume.ToMasterVolume(i / 100f);
            Assert.True(g > prev || (i == 0 && g == 0f));
            prev = g;
        }
    }

    [Theory]
    [InlineData(-0.5f, 0f)]
    [InlineData(2f, 1f)]
    [InlineData(float.NaN, AudioVolume.DefaultSlider)]
    [InlineData(float.PositiveInfinity, AudioVolume.DefaultSlider)]
    public void OutOfRangeSlidersAreClamped(float slider, float expectedSlider)
    {
        Assert.Equal(expectedSlider, AudioVolume.ClampSlider(slider));
        Assert.Equal(AudioVolume.ToMasterVolume(expectedSlider), AudioVolume.ToMasterVolume(slider));
    }

    [Fact]
    public void MasterVolumeChangeReachesAPlayingLoop()
    {
        var backend = new FakeBackend();
        var mixer = new AudioMixer(backend);
        var id = SoundId.ForPlayer(SoundKind.ChargeLoop, 0);

        mixer.BeginFrame();
        mixer.Sustain(id, gain: 0.5f, pitch: 0f, pos: Vector2.Zero);
        mixer.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Equal(0.5f * 0.8f, backend.Started[0].LastVolume, 4);

        mixer.MasterVolume = AudioVolume.ToMasterVolume(0.35f);   // half the slider: a quarter of the gain
        mixer.BeginFrame();
        mixer.Sustain(id, gain: 0.5f, pitch: 0f, pos: Vector2.Zero);
        mixer.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Single(backend.Started);                            // same voice, retargeted
        Assert.Equal(0.5f * 0.2f, backend.Started[0].LastVolume, 4);
    }

    [Fact]
    public void UnsustainedLoopStopsWithinAFewFrames()
    {
        // What a paused frame does: BeginFrame/EndFrame with no CollectLevel sustains.
        var backend = new FakeBackend();
        var mixer = new AudioMixer(backend);
        mixer.BeginFrame();
        mixer.Sustain(SoundId.ForPlayer(SoundKind.ChargeLoop, 0), 1f, 0f, Vector2.Zero);
        mixer.EndFrame(Vector2.Zero, 1f / 60f);

        for (int i = 0; i < 10; i++) { mixer.BeginFrame(); mixer.EndFrame(Vector2.Zero, 1f / 60f); }
        Assert.True(backend.Started[0].Stopped);
        Assert.Equal(0, mixer.LiveVoices);
    }
}
