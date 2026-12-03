using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace MeetingTranslator.Core;

// 1本の録音を読み、同じチャンクを複数の読み手へ渡す（相互通訳で2セッションへ同じ音を送る）。
// 読み手が遅れても録音は止めず、各読み手の古いチャンクから捨てる。
public sealed class PcmSplitter : IAsyncDisposable
{
    private const int Capacity = 10 * PcmAudio.BytesPerSecond / PcmAudio.ChunkSize;
    private readonly CancellationTokenSource stopping = new();
    private readonly Channel<ReadOnlyMemory<byte>>[] channels;
    private readonly Task pump;

    public PcmSplitter(IPcmSource source, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        channels = [.. Enumerable.Range(0, count).Select(_ => Channel.CreateBounded<ReadOnlyMemory<byte>>(
            new BoundedChannelOptions(Capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            }))];
        Outputs = [.. channels.Select(channel => new Output(channel.Reader))];
        pump = Task.Run(() => PumpAsync(source, stopping.Token));
    }

    public IReadOnlyList<IPcmSource> Outputs { get; }

    private async Task PumpAsync(IPcmSource source, CancellationToken token)
    {
        Exception? error = null;
        try
        {
            await foreach (var chunk in source.ReadAsync(token).ConfigureAwait(false))
            {
                foreach (var channel in channels)
                    channel.Writer.TryWrite(chunk);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            error = ex;
        }

        foreach (var channel in channels)
            channel.Writer.TryComplete(error);
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stopping.Dispose();
    }

    private sealed class Output(ChannelReader<ReadOnlyMemory<byte>> reader) : IPcmSource
    {
        public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var chunk in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return chunk;
        }
    }
}
