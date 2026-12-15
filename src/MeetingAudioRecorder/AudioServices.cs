using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MeetingAudioRecorder;

public sealed record AudioDevice(string Id, string Name, MMDevice Device);

public sealed class DeviceService : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    public IReadOnlyList<AudioDevice> RenderDevices() => List(DataFlow.Render);
    public IReadOnlyList<AudioDevice> CaptureDevices() => List(DataFlow.Capture);
    private IReadOnlyList<AudioDevice> List(DataFlow flow) => _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active)
        .Select(d => new AudioDevice(d.ID, d.FriendlyName, d)).ToList();
    public void Dispose() => _enumerator.Dispose();
}

/// <summary>Low-cost, disk-free preflight metering. It owns its captures and is stopped before recording begins.</summary>
public sealed class AudioMonitor : IDisposable
{
    private WasapiLoopbackCapture? _loopback; private WasapiCapture? _microphone; private readonly AppLogger _log;
    public float MicrophonePeak { get; private set; } public float SystemPeak { get; private set; }
    public event Action<string>? Failed;
    public AudioMonitor(AppLogger log) => _log = log;
    public void Start(AudioDevice render, AudioDevice microphone)
    {
        Dispose();
        try
        {
            var loopback = _loopback = new WasapiLoopbackCapture(render.Device); var mic = _microphone = new WasapiCapture(microphone.Device);
            loopback.DataAvailable += (_, e) => SystemPeak = Math.Max(SystemPeak * .82f, RawPeak(loopback.WaveFormat, e.Buffer, e.BytesRecorded));
            mic.DataAvailable += (_, e) => MicrophonePeak = Math.Max(MicrophonePeak * .82f, RawPeak(mic.WaveFormat, e.Buffer, e.BytesRecorded));
            loopback.RecordingStopped += (_, e) => Stopped("salida", e.Exception); mic.RecordingStopped += (_, e) => Stopped("micrófono", e.Exception);
            loopback.StartRecording(); mic.StartRecording(); _log.Info($"Preflight monitoring started: render={render.Name}; microphone={microphone.Name}");
        }
        catch (Exception ex) { _log.Error("Unable to start preflight monitoring", ex); Dispose(); Failed?.Invoke("No se pudo monitorizar los dispositivos seleccionados."); }
    }
    private void Stopped(string source, Exception? error) { if (error is not null) { _log.Error($"Monitor {source} stopped", error); Failed?.Invoke($"La monitorización de {source} se ha detenido."); } }
    public void Decay() { MicrophonePeak *= .72f; SystemPeak *= .72f; }
    private static float RawPeak(WaveFormat format, byte[] bytes, int count)
    {
        var peak = 0f;
        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32) for (var i = 0; i + 3 < count; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToSingle(bytes, i)));
        else if (format.BitsPerSample == 16) for (var i = 0; i + 1 < count; i += 2) peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(bytes, i) / 32768f));
        else if (format.BitsPerSample == 32) for (var i = 0; i + 3 < count; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToInt32(bytes, i) / 2147483648f));
        return peak;
    }
    public void Dispose() { try { _loopback?.StopRecording(); _microphone?.StopRecording(); } catch (Exception ex) { _log.Error("Stopping monitor", ex); } _loopback?.Dispose(); _microphone?.Dispose(); _loopback = null; _microphone = null; MicrophonePeak = 0; SystemPeak = 0; }
}

public sealed class RecordingEngine : IDisposable
{
    public const int SampleRate = 48000;
    private readonly AudioDevice _render; private readonly AudioDevice _microphone; private readonly AppLogger _log;
    private WasapiLoopbackCapture? _loopback; private WasapiCapture? _mic;
    private BufferedWaveProvider? _loopbackBuffer; private BufferedWaveProvider? _micBuffer;
    private CancellationTokenSource? _stop; private Task? _writer; private WaveFileWriter? _wav;
    private readonly object _audioGate = new();
    private bool _paused;
    private int _captureEpoch;
    private long _writtenFrames;
    public TimeSpan RecordedDuration => TimeSpan.FromSeconds(Interlocked.Read(ref _writtenFrames) / (double)SampleRate);

    public void SetPaused(bool paused)
    {
        lock (_audioGate)
        {
            if (_paused == paused) return;
            _paused = paused;
            _captureEpoch++;
            _micBuffer?.ClearBuffer();
            _loopbackBuffer?.ClearBuffer();
            MicrophonePeak = SystemPeak = 0;
        }
    }

    private string? _temporaryPath; private bool _disposed;
    public float MicrophoneGain { get; set; } = .8f; public float SystemGain { get; set; } = .8f;
    public float MicrophonePeak { get; private set; } public float SystemPeak { get; private set; }
    public event Action<string>? Failed;
    public RecordingEngine(AudioDevice render, AudioDevice microphone, AppLogger log) { _render = render; _microphone = microphone; _log = log; }

    public void Start(string temporaryPath)
    {
        ThrowIfDisposed(); _temporaryPath = temporaryPath;
        try
        {
            var loopback = _loopback = new WasapiLoopbackCapture(_render.Device);
            var mic = _mic = new WasapiCapture(_microphone.Device);
            var loopbackBuffer = _loopbackBuffer = NewBuffer(loopback.WaveFormat); var micBuffer = _micBuffer = NewBuffer(mic.WaveFormat);
            loopback.DataAvailable += (_, e) => Add(loopbackBuffer, e);
            mic.DataAvailable += (_, e) => Add(micBuffer, e);
            loopback.RecordingStopped += (_, e) => CaptureStopped("loopback", e.Exception);
            mic.RecordingStopped += (_, e) => CaptureStopped("microphone", e.Exception);
            _wav = new WaveFileWriter(temporaryPath, WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2));
            _stop = new CancellationTokenSource(); _writer = Task.Run(() => WriteLoop(_stop.Token));
            // Both captures are started consecutively before the writer's first 10 ms tick.
            loopback.StartRecording(); mic.StartRecording();
            _log.Info($"Started: render={_render.Name}; microphone={_microphone.Name}; loopback={loopback.WaveFormat}; mic={mic.WaveFormat}");
        }
        catch (Exception ex) { _log.Error("Unable to start recording", ex); StopCaptures(); DisposeResources(); throw; }
    }
    private static BufferedWaveProvider NewBuffer(WaveFormat format) => new(format) { BufferDuration = TimeSpan.FromSeconds(4), DiscardOnBufferOverflow = true, ReadFully = false };
    private void Add(BufferedWaveProvider buffer, WaveInEventArgs e)
    {
        try { lock (_audioGate) { if (!_paused) buffer.AddSamples(e.Buffer, 0, e.BytesRecorded); } }
        catch (Exception ex) { _log.Error("Audio callback failure", ex); Failed?.Invoke("Error al recibir audio; se conservará lo grabado."); }
    }
    private async Task WriteLoop(CancellationToken token)
    {
        try
        {
            ISampleProvider? mic = null, system = null;
            var epoch = -1;
            var frames = new float[SampleRate / 50 * 2]; // fixed timeline: missing buffers become silence
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                lock (_audioGate)
                {
                    if (_paused) continue;
                    if (epoch != _captureEpoch)
                    {
                        mic = CreateProvider(() => _micBuffer!, _mic!.WaveFormat);
                        system = CreateProvider(() => _loopbackBuffer!, _loopback!.WaveFormat);
                        epoch = _captureEpoch;
                    }
                    Array.Clear(frames); var m = new float[frames.Length]; var s = new float[frames.Length];
                    mic!.Read(m, 0, m.Length); system!.Read(s, 0, s.Length);
                    MicrophonePeak = AudioMath.Peak(m); SystemPeak = AudioMath.Peak(s);
                    AudioMath.Mix(m, s, frames, MicrophoneGain, SystemGain); _wav!.WriteSamples(frames, 0, frames.Length);
                    Interlocked.Add(ref _writtenFrames, frames.Length / 2);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.Error("Writer failure", ex); Failed?.Invoke("Error al escribir el archivo. Se intentará conservar el WAV temporal."); }
    }
    private static ISampleProvider CreateProvider(Func<BufferedWaveProvider> getBuffer, WaveFormat format)
    {
        ISampleProvider provider = new WaveToSampleProvider(getBuffer());
        if (format.SampleRate != SampleRate) provider = new WdlResamplingSampleProvider(provider, SampleRate);
        return provider.WaveFormat.Channels == 1 ? new MonoToStereoSampleProvider(provider) : provider.WaveFormat.Channels == 2 ? provider : new StereoToMonoSampleProvider(provider).ToStereo();
    }
    public async Task<string> StopAsync(string finalPath, string outputFormat)
    {
        StopCaptures();
        // Allow callbacks already queued by WASAPI to reach their independent buffers.
        await Task.Delay(80).ConfigureAwait(false);
        if (_stop is not null) { _stop.Cancel(); }
        if (_writer is not null) await _writer.ConfigureAwait(false);
        _wav?.Dispose(); _wav = null;
        if (_temporaryPath is null || !File.Exists(_temporaryPath)) throw new IOException("No se pudo crear el WAV temporal.");
        string result = _temporaryPath;
        if (outputFormat.Equals("MP3", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var reader = new WaveFileReader(_temporaryPath);
                // The internal WAV remains stereo for the capture/mix pipeline. Meetings are
                // voice-first, so the final MP3 is downmixed once and encoded at a conservative
                // 96 kbps rather than encoding the same speech information twice in stereo.
                var samples = new WaveToSampleProvider(reader);
                var mono = new StereoToMonoSampleProvider(samples) { LeftVolume = .5f, RightVolume = .5f };
                var pcmMono = new SampleToWaveProvider16(mono);
                MediaFoundationEncoder.EncodeToMp3(pcmMono, finalPath, Mp3SpeechProfile.Bitrate);
                using var verification = new AudioFileReader(finalPath);
                if (new FileInfo(finalPath).Length > 1024 && verification.TotalTime > TimeSpan.Zero) result = finalPath;
            }
            catch (Exception ex) { _log.Error("MP3 encoding unavailable; retaining WAV", ex); }
        }
        if (result == _temporaryPath && !finalPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) finalPath = Path.ChangeExtension(finalPath, ".wav");
        if (result == _temporaryPath) { File.Move(_temporaryPath, finalPath, true); result = finalPath; }
        else File.Delete(_temporaryPath);
        _log.Info($"Saved: {result}; MP3 profile={(outputFormat.Equals("MP3", StringComparison.OrdinalIgnoreCase) ? Mp3SpeechProfile.Description : "WAV")}"); DisposeResources(); return result;
    }
    private void StopCaptures() { try { _loopback?.StopRecording(); } catch (Exception ex) { _log.Error("Stopping loopback", ex); } try { _mic?.StopRecording(); } catch (Exception ex) { _log.Error("Stopping microphone", ex); } }
    private void CaptureStopped(string source, Exception? error) { if (error is not null) { _log.Error($"{source} stopped", error); Failed?.Invoke($"El dispositivo de {source} se ha detenido. Finalice para conservar el audio."); } }
    private void DisposeResources() { _loopback?.Dispose(); _mic?.Dispose(); _stop?.Dispose(); _loopback = null; _mic = null; _stop = null; }
    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(RecordingEngine)); }
    public void Dispose() { if (_disposed) return; _disposed = true; StopCaptures(); _wav?.Dispose(); DisposeResources(); }
}

internal static class SampleProviderExtensions
{
    public static ISampleProvider ToStereo(this ISampleProvider source) => new MonoToStereoSampleProvider(source);
}
