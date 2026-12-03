using MeetingTranslator.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MeetingTranslator.Audio;

public sealed record AudioDevice(string Id, string Name);

public sealed class AudioMonitor : IDisposable
{
    private readonly MMDeviceEnumerator devices = new();
    private CaptureSession? capture;
    private WasapiOut? playback;
    private MMDevice? renderDevice;

    public event Action<double>? LevelChanged;
    public event Action<string>? CaptureFailed;
    public event Action<string>? PlaybackFailed;

    public bool IsCapturing => capture is not null;
    public bool IsMonitoring => playback is not null;
    public bool HasCaptionSource => capture?.CaptionSource is not null;

    public IReadOnlyList<AudioDevice> ListInputs() => ListDevices(DataFlow.Capture);
    public IReadOnlyList<AudioDevice> ListOutputs() => ListDevices(DataFlow.Render);

    private AudioDevice[] ListDevices(DataFlow flow) =>
        devices.EnumerateAudioEndPoints(flow, DeviceState.Active)
            .Select(device =>
            {
                using (device)
                    return new AudioDevice(device.ID, device.FriendlyName);
            })
            .ToArray();

    public void StartPassthrough(AudioDevice input, AudioDevice output)
    {
        if (playback is not null)
            return;

        try
        {
            var session = EnsureCapture(input);
            renderDevice = devices.GetDevice(output.Id);
            playback = new WasapiOut(renderDevice, AudioClientShareMode.Shared, true, 30);
            var buffer = new BufferedWaveProvider(session.Format)
            {
                BufferDuration = TimeSpan.FromMilliseconds(120),
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };
            playback.PlaybackStopped += PlaybackStopped;
            playback.Init(buffer);
            session.Output = buffer;
            playback.Play();
        }
        catch
        {
            StopPassthrough();
            throw;
        }
    }

    public void StopPassthrough()
    {
        if (capture is not null)
            capture.Output = null;
        if (playback is { } player)
        {
            playback = null;
            player.PlaybackStopped -= PlaybackStopped;
            player.Dispose();
        }
        renderDevice?.Dispose();
        renderDevice = null;
        StopUnusedCapture();
    }

    public IPcmSource StartCaptionSource(AudioDevice input)
    {
        var session = EnsureCapture(input);
        return session.CaptionSource ??= new MicrophonePcmSource(session.Format);
    }

    public void StopCaptionSource()
    {
        if (capture is { } session)
        {
            var source = session.CaptionSource;
            session.CaptionSource = null;
            source?.Complete();
        }
        StopUnusedCapture();
    }

    private CaptureSession EnsureCapture(AudioDevice input)
    {
        if (capture is not null)
            return capture;

        var device = devices.GetDevice(input.Id);
        CaptureSession? session = null;
        try
        {
            session = new CaptureSession(device, value => LevelChanged?.Invoke(value), RecordingStopped);
            session.Start();
            capture = session;
            return session;
        }
        catch
        {
            if (session is null)
                device.Dispose();
            else
                session.Dispose();
            throw;
        }
    }

    private void StopUnusedCapture()
    {
        if (capture is { CaptionSource: null } session && playback is null)
        {
            capture = null;
            session.Dispose();
            LevelChanged?.Invoke(double.NegativeInfinity);
        }
    }

    private void RecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (capture is not { } session || !ReferenceEquals(session.Recorder, sender))
            return;
        StopCaptionSource();
        StopPassthrough();
        CaptureFailed?.Invoke($"マイク入力が停止しました。{e.Exception?.Message}");
    }

    private void PlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (!ReferenceEquals(playback, sender))
            return;
        StopPassthrough();
        PlaybackFailed?.Invoke($"素通し再生が停止しました。{e.Exception?.Message}");
    }

    public void Dispose()
    {
        StopCaptionSource();
        StopPassthrough();
        devices.Dispose();
    }

    private sealed class CaptureSession : IDisposable
    {
        private readonly MMDevice device;
        private readonly PcmAudio meter;
        private readonly Action<double> onLevel;
        private readonly EventHandler<StoppedEventArgs> onStop;

        public CaptureSession(MMDevice device, Action<double> onLevel, EventHandler<StoppedEventArgs> onStop)
        {
            this.device = device;
            this.onLevel = onLevel;
            this.onStop = onStop;
            Recorder = new WasapiCapture(device, true, 20);
            try
            {
                meter = new PcmAudio(Recorder.WaveFormat);
                Recorder.DataAvailable += ForwardAudio;
                Recorder.RecordingStopped += onStop;
            }
            catch
            {
                Recorder.Dispose();
                throw;
            }
        }

        public WasapiCapture Recorder { get; }
        public WaveFormat Format => Recorder.WaveFormat;
        public volatile BufferedWaveProvider? Output;
        public volatile MicrophonePcmSource? CaptionSource;

        public void Start() => Recorder.StartRecording();

        private void ForwardAudio(object? sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded == 0)
                return;

            Output?.AddSamples(e.Buffer, 0, e.BytesRecorded);
            // WASAPI owns the callback buffer and can reuse it immediately after this method returns.
            CaptionSource?.Enqueue(e.Buffer.AsSpan(0, e.BytesRecorded));
            onLevel(meter.MeasureDbfs(e.Buffer.AsSpan(0, e.BytesRecorded)));
        }

        public void Dispose()
        {
            Recorder.DataAvailable -= ForwardAudio;
            Recorder.RecordingStopped -= onStop;
            Recorder.Dispose();
            device.Dispose();
        }
    }
}
