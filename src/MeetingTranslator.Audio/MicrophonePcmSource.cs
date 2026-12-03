using System.Threading.Channels;
using MeetingTranslator.Core;
using NAudio.Wave;

namespace MeetingTranslator.Audio;

internal sealed class MicrophonePcmSource(WaveFormat format) : IPcmSource
{
    // Keep only a fraction of a second of microphone audio when the network stalls.
    private readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(12)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleWriter = true,
        SingleReader = true,
        AllowSynchronousContinuations = false
    });

    public void Enqueue(ReadOnlySpan<byte> data) => queue.Writer.TryWrite(data.ToArray());

    public void Complete() => queue.Writer.TryComplete();

    public IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(CancellationToken cancellationToken) =>
        PcmChunks.ConvertAsync(queue.Reader.ReadAllAsync(cancellationToken), new PcmAudio(format), cancellationToken);
}
