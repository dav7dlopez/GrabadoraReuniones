using System.Text.Json;

namespace MeetingAudioRecorder;

public sealed class AppSettings
{
    public string? RenderDeviceId { get; set; }
    public string? RenderDeviceName { get; set; }
    public string? CaptureDeviceId { get; set; }
    public string? CaptureDeviceName { get; set; }
    public string RecordingsFolder { get; set; } = "Recordings";
    public string OutputFormat { get; set; } = "MP3";
    public float MicrophoneGain { get; set; } = .8f;
    public float SystemGain { get; set; } = .8f;
    public bool AskForNameOnStop { get; set; } = true;
    public int WindowX { get; set; } = -1;
    public int WindowY { get; set; } = -1;
    public int WindowWidth { get; set; } = 640;
    public int WindowHeight { get; set; } = 420;
    public bool WindowMaximized { get; set; }
}

public sealed class SettingsStore(string baseDirectory)
{
    private readonly string _path = Path.Combine(baseDirectory, "data", "settings.json");
    public event Action<string>? Warning;
    public AppSettings Load()
    {
        if (!File.Exists(_path)) return new();
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            try { File.Move(_path, _path + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}.bak", true); }
            catch (IOException) { }
            Warning?.Invoke($"No se pudo leer settings.json ({ex.Message}). Se han cargado los valores predeterminados.");
            return new();
        }
    }
    public void Save(AppSettings settings)
    {
        var folder = Path.GetDirectoryName(_path)!; Directory.CreateDirectory(folder);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, _path, true);
    }
}

public sealed record DeviceIdentity(string Id, string Name);

public static class DeviceSelection
{
    public static T? Resolve<T>(IEnumerable<T> devices, string? id, string? name, Func<T, DeviceIdentity> identity) where T : class
    {
        var all = devices.ToList();
        return all.FirstOrDefault(d => string.Equals(identity(d).Id, id, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(d => string.Equals(identity(d).Name, name, StringComparison.OrdinalIgnoreCase));
    }
}

public static class RecordingNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
    public static string SanitizeStem(string value)
    {
        var invalid = Path.GetInvalidFileNameChars(); var cleaned = new string(value.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) || Reserved.Contains(cleaned) ? "Reunion" : cleaned;
    }
    public static string Create(string folder, DateTime when, string extension) => CreateUnique(folder, $"Reunion_{when:yyyy-MM-dd_HH-mm-ss}", extension);
    public static string CreateUnique(string folder, string stem, string extension)
    {
        Directory.CreateDirectory(folder); stem = SanitizeStem(stem); extension = extension.StartsWith('.') ? extension : "." + extension;
        var candidate = Path.Combine(folder, stem + extension); var n = 2;
        while (File.Exists(candidate)) candidate = Path.Combine(folder, $"{stem}_{n++}{extension}");
        return candidate;
    }
    public static string ResolveFolder(string baseDirectory, string configured) => Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(baseDirectory, configured));
}

public static class AudioMath
{
    public static float Limit(float sample) => Math.Clamp(sample, -1f, 1f);
    public static void Mix(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> output, float gainA, float gainB) { for (var i = 0; i < output.Length; i++) output[i] = Limit((i < a.Length ? a[i] * gainA : 0) + (i < b.Length ? b[i] * gainB : 0)); }
    public static float Peak(ReadOnlySpan<float> samples) { var peak = 0f; foreach (var x in samples) peak = Math.Max(peak, Math.Abs(x)); return peak; }
    public static float[] MonoToStereo(ReadOnlySpan<float> mono) { var stereo = new float[mono.Length * 2]; for (var i = 0; i < mono.Length; i++) { stereo[i * 2] = mono[i]; stereo[i * 2 + 1] = mono[i]; } return stereo; }
    public static float[] ResampleLinear(ReadOnlySpan<float> source, int inputRate, int outputRate) { if (source.IsEmpty || inputRate <= 0 || outputRate <= 0) return []; var count = Math.Max(1, (int)Math.Round(source.Length * (double)outputRate / inputRate)); var output = new float[count]; for (var i = 0; i < count; i++) { var at = i * (double)inputRate / outputRate; var left = Math.Min((int)at, source.Length - 1); var right = Math.Min(left + 1, source.Length - 1); output[i] = (float)(source[left] + (source[right] - source[left]) * (at - left)); } return output; }
}

/// <summary>Conservative speech profile for clear meetings and reliable transcription.</summary>
public static class Mp3SpeechProfile
{
    public const int Bitrate = 96_000;
    public const string Description = "Voz nítida: mono, 96 kbps";
}
