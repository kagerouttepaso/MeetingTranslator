using MeetingTranslator.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MeetingTranslator.Audio;

// Start, Stop and AddSamples are called on the UI thread.
public sealed class TranslationPlayer : IDisposable
{
    private WasapiOut? playback;
    private MMDevice? renderDevice;
    private BufferedWaveProvider? buffer;

    public bool IsPlaying => playback is not null;
    public event Action<Exception?>? PlaybackStopped;

    public void Start(AudioDevice output)
    {
        if (IsPlaying)
            return;

        try
        {
            using var devices = new MMDeviceEnumerator();
            renderDevice = devices.GetDevice(output.Id);
            playback = new WasapiOut(renderDevice, AudioClientShareMode.Shared, true, 100);
            buffer = new BufferedWaveProvider(new WaveFormat(LiveProtocol.OutputSampleRate, 16, 1))
            {
                BufferDuration = TimeSpan.FromSeconds(30),
                ReadFully = true
            };
            playback.PlaybackStopped += OnPlaybackStopped;
            playback.Init(buffer);
            playback.Play();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void AddSamples(byte[] pcm) => buffer?.AddSamples(pcm, 0, pcm.Length);

    public void Stop()
    {
        buffer = null;
        if (playback is { } player)
        {
            playback = null;
            player.PlaybackStopped -= OnPlaybackStopped;
            player.Dispose();
        }

        renderDevice?.Dispose();
        renderDevice = null;
    }

    public void Dispose() => Stop();

    private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
    {
        // WasapiOut dispatches PlaybackStopped to the context captured by its constructor.
        if (!ReferenceEquals(playback, sender))
            return;

        Stop();
        PlaybackStopped?.Invoke(args.Exception);
    }
}
