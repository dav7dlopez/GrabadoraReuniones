using MeetingAudioRecorder;
using Xunit;

namespace MeetingAudioRecorder.Tests;

public sealed class CoreTests
{
    [Fact] public void Mix_applies_gain_and_limits_clipping() { var result = new float[2]; AudioMath.Mix([.8f, -.8f], [.8f, -.8f], result, 1, 1); Assert.Equal(1, result[0]); Assert.Equal(-1, result[1]); }
    [Fact] public void Mix_inserts_silence_for_missing_source() { var result = new float[3]; AudioMath.Mix([.5f], [], result, 1, 1); Assert.Equal([.5f, 0, 0], result); }
    [Fact] public void Peak_uses_absolute_amplitude() => Assert.Equal(.75f, AudioMath.Peak([-.75f, .2f]));
    [Fact] public void Mono_conversion_duplicates_each_sample() => Assert.Equal([.2f, .2f, -.5f, -.5f], AudioMath.MonoToStereo([.2f, -.5f]));
    [Fact] public void Resampling_adapts_sample_count() => Assert.Equal(4, AudioMath.ResampleLinear([0f, 1f], 2, 4).Length);
    [Fact] public void Names_never_overwrite_existing_recording()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); try { var first = RecordingNames.Create(dir, new DateTime(2026, 1, 2, 3, 4, 5), ".wav"); File.WriteAllBytes(first, []); var second = RecordingNames.Create(dir, new DateTime(2026, 1, 2, 3, 4, 5), ".wav"); Assert.EndsWith("_2.wav", second); } finally { Directory.Delete(dir, true); }
    }
    [Fact] public void Settings_round_trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); try { var store = new SettingsStore(dir); store.Save(new AppSettings { RenderDeviceId = "render", MicrophoneGain = .7f }); var loaded = store.Load(); Assert.Equal("render", loaded.RenderDeviceId); Assert.Equal(.7f, loaded.MicrophoneGain); } finally { Directory.Delete(dir, true); }
    }
}
