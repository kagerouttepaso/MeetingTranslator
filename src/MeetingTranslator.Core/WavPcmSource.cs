using System.Diagnostics;
using System.Runtime.CompilerServices;
using NAudio.Wave;

namespace MeetingTranslator.Core;

public sealed class WavPcmSource(string path) : IPcmSource
{
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new WaveFileReader(path);
        var converter = new PcmAudio(reader.WaveFormat);
        var elapsed = Stopwatch.StartNew();
        long sent = 0;
        await foreach (var chunk in PcmChunks.ConvertAsync(ReadWave(reader, cancellationToken), converter, cancellationToken)
            .ConfigureAwait(false))
        {
            await WaitForAudioTime().ConfigureAwait(false);
            sent += chunk.Length;
            yield return chunk;
        }

        await WaitForAudioTime().ConfigureAwait(false);

        async Task WaitForAudioTime()
        {
            var delay = TimeSpan.FromSeconds((double)sent / PcmAudio.BytesPerSecond) - elapsed.Elapsed;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async IAsyncEnumerable<byte[]> ReadWave(
        WaveFileReader reader, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Max(1, reader.WaveFormat.SampleRate / 10) * reader.BlockAlign];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = await reader.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            if (count == 0)
                yield break;
            yield return count == buffer.Length ? buffer : buffer[..count];
        }
    }
}
