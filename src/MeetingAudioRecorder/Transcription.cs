using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NAudio.Wave;

namespace MeetingAudioRecorder;

public sealed record TranscriptionProgress(string Phase, int? Percent, TimeSpan? Processed, TimeSpan? Remaining);

public sealed class LocalTranscriber(string baseDirectory, AppLogger log)
{
    private static readonly Regex Segment = new(@"^\s*\[(?<from>\d{2}:\d{2}:\d{2}\.\d{3})\s+-->\s+(?<to>\d{2}:\d{2}:\d{2}\.\d{3})\]\s*(?<text>.+)$", RegexOptions.Compiled);
    private static readonly Regex EngineProgress = new(@"progress\s*=\s*(?<percent>\d+)%", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private readonly string _baseDirectory = baseDirectory;
    private readonly AppLogger _log = log;

    public async Task<string> TranscribeAsync(string sourcePath, string recordingsFolder, IProgress<TranscriptionProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("No se encontró el archivo de audio.", sourcePath);
        var executable = Path.Combine(_baseDirectory, "transcriber", "whisper-cli.exe");
        var model = Path.Combine(_baseDirectory, "transcriber", "models", "ggml-small-q5_1.bin");
        if (!File.Exists(executable) || !File.Exists(model)) throw new InvalidOperationException("No está instalado el motor local de transcripción. Descargue de nuevo el portable completo de la versión 2.0.2.");

        var transcriptFolder = TranscriptionPaths.ResolveFolder(recordingsFolder);
        Directory.CreateDirectory(transcriptFolder);
        var finalPath = RecordingNames.CreateUnique(transcriptFolder, Path.GetFileNameWithoutExtension(sourcePath), ".md");
        var partialPath = finalPath + ".partial";
        try
        {
            progress.Report(new("Analizando audio local", null, null, null));
            TimeSpan duration;
            using (var reader = new AudioFileReader(sourcePath)) duration = reader.TotalTime;
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new("Transcribiendo localmente", 0, TimeSpan.Zero, null));
            // whisper.cpp decodes the original MP3 itself. This avoids a lossy or silent
            // intermediary conversion on systems whose Media Foundation codecs differ.
            var lines = await RunWhisperAsync(executable, model, sourcePath, duration, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new("Guardando Markdown", 100, duration, TimeSpan.Zero));
            await File.WriteAllTextAsync(partialPath, BuildMarkdown(sourcePath, lines), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(partialPath, finalPath);
            _log.Info($"Transcription saved: {finalPath}");
            return finalPath;
        }
        finally
        {
            TryDelete(partialPath);
        }
    }

    private async Task<List<string>> RunWhisperAsync(string executable, string model, string wav, TimeSpan duration, IProgress<TranscriptionProgress> progress, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo { FileName = executable, WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, CreateNoWindow = true } };
        process.StartInfo.ArgumentList.Add("-m"); process.StartInfo.ArgumentList.Add(model);
        process.StartInfo.ArgumentList.Add("-f"); process.StartInfo.ArgumentList.Add(wav);
        process.StartInfo.ArgumentList.Add("-l"); process.StartInfo.ArgumentList.Add("es");
        process.StartInfo.ArgumentList.Add("-t"); process.StartInfo.ArgumentList.Add("2");
        process.StartInfo.ArgumentList.Add("--print-progress"); // Whisper reports genuine compute progress every 5%.
        if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar el motor local de transcripción.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) { _log.Info($"No se pudo reducir la prioridad del transcriptor: {ex.Message}"); }
        using var registration = cancellationToken.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var lines = new List<string>(); var stopwatch = Stopwatch.StartNew(); var error = new StringBuilder(); var lastPercent = 0;
        var errorTask = Task.Run(async () =>
        {
            while (true)
            {
                var line = await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                error.AppendLine(line);
                _log.Info($"Whisper: {line}");
                var match = EngineProgress.Match(line);
                if (!match.Success || !int.TryParse(match.Groups["percent"].Value, out var percent) || percent <= lastPercent) continue;
                lastPercent = Math.Clamp(percent, 0, 100);
                var fraction = lastPercent / 100d;
                TimeSpan? remaining = fraction > .01 ? TimeSpan.FromSeconds(Math.Max(0, stopwatch.Elapsed.TotalSeconds / fraction - stopwatch.Elapsed.TotalSeconds)) : null;
                progress.Report(new("Transcribiendo localmente", lastPercent, TimeSpan.FromSeconds(duration.TotalSeconds * fraction), remaining));
            }
        }, cancellationToken);
        while (true)
        {
            var output = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (output is null) break;
            if (string.IsNullOrWhiteSpace(output)) continue;
            var match = Segment.Match(output);
            if (!match.Success) continue;
            lines.Add($"[{match.Groups["from"].Value[..8]}] {match.Groups["text"].Value.Trim()}");
            if (!TimeSpan.TryParse(match.Groups["to"].Value, out var completed) || duration <= TimeSpan.Zero) continue;
            var fraction = Math.Clamp(completed.TotalSeconds / duration.TotalSeconds, 0, 1);
            if (lastPercent == 0)
            {
                // A completed segment is real information, but not a smooth percentage.
                // Keep the bar indeterminate until the engine exposes its own progress events.
                progress.Report(new($"Transcribiendo bloque de audio hasta {completed:hh\\:mm\\:ss}", null, completed, null));
            }
        }
        await errorTask.ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException($"El motor local de transcripción no pudo completar el audio (código {process.ExitCode})." + (error.Length == 0 ? string.Empty : " " + error.ToString().Trim()));
        if (lines.Count == 0) _log.Info("Whisper completed without timestamped speech segments.");
        return lines;
    }

    private static string BuildMarkdown(string sourcePath, IEnumerable<string> lines)
    {
        var body = string.Join(Environment.NewLine, lines);
        if (string.IsNullOrWhiteSpace(body)) body = "_No se detectó voz transcribible en el audio._";
        return $"# Transcripción — {Path.GetFileNameWithoutExtension(sourcePath)}{Environment.NewLine}{Environment.NewLine}- Audio: `{Path.GetFileName(sourcePath)}`{Environment.NewLine}- Idioma: español{Environment.NewLine}- Procesamiento: local, sin conexión{Environment.NewLine}{Environment.NewLine}## Transcripción{Environment.NewLine}{Environment.NewLine}{body}{Environment.NewLine}";
    }
    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } }
}

public static class TranscriptionPaths
{
    public static string ResolveFolder(string recordingsFolder) => Path.Combine(Directory.GetParent(recordingsFolder)?.FullName ?? recordingsFolder, "Transcripciones");
    public static bool IsInsideRecordings(string path, string recordingsFolder)
    {
        var root = Path.GetFullPath(recordingsFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class TranscriptionForm : Form
{
    private readonly string _baseDirectory; private readonly string _recordingsFolder; private readonly AppLogger _log;
    private readonly TextBox _audio = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly Button _browse = new() { Text = "Examinar…", AutoSize = true }, _start = new() { Text = "Iniciar transcripción", AutoSize = true, Enabled = false }, _cancel = new() { Text = "Cancelar", AutoSize = true, Enabled = false }, _open = new() { Text = "Abrir transcripción", AutoSize = true, Enabled = false };
    private readonly Label _status = new() { Text = "Seleccione una grabación MP3.", AutoSize = true }, _details = new() { AutoSize = true };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Continuous };
    private CancellationTokenSource? _cancellation; private string? _transcript;
    public TranscriptionForm(string baseDirectory, string recordingsFolder, AppLogger log)
    {
        _baseDirectory = baseDirectory; _recordingsFolder = recordingsFolder; _log = log;
        Text = "Transcribir grabación"; MinimumSize = new Size(690, 300); Size = new Size(800, 360); StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 6 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); for (var i = 0; i < 6; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles[3] = new RowStyle(SizeType.Absolute, 26);
        void Add(int row, string label, Control control) { root.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 18, 7) }, 0, row); control.Dock = DockStyle.Fill; control.Margin = new Padding(0, 7, 0, 7); root.Controls.Add(control, 1, row); }
        var fileRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 }; fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); fileRow.Controls.Add(_audio, 0, 0); fileRow.Controls.Add(_browse, 1, 0);
        Add(0, "Grabación MP3", fileRow); Add(1, "Estado", _status); Add(2, "Progreso", _details); Add(3, string.Empty, _progress);
        var note = new Label { Text = "La transcripción se procesa localmente y no bloquea la grabación. El modelo incluido usa recursos limitados para mantener la estabilidad.", AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.DimGray, MaximumSize = new Size(700, 0), Margin = new Padding(0, 10, 0, 6) }; root.Controls.Add(note, 0, 4); root.SetColumnSpan(note, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) }; actions.Controls.AddRange([_open, _cancel, _start]); root.Controls.Add(actions, 0, 5); root.SetColumnSpan(actions, 2); Controls.Add(root);
        _browse.Click += (_, _) => Browse(); _start.Click += async (_, _) => await StartAsync(); _cancel.Click += (_, _) => _cancellation?.Cancel(); _open.Click += (_, _) => { if (_transcript is not null) Process.Start(new ProcessStartInfo { FileName = _transcript, UseShellExecute = true }); };
        FormClosing += OnTranscriptionFormClosing;
    }
    private void Browse()
    {
        using var picker = new OpenFileDialog { Title = "Seleccione una grabación MP3", InitialDirectory = Directory.Exists(_recordingsFolder) ? _recordingsFolder : _baseDirectory, Filter = "Grabaciones MP3 (*.mp3)|*.mp3", Multiselect = false, CheckFileExists = true };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        if (!TranscriptionPaths.IsInsideRecordings(picker.FileName, _recordingsFolder)) { MessageBox.Show("Seleccione un MP3 ubicado dentro de la carpeta de grabaciones configurada.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        _audio.Text = picker.FileName; _start.Enabled = true; _status.Text = "Preparado para transcribir localmente."; _details.Text = string.Empty; _progress.Value = 0;
    }
    private async Task StartAsync()
    {
        if (string.IsNullOrWhiteSpace(_audio.Text)) return;
        _cancellation = new CancellationTokenSource(); SetRunning(true); _progress.Style = ProgressBarStyle.Marquee; _status.Text = "Preparando audio local…"; _details.Text = "";
        var progress = new Progress<TranscriptionProgress>(UpdateProgress);
        try
        {
            _transcript = await new LocalTranscriber(_baseDirectory, _log).TranscribeAsync(_audio.Text, _recordingsFolder, progress, _cancellation.Token);
            _status.Text = "Transcripción guardada correctamente."; _details.Text = Path.GetFileName(_transcript); _progress.Style = ProgressBarStyle.Continuous; _progress.Value = 100; _open.Enabled = true;
        }
        catch (OperationCanceledException) { _status.Text = "Transcripción cancelada. No se ha creado ningún Markdown."; _details.Text = string.Empty; _progress.Style = ProgressBarStyle.Continuous; _progress.Value = 0; }
        catch (Exception ex) { _log.Error("Local transcription", ex); _status.Text = "No se pudo transcribir el archivo."; _details.Text = ex.Message; _progress.Style = ProgressBarStyle.Continuous; _progress.Value = 0; MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { _cancellation.Dispose(); _cancellation = null; SetRunning(false); }
    }
    private void UpdateProgress(TranscriptionProgress update)
    {
        _status.Text = update.Phase;
        if (update.Percent is not int percent) { _progress.Style = ProgressBarStyle.Marquee; _details.Text = "Preparando el audio…"; return; }
        _progress.Style = ProgressBarStyle.Continuous; _progress.Value = Math.Clamp(percent, 0, 100);
        var processed = update.Processed is null ? string.Empty : $"{update.Processed.Value:hh\\:mm\\:ss} procesados";
        var remaining = update.Remaining is null ? "calculando tiempo restante…" : $"aprox. {update.Remaining.Value:hh\\:mm\\:ss} restantes";
        _details.Text = $"{percent}% · {processed}{(processed.Length > 0 ? " · " : string.Empty)}{remaining}";
    }
    private void SetRunning(bool running) { _browse.Enabled = !running; _start.Enabled = !running && !string.IsNullOrWhiteSpace(_audio.Text); _cancel.Enabled = running; }
    private void OnTranscriptionFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_cancellation is null) return;
        var answer = MessageBox.Show("Hay una transcripción en curso. ¿Desea cancelarla y cerrar esta ventana?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes) { e.Cancel = true; return; }
        _cancellation.Cancel(); e.Cancel = true;
    }
}
