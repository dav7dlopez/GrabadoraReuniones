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

public sealed class RecordingEngine : IDisposable
{
    public const int SampleRate = 48000;
    private readonly AudioDevice _render; private readonly AudioDevice _microphone; private readonly AppLogger _log;
    private WasapiLoopbackCapture? _loopback; private WasapiCapture? _mic;
    private BufferedWaveProvider? _loopbackBuffer; private BufferedWaveProvider? _micBuffer;
    private CancellationTokenSource? _stop; private Task? _writer; private WaveFileWriter? _wav;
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
        try { buffer.AddSamples(e.Buffer, 0, e.BytesRecorded); }
        catch (Exception ex) { _log.Error("Audio callback failure", ex); Failed?.Invoke("Error al recibir audio; se conservará lo grabado."); }
    }
    private async Task WriteLoop(CancellationToken token)
    {
        try
        {
            var mic = CreateProvider(() => _micBuffer!, _mic!.WaveFormat); var system = CreateProvider(() => _loopbackBuffer!, _loopback!.WaveFormat);
            var frames = new float[SampleRate / 50 * 2]; // fixed timeline: missing buffers become silence
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                Array.Clear(frames); var m = new float[frames.Length]; var s = new float[frames.Length];
                mic.Read(m, 0, m.Length); system.Read(s, 0, s.Length);
                MicrophonePeak = AudioMath.Peak(m); SystemPeak = AudioMath.Peak(s);
                AudioMath.Mix(m, s, frames, MicrophoneGain, SystemGain); _wav!.WriteSamples(frames, 0, frames.Length);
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
                MediaFoundationEncoder.EncodeToMp3(reader, finalPath);
                using var verification = new AudioFileReader(finalPath);
                if (new FileInfo(finalPath).Length > 1024 && verification.TotalTime > TimeSpan.Zero) result = finalPath;
            }
            catch (Exception ex) { _log.Error("MP3 encoding unavailable; retaining WAV", ex); }
        }
        if (result == _temporaryPath && !finalPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) finalPath = Path.ChangeExtension(finalPath, ".wav");
        if (result == _temporaryPath) { File.Move(_temporaryPath, finalPath, true); result = finalPath; }
        else File.Delete(_temporaryPath);
        _log.Info($"Saved: {result}"); DisposeResources(); return result;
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
