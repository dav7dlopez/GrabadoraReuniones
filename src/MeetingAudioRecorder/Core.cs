using System.Text.Json;

namespace MeetingAudioRecorder;

public sealed class AppSettings
{
    public string? RenderDeviceId { get; set; }
    public string? CaptureDeviceId { get; set; }
    public string RecordingsFolder { get; set; } = "Recordings";
    public string OutputFormat { get; set; } = "MP3";
    public float MicrophoneGain { get; set; } = 0.8f;
    public float SystemGain { get; set; } = 0.8f;
    public int WindowX { get; set; } = -1; public int WindowY { get; set; } = -1;
}

public sealed class SettingsStore(string baseDirectory)
{
    private readonly string _path = Path.Combine(baseDirectory, "data", "settings.json");
    public AppSettings Load()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException) { return new(); }
    }
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public static class RecordingNames
{
    public static string Create(string folder, DateTime when, string extension)
    {
        Directory.CreateDirectory(folder);
        var stem = $"Reunion_{when:yyyy-MM-dd_HH-mm-ss}";
        var candidate = Path.Combine(folder, stem + extension); var n = 2;
        while (File.Exists(candidate)) candidate = Path.Combine(folder, $"{stem}_{n++}{extension}");
        return candidate;
    }
}

public static class AudioMath
{
    public static float Limit(float sample) => Math.Clamp(sample, -1f, 1f);
    public static void Mix(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> output, float gainA, float gainB)
    { for (var i = 0; i < output.Length; i++) output[i] = Limit((i < a.Length ? a[i] * gainA : 0) + (i < b.Length ? b[i] * gainB : 0)); }
    public static float Peak(ReadOnlySpan<float> samples) { var peak = 0f; foreach (var x in samples) peak = Math.Max(peak, Math.Abs(x)); return peak; }
    public static float[] MonoToStereo(ReadOnlySpan<float> mono)
    {
        var stereo = new float[mono.Length * 2]; for (var i = 0; i < mono.Length; i++) { stereo[i * 2] = mono[i]; stereo[i * 2 + 1] = mono[i]; } return stereo;
    }
    // Testable reference for format adaptation; production capture uses NAudio's WDL resampler.
    public static float[] ResampleLinear(ReadOnlySpan<float> source, int inputRate, int outputRate)
    {
        if (source.IsEmpty || inputRate <= 0 || outputRate <= 0) return [];
        var count = Math.Max(1, (int)Math.Round(source.Length * (double)outputRate / inputRate)); var output = new float[count];
        for (var i = 0; i < count; i++) { var at = i * (double)inputRate / outputRate; var left = Math.Min((int)at, source.Length - 1); var right = Math.Min(left + 1, source.Length - 1); output[i] = (float)(source[left] + (source[right] - source[left]) * (at - left)); }
        return output;
    }
}
