using System.Diagnostics;

namespace MeetingAudioRecorder;

public sealed class MainForm : Form
{
    private readonly string _baseDirectory; private readonly SettingsStore _settingsStore; private readonly AppLogger _log; private readonly DeviceService _devices = new(); private readonly AudioMonitor _monitor;
    private AppSettings _settings; private RecordingEngine? _engine; private bool _paused; private bool _stopping; private readonly System.Windows.Forms.Timer _timer = new() { Interval = 180 };
    private readonly Button _start = new() { Text = "Iniciar grabación", AutoSize = true }, _stop = new() { Text = "Detener", AutoSize = true, Enabled = false };
    private readonly Button _pause = new() { Text = "Pausar", AutoSize = true, Enabled = false };
    private TranscriptionForm? _transcriptionForm;
    private readonly Label _status = new() { AutoSize = true }, _duration = new() { Text = "00:00:00", AutoSize = true }, _file = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly ProgressBar _micLevel = new() { Maximum = 100, Dock = DockStyle.Fill }, _systemLevel = new() { Maximum = 100, Dock = DockStyle.Fill };
    public MainForm(string baseDirectory)
    {
        _baseDirectory = baseDirectory; _log = new(baseDirectory); _settingsStore = new(baseDirectory); _settingsStore.Warning += ShowWarning; _settings = _settingsStore.Load(); _monitor = new(_log); _monitor.Failed += ShowFailure;
        Text = "Meeting Audio Recorder 2.0.4"; MinimumSize = new Size(620, 430); Size = new Size(Math.Max(_settings.WindowWidth, 680), Math.Max(_settings.WindowHeight, 470)); StartPosition = _settings.WindowX >= 0 ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
        if (_settings.WindowX >= 0) Location = new Point(_settings.WindowX, _settings.WindowY); if (_settings.WindowMaximized) WindowState = FormWindowState.Maximized;
        AutoScaleMode = AutoScaleMode.Dpi;
        var configuration = new Button { Text = "Configuración", AutoSize = true }; var transcribe = new Button { Text = "Transcribir…", AutoSize = true }; var recordings = new LinkLabel { Text = "Abrir grabaciones", AutoSize = true }; var transcripts = new LinkLabel { Text = "Abrir transcripciones", AutoSize = true }; var logs = new LinkLabel { Text = "Abrir logs", AutoSize = true }; var openFile = new LinkLabel { Text = "Abrir archivo", AutoSize = true };
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 8 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 8; i++) root.RowStyles.Add(new RowStyle(i is 3 or 4 ? SizeType.Absolute : SizeType.AutoSize, i is 3 or 4 ? 34 : 0));
        void AddPair(int row, string label, Control value)
        {
            root.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 18, 6) }, 0, row);
            value.Dock = DockStyle.Fill; value.Margin = new Padding(0, 6, 0, 6); root.Controls.Add(value, 1, row);
        }
        var legal = new Label { Text = "Grabe únicamente conforme a las políticas de su empresa y la legislación aplicable.", AutoSize = true, ForeColor = Color.DimGray, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) }; root.Controls.Add(legal, 0, 0); root.SetColumnSpan(legal, 2);
        var micLevelRow = CreateLevelRow(_micLevel); var systemLevelRow = CreateLevelRow(_systemLevel);
        AddPair(1, "Estado", _status); AddPair(2, "Duración", _duration); AddPair(3, "Micrófono", micLevelRow); AddPair(4, "Audio de salida", systemLevelRow); AddPair(5, "Archivo", _file);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 8, 0, 2) }; buttons.Controls.AddRange([_start, _pause, _stop, transcribe, configuration]); root.Controls.Add(buttons, 0, 6); root.SetColumnSpan(buttons, 2);
        var links = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Padding = new Padding(0, 4, 0, 0) }; links.Controls.AddRange([recordings, transcripts, openFile, logs]); root.Controls.Add(links, 0, 7); root.SetColumnSpan(links, 2);
        Controls.Add(root);
        new ToolTip().SetToolTip(_start, "Comienza a mezclar micrófono y audio de salida en un archivo local."); new ToolTip().SetToolTip(configuration, "Seleccione dispositivos, carpeta, formato y ganancias."); new ToolTip().SetToolTip(_micLevel, "Nivel de entrada antes de aplicar la ganancia.");
        _pause.Click += (_, _) => TogglePause(); _start.Click += (_, _) => Start(); _stop.Click += async (_, _) => await StopAsync(); configuration.Click += (_, _) => Configure(); transcribe.Click += (_, _) => OpenTranscription(); recordings.Click += (_, _) => OpenFolder(CurrentFolder()); transcripts.Click += (_, _) => OpenFolder(TranscriptionPaths.ResolveFolder(CurrentFolder())); logs.Click += (_, _) => OpenFolder(Path.Combine(_baseDirectory, "logs")); openFile.Click += (_, _) => OpenFile(); _timer.Tick += (_, _) => UpdateDisplay();
        FormClosing += async (_, e) => { if (_engine is not null) { e.Cancel = true; if (_stopping) return; if (MessageBox.Show("Hay una grabación en curso. ¿Desea detenerla y cerrar?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) { await StopAsync(); Close(); } return; } SaveWindowSettings(); };
        _timer.Start(); StartMonitoring(); _log.Info($"Meeting Audio Recorder 2.0.4 started; OS={Environment.OSVersion}");
    }
    private static TableLayoutPanel CreateLevelRow(ProgressBar level)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty }; row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); row.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); level.Dock = DockStyle.Fill; row.Controls.Add(level, 0, 0); row.Controls.Add(new Label { Text = "preganancia", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(10, 0, 0, 0) }, 1, 0); return row;
    }
    private AudioDevice? SelectedRender() => DeviceSelection.Resolve(_devices.RenderDevices(), _settings.RenderDeviceId, _settings.RenderDeviceName, d => new(d.Id, d.Name));
    private AudioDevice? SelectedMicrophone() => DeviceSelection.Resolve(_devices.CaptureDevices(), _settings.CaptureDeviceId, _settings.CaptureDeviceName, d => new(d.Id, d.Name));
    private void StartMonitoring()
    {
        if (_engine is not null) return; var render = SelectedRender(); var mic = SelectedMicrophone();
        if (render is null || mic is null) { _monitor.Dispose(); _status.Text = "Error de dispositivo: seleccione dispositivos válidos"; return; }
        _monitor.Start(render, mic); _status.Text = "Preparado y monitorizando";
    }
    private void Configure()
    {
        _monitor.Dispose(); using var dialog = new SettingsForm(_devices, _settings, _baseDirectory); if (dialog.ShowDialog(this) == DialogResult.OK) { _settings = dialog.Settings; TrySaveSettings(); } StartMonitoring();
    }
    private void OpenTranscription()
    {
        if (_transcriptionForm is { IsDisposed: false }) { _transcriptionForm.BringToFront(); _transcriptionForm.Activate(); return; }
        _transcriptionForm = new TranscriptionForm(_baseDirectory, CurrentFolder(), _log);
        _transcriptionForm.FormClosed += (_, _) => _transcriptionForm = null;
        _transcriptionForm.Show(this); // Modeless by design: recording remains available.
    }
    private void Start()
    {
        var render = SelectedRender(); var mic = SelectedMicrophone(); if (render is null || mic is null) { MessageBox.Show("Seleccione un dispositivo de salida y un micrófono válidos en Configuración.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        try
        {
            var folder = CurrentFolder(); Directory.CreateDirectory(folder); var final = RecordingNames.Create(folder, DateTime.Now, _settings.OutputFormat == "WAV" ? ".wav" : ".mp3"); var temp = final + ".recording.wav";
            _monitor.Dispose(); _engine = new(render, mic, _log) { MicrophoneGain = _settings.MicrophoneGain, SystemGain = _settings.SystemGain }; _engine.Failed += ShowFailure; _engine.Start(temp); _file.Text = Path.GetFileName(final); _file.Tag = final; _paused = false; _pause.Text = "Pausar"; _pause.Enabled = true; _duration.Text = "00:00:00"; _status.Text = "Grabando"; _start.Enabled = false; _stop.Enabled = true;
        }
        catch (Exception ex) { _log.Error("Start requested", ex); ShowError("No se pudo iniciar la grabación", ex.Message); _engine?.Dispose(); _engine = null; StartMonitoring(); }
    }
    private void TogglePause()
    {
        if (_engine is null || _stopping) return;
        _paused = !_paused;
        _engine.SetPaused(_paused);
        _pause.Text = _paused ? "Reanudar" : "Pausar";
        _status.Text = _paused ? "Grabación en pausa" : "Grabando";
        UpdateDisplay();
    }

    private async Task StopAsync()
    {
        var engine = _engine; if (engine is null || _stopping) return; _stopping = true; _pause.Enabled = false; _stop.Enabled = false; _status.Text = "Finalizando archivo";
        try
        {
            var saved = await engine.StopAsync((string)_file.Tag!, _settings.OutputFormat); _status.Text = "Guardando";
            if (_settings.AskForNameOnStop) saved = ChooseFinalName(saved);
            _file.Text = saved; _file.Tag = saved; _status.Text = "Grabación guardada";
        }
        catch (Exception ex) { _log.Error("Stop requested", ex); _status.Text = "Error"; ShowError("No se pudo finalizar la grabación", ex.Message); }
        finally { engine.Dispose(); _engine = null; _stopping = false; _paused = false; _pause.Text = "Pausar"; _start.Enabled = true; StartMonitoring(); }
    }
    private string ChooseFinalName(string saved)
    {
        using var dialog = new SaveRecordingDialog(Path.GetDirectoryName(saved)!, Path.GetFileNameWithoutExtension(saved), Path.GetExtension(saved));
        if (dialog.ShowDialog(this) != DialogResult.OK) { _log.Info($"Name dialog cancelled; retaining recording at {saved}"); return saved; }
        var target = RecordingNames.CreateUnique(dialog.Folder, dialog.FileStem, Path.GetExtension(saved)); if (string.Equals(target, saved, StringComparison.OrdinalIgnoreCase)) return saved;
        try { File.Move(saved, target); return target; } catch (Exception ex) { _log.Error("Moving named recording", ex); ShowError("No se pudo guardar con el nuevo nombre", "La grabación original se ha conservado: " + saved); return saved; }
    }
    private void UpdateDisplay()
    {
        if (_engine is null) _monitor.Decay(); var mic = _engine?.MicrophonePeak ?? _monitor.MicrophonePeak; var system = _engine?.SystemPeak ?? _monitor.SystemPeak; _micLevel.Value = Math.Min(100, (int)(mic * 100)); _systemLevel.Value = Math.Min(100, (int)(system * 100)); if (_engine is not null) _duration.Text = _engine.RecordedDuration.ToString(@"hh\:mm\:ss");
    }
    private string CurrentFolder() => RecordingNames.ResolveFolder(_baseDirectory, _settings.RecordingsFolder);
    private void OpenFile() { if (_file.Tag is string path && File.Exists(path)) Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
    private static void OpenFolder(string folder) { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true }); }
    private void TrySaveSettings() { try { _settingsStore.Save(_settings); } catch (Exception ex) { _log.Error("Saving settings", ex); ShowError("No se pudo guardar la configuración", ex.Message); } }
    private void SaveWindowSettings() { if (WindowState == FormWindowState.Normal) { _settings.WindowX = Location.X; _settings.WindowY = Location.Y; _settings.WindowWidth = Width; _settings.WindowHeight = Height; } _settings.WindowMaximized = WindowState == FormWindowState.Maximized; TrySaveSettings(); }
    private void ShowWarning(string message) { if (IsHandleCreated) BeginInvoke(() => { _log.Info(message); _status.Text = "Advertencia: " + message; }); }
    private void ShowFailure(string message) { if (IsHandleCreated) BeginInvoke(() => { _status.Text = "Error de dispositivo"; _log.Info(message); }); }
    private void ShowError(string title, string message) => MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    protected override void Dispose(bool disposing) { if (disposing) { _engine?.Dispose(); _monitor.Dispose(); _devices.Dispose(); _timer.Dispose(); } base.Dispose(disposing); }
}

public sealed class SettingsForm : Form
{
    private readonly ComboBox _render = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill }, _mic = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill }, _format = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox _folder = new() { Dock = DockStyle.Fill }; private readonly NumericUpDown _micGain = new() { Minimum = 0, Maximum = 150 }, _systemGain = new() { Minimum = 0, Maximum = 150 }; private readonly CheckBox _ask = new() { Text = "Preguntar nombre y ubicación al detener", AutoSize = true };
    public AppSettings Settings { get; private set; }
    public SettingsForm(DeviceService devices, AppSettings current, string baseDirectory)
    {
        Settings = current; Text = "Configuración"; MinimumSize = new Size(620, 410); Size = new Size(760, 470); StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi;
        var p = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18), ColumnCount = 2, RowCount = 8 }; p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); for (var i = 0; i < 8; i++) p.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void Add(int row, string label, Control control) { p.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 18, 7) }, 0, row); control.Dock = DockStyle.Fill; control.Margin = new Padding(0, 7, 0, 7); p.Controls.Add(control, 1, row); }
        var renders = devices.RenderDevices(); var microphones = devices.CaptureDevices(); _render.DataSource = renders; _render.DisplayMember = nameof(AudioDevice.Name); _mic.DataSource = microphones; _mic.DisplayMember = nameof(AudioDevice.Name);
        _render.SelectedItem = DeviceSelection.Resolve(renders, current.RenderDeviceId, current.RenderDeviceName, d => new(d.Id, d.Name)); _mic.SelectedItem = DeviceSelection.Resolve(microphones, current.CaptureDeviceId, current.CaptureDeviceName, d => new(d.Id, d.Name));
        _format.Items.AddRange(["MP3", "WAV"]); _format.SelectedItem = current.OutputFormat; _micGain.Value = (decimal)(current.MicrophoneGain * 100); _systemGain.Value = (decimal)(current.SystemGain * 100); _folder.Text = current.RecordingsFolder; _ask.Checked = current.AskForNameOnStop;
        var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 }; folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); var browse = new Button { Text = "Examinar…", AutoSize = true }; var reset = new Button { Text = "Restablecer", AutoSize = true }; folderRow.Controls.Add(_folder, 0, 0); folderRow.Controls.Add(browse, 1, 0); folderRow.Controls.Add(reset, 2, 0);
        browse.Click += (_, _) => { using var picker = new FolderBrowserDialog { Description = "Elija la carpeta de grabaciones", InitialDirectory = RecordingNames.ResolveFolder(baseDirectory, _folder.Text) }; if (picker.ShowDialog(this) == DialogResult.OK) _folder.Text = picker.SelectedPath; }; reset.Click += (_, _) => _folder.Text = "Recordings";
        Add(0, "Salida (loopback)", _render); Add(1, "Micrófono", _mic); Add(2, "Formato", _format); Add(3, "Carpeta de destino", folderRow); Add(4, "Ganancia micrófono (%)", _micGain); Add(5, "Ganancia sistema (%)", _systemGain);
        p.Controls.Add(_ask, 0, 6); p.SetColumnSpan(_ask, 2); _ask.Margin = new Padding(0, 10, 0, 4);
        var ok = new Button { Text = "Guardar", DialogResult = DialogResult.OK, AutoSize = true }; var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) }; buttons.Controls.Add(ok); p.Controls.Add(buttons, 0, 7); p.SetColumnSpan(buttons, 2); AcceptButton = ok;
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true }; scroll.Controls.Add(p); Controls.Add(scroll);
        FormClosing += (_, e) => { if (DialogResult != DialogResult.OK) return; if (_render.SelectedItem is not AudioDevice r || _mic.SelectedItem is not AudioDevice m || string.IsNullOrWhiteSpace(_folder.Text)) { e.Cancel = true; MessageBox.Show("Seleccione ambos dispositivos y una carpeta válida.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; } try { Directory.CreateDirectory(RecordingNames.ResolveFolder(baseDirectory, _folder.Text)); } catch (Exception ex) { e.Cancel = true; MessageBox.Show("No se puede crear la carpeta seleccionada: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return; } Settings = new AppSettings { RenderDeviceId = r.Id, RenderDeviceName = r.Name, CaptureDeviceId = m.Id, CaptureDeviceName = m.Name, RecordingsFolder = _folder.Text.Trim(), OutputFormat = _format.SelectedItem?.ToString() ?? "MP3", MicrophoneGain = (float)_micGain.Value / 100, SystemGain = (float)_systemGain.Value / 100, AskForNameOnStop = _ask.Checked, WindowX = current.WindowX, WindowY = current.WindowY, WindowWidth = current.WindowWidth, WindowHeight = current.WindowHeight, WindowMaximized = current.WindowMaximized }; };
    }
}

public sealed class SaveRecordingDialog : Form
{
    private readonly TextBox _folder = new() { Dock = DockStyle.Fill }; private readonly TextBox _name = new() { Dock = DockStyle.Fill };
    public string Folder => _folder.Text.Trim(); public string FileStem => RecordingNames.SanitizeStem(_name.Text);
    public SaveRecordingDialog(string folder, string suggestedName, string extension)
    {
        Text = "Guardar grabación"; MinimumSize = new Size(620, 240); Size = new Size(700, 270); StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi; var p = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 4 }; p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); for (var i = 0; i < 4; i++) p.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _folder.Text = folder; _name.Text = suggestedName; var browse = new Button { Text = "Examinar…", AutoSize = true }; browse.Click += (_, _) => { using var picker = new FolderBrowserDialog { Description = "Elija la carpeta de destino", InitialDirectory = _folder.Text }; if (picker.ShowDialog(this) == DialogResult.OK) _folder.Text = picker.SelectedPath; };
        void Add(int row, string text, Control control) { p.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 18, 7) }, 0, row); control.Dock = DockStyle.Fill; control.Margin = new Padding(0, 7, 0, 7); p.Controls.Add(control, 1, row); }
        var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 }; folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); folderRow.Controls.Add(_folder, 0, 0); folderRow.Controls.Add(browse, 1, 0); Add(0, "Carpeta", folderRow); Add(1, "Nombre", _name); Add(2, "Extensión", new Label { Text = extension, AutoSize = true }); var ok = new Button { Text = "Guardar", DialogResult = DialogResult.OK, AutoSize = true }; var cancel = new Button { Text = "Conservar actual", DialogResult = DialogResult.Cancel, AutoSize = true }; var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) }; actions.Controls.AddRange([cancel, ok]); p.Controls.Add(actions, 0, 3); p.SetColumnSpan(actions, 2); AcceptButton = ok; CancelButton = cancel; Controls.Add(p);
        FormClosing += (_, e) => { if (DialogResult != DialogResult.OK) return; if (string.IsNullOrWhiteSpace(_name.Text) || string.IsNullOrWhiteSpace(_folder.Text)) { e.Cancel = true; MessageBox.Show("Indique un nombre y una carpeta.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; } try { Directory.CreateDirectory(Folder); } catch (Exception ex) { e.Cancel = true; MessageBox.Show("No se puede usar esa carpeta: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); } };
    }
}
