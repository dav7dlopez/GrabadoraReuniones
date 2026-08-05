namespace MeetingAudioRecorder;

public sealed class AppLogger
{
    private readonly object _gate = new();
    private readonly string _path;
    public AppLogger(string baseDirectory)
    {
        var folder = Path.Combine(baseDirectory, "logs"); Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, $"recorder-{DateTime.Today:yyyy-MM-dd}.log");
    }
    public void Info(string message) { lock (_gate) File.AppendAllText(_path, $"{DateTime.Now:O} {message}{Environment.NewLine}"); }
    public void Error(string message, Exception ex) => Info($"ERROR {message}: {ex}");
}
