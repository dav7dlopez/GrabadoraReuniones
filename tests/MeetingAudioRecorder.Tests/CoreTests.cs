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
    [Fact] public void Device_selection_prefers_stable_id_then_name()
    {
        var devices = new[] { new DeviceIdentity("old", "Auriculares"), new DeviceIdentity("new", "Auriculares USB") };
        Assert.Equal("new", DeviceSelection.Resolve(devices, "new", "Auriculares", d => d)?.Id);
        Assert.Equal("old", DeviceSelection.Resolve(devices, "missing", "Auriculares", d => d)?.Id);
    }
    [Fact] public void Corrupt_settings_are_backed_up_and_defaults_loaded()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); try { Directory.CreateDirectory(Path.Combine(dir, "data")); File.WriteAllText(Path.Combine(dir, "data", "settings.json"), "not-json"); var store = new SettingsStore(dir); var settings = store.Load(); Assert.Equal("Recordings", settings.RecordingsFolder); Assert.Single(Directory.GetFiles(Path.Combine(dir, "data"), "*.bak")); } finally { Directory.Delete(dir, true); }
    }
    [Fact] public void Destination_supports_portable_and_absolute_paths()
    {
        Assert.EndsWith(Path.Combine("app", "Recordings"), RecordingNames.ResolveFolder(Path.Combine(Path.DirectorySeparatorChar.ToString(), "app"), "Recordings"));
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()), RecordingNames.ResolveFolder("ignored", Path.GetTempPath()));
    }
    [Theory] [InlineData("Reunion: Proyecto", "Reunion_ Proyecto")] [InlineData("CON", "Reunion")] [InlineData("  ", "Reunion")]
    public void File_names_are_sanitized(string value, string expected) => Assert.Equal(expected, RecordingNames.SanitizeStem(value));
    [Fact] public void Ask_for_name_preference_persists()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); try { var store = new SettingsStore(dir); store.Save(new AppSettings { AskForNameOnStop = false, RecordingsFolder = "D:\\Audio" }); var loaded = store.Load(); Assert.False(loaded.AskForNameOnStop); Assert.Equal("D:\\Audio", loaded.RecordingsFolder); } finally { Directory.Delete(dir, true); }
    }
    [Fact] public void Speech_mp3_profile_uses_a_conservative_96_kbps_bitrate()
    {
        Assert.Equal(96_000, Mp3SpeechProfile.Bitrate);
        Assert.Contains("96", Mp3SpeechProfile.Description);
    }
    [Fact] public void Transcriptions_are_siblings_of_the_recordings_folder()
    {
        var recordings = Path.Combine(Path.GetTempPath(), "MeetingAudioRecorder", "Recordings");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "MeetingAudioRecorder", "Transcripciones"), TranscriptionPaths.ResolveFolder(recordings));
    }
    [Fact] public void Only_files_inside_configured_recordings_are_accepted_for_transcription()
    {
        var recordings = Path.Combine(Path.GetTempPath(), "MeetingAudioRecorder", "Recordings");
        Assert.True(TranscriptionPaths.IsInsideRecordings(Path.Combine(recordings, "Reunion.mp3"), recordings));
        Assert.False(TranscriptionPaths.IsInsideRecordings(Path.Combine(Path.GetTempPath(), "elsewhere.mp3"), recordings));
    }
}
