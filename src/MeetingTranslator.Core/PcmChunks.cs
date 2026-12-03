using System.Runtime.CompilerServices;

namespace MeetingTranslator.Core;

public static class PcmChunks
{
    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> ConvertAsync(
        IAsyncEnumerable<byte[]> input, PcmAudio converter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pending = new byte[PcmAudio.ChunkSize];
        int used = 0;

        await foreach (var buffer in input.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            foreach (var chunk in Pack(converter.Convert(buffer)))
                yield return chunk;
        }

        foreach (var chunk in Pack(converter.Finish()))
            yield return chunk;

        if (used > 0)
            yield return pending.AsMemory(0, used);

        IEnumerable<ReadOnlyMemory<byte>> Pack(byte[] bytes)
        {
            for (int offset = 0; offset < bytes.Length;)
            {
                int count = Math.Min(bytes.Length - offset, pending.Length - used);
                bytes.AsSpan(offset, count).CopyTo(pending.AsSpan(used));
                used += count;
                offset += count;
                if (used == pending.Length)
                {
                    yield return pending;
                    pending = new byte[PcmAudio.ChunkSize];
                    used = 0;
                }
            }
        }
    }
}
