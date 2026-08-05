using System.Diagnostics;

namespace MeetingAudioRecorder;

public sealed class MainForm : Form
{
    private readonly string _baseDirectory; private readonly SettingsStore _settingsStore; private readonly AppLogger _log; private readonly DeviceService _devices = new();
    private AppSettings _settings; private RecordingEngine? _engine; private DateTime _started; private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly Button _start = new() { Text = "Iniciar grabación", AutoSize = true }, _stop = new() { Text = "Detener", AutoSize = true, Enabled = false };
    private readonly Label _status = new() { Text = "Preparado", AutoSize = true }, _duration = new() { Text = "00:00:00", AutoSize = true }, _file = new() { AutoSize = true, MaximumSize = new Size(430, 0) };
    private readonly ProgressBar _micLevel = new() { Maximum = 100, Width = 230 }, _systemLevel = new() { Maximum = 100, Width = 230 };
    public MainForm(string baseDirectory)
    {
        _baseDirectory = baseDirectory; _settingsStore = new(baseDirectory); _settings = _settingsStore.Load(); _log = new(baseDirectory);
        Text = "Meeting Audio Recorder 1.0.0"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; ClientSize = new Size(490, 255); StartPosition = FormStartPosition.CenterScreen;
        var settings = new Button { Text = "Configuración", AutoSize = true }; var recordings = new LinkLabel { Text = "Abrir grabaciones", AutoSize = true }; var logs = new LinkLabel { Text = "Abrir logs", AutoSize = true };
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, AutoSize = true };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Row(string label, Control control) { panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 5, 12, 5) }, 0, panel.RowCount); panel.Controls.Add(control, 1, panel.RowCount++); }
        var buttons = new FlowLayoutPanel { AutoSize = true }; buttons.Controls.AddRange([_start, _stop, settings]);
        Row("Estado", _status); Row("Duración", _duration); Row("Micrófono", _micLevel); Row("Audio de salida", _systemLevel); Row("Archivo", _file); Row("", buttons); var links = new FlowLayoutPanel { AutoSize = true }; links.Controls.AddRange([recordings, logs]); Row("", links);
        panel.Controls.Add(new Label { Text = "Grabe únicamente conforme a las políticas de su empresa y la legislación aplicable.", AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.DimGray }, 0, panel.RowCount); panel.SetColumnSpan(panel.GetControlFromPosition(0, panel.RowCount)!, 2); Controls.Add(panel);
        _start.Click += (_, _) => Start(); _stop.Click += async (_, _) => await StopAsync(); settings.Click += (_, _) => Configure(); recordings.Click += (_, _) => OpenFolder(Path.Combine(_baseDirectory, _settings.RecordingsFolder)); logs.Click += (_, _) => OpenFolder(Path.Combine(_baseDirectory, "logs")); _timer.Tick += (_, _) => UpdateDisplay();
        FormClosing += async (_, e) => { if (_engine is null) return; e.Cancel = true; if (MessageBox.Show("Hay una grabación en curso. ¿Desea detenerla y cerrar?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) { await StopAsync(); Close(); } };
        _log.Info($"Meeting Audio Recorder 1.0.0 started; OS={Environment.OSVersion}");
    }
    private void Configure()
    {
        using var dialog = new SettingsForm(_devices, _settings); if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings = dialog.Settings; _settingsStore.Save(_settings);
    }
    private void Start()
    {
        var render = _devices.RenderDevices().FirstOrDefault(d => d.Id == _settings.RenderDeviceId); var mic = _devices.CaptureDevices().FirstOrDefault(d => d.Id == _settings.CaptureDeviceId);
        if (render is null || mic is null) { MessageBox.Show("Seleccione un dispositivo de salida y un micrófono válidos en Configuración.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        try { var folder = Path.GetFullPath(Path.Combine(_baseDirectory, _settings.RecordingsFolder)); var final = RecordingNames.Create(folder, DateTime.Now, _settings.OutputFormat == "WAV" ? ".wav" : ".mp3"); var temp = final + ".recording.wav"; _engine = new(render, mic, _log) { MicrophoneGain = _settings.MicrophoneGain, SystemGain = _settings.SystemGain }; _engine.Failed += ShowFailure; _engine.Start(temp); _file.Text = Path.GetFileName(final); _file.Tag = final; _started = DateTime.Now; _status.Text = "Grabando"; _start.Enabled = false; _stop.Enabled = true; _timer.Start(); }
        catch (Exception ex) { _log.Error("Start requested", ex); MessageBox.Show(ex.Message, "No se pudo iniciar", MessageBoxButtons.OK, MessageBoxIcon.Error); _engine?.Dispose(); _engine = null; }
    }
    private async Task StopAsync()
    {
        var engine = _engine; if (engine is null) return; _stop.Enabled = false; _status.Text = "Finalizando archivo"; _timer.Stop();
        try { var saved = await engine.StopAsync((string)_file.Tag!, _settings.OutputFormat); _file.Text = saved; _status.Text = "Grabación guardada"; }
        catch (Exception ex) { _log.Error("Stop requested", ex); _status.Text = "Error"; MessageBox.Show($"No se pudo finalizar: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { engine.Dispose(); _engine = null; _start.Enabled = true; }
    }
    private void UpdateDisplay() { if (_engine is null) return; _duration.Text = (DateTime.Now - _started).ToString(@"hh\:mm\:ss"); _micLevel.Value = Math.Min(100, (int)(_engine.MicrophonePeak * 100)); _systemLevel.Value = Math.Min(100, (int)(_engine.SystemPeak * 100)); }
    private void ShowFailure(string message) { if (IsHandleCreated) BeginInvoke(() => { _status.Text = "Error"; _log.Info(message); }); }
    private static void OpenFolder(string folder) { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true }); }
    protected override void Dispose(bool disposing) { if (disposing) { _engine?.Dispose(); _devices.Dispose(); _timer.Dispose(); } base.Dispose(disposing); }
}

public sealed class SettingsForm : Form
{
    private readonly ComboBox _render = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 390 }, _mic = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 390 }, _format = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _micGain = new() { Minimum = 0, Maximum = 150, DecimalPlaces = 0 }, _systemGain = new() { Minimum = 0, Maximum = 150, DecimalPlaces = 0 };
    public AppSettings Settings { get; private set; }
    public SettingsForm(DeviceService devices, AppSettings current)
    {
        Settings = current; Text = "Configuración"; ClientSize = new Size(510, 230); StartPosition = FormStartPosition.CenterParent; var p = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2 };
        void Add(string label, Control control) { p.Controls.Add(new Label { Text = label, AutoSize = true }, 0, p.RowCount); p.Controls.Add(control, 1, p.RowCount++); }
        _render.DataSource = devices.RenderDevices(); _render.DisplayMember = nameof(AudioDevice.Name); _render.ValueMember = nameof(AudioDevice.Id); _render.SelectedValue = current.RenderDeviceId;
        _mic.DataSource = devices.CaptureDevices(); _mic.DisplayMember = nameof(AudioDevice.Name); _mic.ValueMember = nameof(AudioDevice.Id); _mic.SelectedValue = current.CaptureDeviceId;
        _format.Items.AddRange(["MP3", "WAV"]); _format.SelectedItem = current.OutputFormat; _micGain.Value = (decimal)(current.MicrophoneGain * 100); _systemGain.Value = (decimal)(current.SystemGain * 100);
        Add("Salida (loopback)", _render); Add("Micrófono", _mic); Add("Formato", _format); Add("Ganancia micrófono (%)", _micGain); Add("Ganancia sistema (%)", _systemGain);
        var ok = new Button { Text = "Guardar", DialogResult = DialogResult.OK }; p.Controls.Add(ok, 1, p.RowCount); AcceptButton = ok; Controls.Add(p);
        FormClosing += (_, e) => { if (DialogResult != DialogResult.OK) return; if (_render.SelectedItem is not AudioDevice r || _mic.SelectedItem is not AudioDevice m) { e.Cancel = true; return; } Settings = new AppSettings { RenderDeviceId = r.Id, CaptureDeviceId = m.Id, RecordingsFolder = current.RecordingsFolder, OutputFormat = _format.SelectedItem?.ToString() ?? "MP3", MicrophoneGain = (float)_micGain.Value / 100, SystemGain = (float)_systemGain.Value / 100 }; };
    }
}
