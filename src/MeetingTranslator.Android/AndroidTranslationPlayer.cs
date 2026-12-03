using System.Threading.Channels;
using Android.Media;
using MeetingTranslator.Core;

namespace MeetingTranslator.Android;

internal sealed class AndroidTranslationPlayer : IAsyncDisposable
{
    private readonly AudioTrack track;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task playback;
    private readonly Channel<byte[]> audio = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = true
    });

    public AndroidTranslationPlayer(Action<Exception> onFailure)
    {
        int minimum = AudioTrack.GetMinBufferSize(LiveProtocol.OutputSampleRate, ChannelOut.Mono, Encoding.Pcm16bit);
        if (minimum <= 0)
            throw new IOException($"訳音声のバッファサイズを取得できませんでした（{minimum}）。");

        // Bluetooth イヤホンを含む既定のメディア出力へ、通話用の HFP を起動せずに流す。
        using var attributesBuilder = new AudioAttributes.Builder();
        using var attributes = attributesBuilder.SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Speech)!.Build()!;
        using var formatBuilder = new AudioFormat.Builder();
        using var format = formatBuilder.SetSampleRate(LiveProtocol.OutputSampleRate)!
            .SetEncoding(Encoding.Pcm16bit)!.SetChannelMask(ChannelOut.Mono)!.Build()!;
        using var trackBuilder = new AudioTrack.Builder();
        track = trackBuilder.SetAudioAttributes(attributes).SetAudioFormat(format)
            .SetTransferMode(AudioTrackMode.Stream).SetBufferSizeInBytes(minimum).Build();
        try
        {
            track.Play();
        }
        catch
        {
            track.Release();
            track.Dispose();
            stopping.Dispose();
            throw;
        }
        playback = Task.Run(() => PlayAsync(onFailure, stopping.Token));
    }

    public void Enqueue(byte[] chunk) => audio.Writer.TryWrite(chunk);

    private async Task PlayAsync(Action<Exception> onFailure, CancellationToken token)
    {
        try
        {
            await foreach (var chunk in audio.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                for (int offset = 0; offset < chunk.Length;)
                {
                    token.ThrowIfCancellationRequested();
                    // 出力バッファが空くのを待つ間も停止要求を受け取れるようにする。
                    int count = track.Write(chunk, offset, chunk.Length - offset, WriteMode.NonBlocking);
                    if (count < 0)
                        throw new IOException($"訳音声を再生できませんでした（{count}）。");
                    if (count == 0)
                        await Task.Delay(10, token).ConfigureAwait(false);
                    else
                        offset += count;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            onFailure(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await playback.ConfigureAwait(false);
            track.Pause();
            track.Flush();
        }
        finally
        {
            track.Release();
            track.Dispose();
            stopping.Dispose();
        }
    }
}
