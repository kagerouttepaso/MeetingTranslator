using System.Buffers.Binary;
using NAudio.Dsp;
using NAudio.Wave;

namespace MeetingTranslator.Core;

public interface IPcmSource
{
    IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(CancellationToken cancellationToken);
}

public sealed class PcmAudio
{
    public const int SampleRate = 16000;
    public const int BytesPerSecond = SampleRate * sizeof(short);
    public const int ChunkSize = BytesPerSecond / 10;

    private readonly WaveFormat format;
    private readonly WdlResampler? resampler;
    private long inputFrames;
    private long outputSamples;

    public PcmAudio(WaveFormat inputFormat)
    {
        format = inputFormat is WaveFormatExtensible extensible
            ? extensible.ToStandardWaveFormat() : inputFormat;
        if (format.BlockAlign != format.Channels * (format.BitsPerSample / 8) ||
            format.Encoding switch
            {
                WaveFormatEncoding.Pcm => format.BitsPerSample is not (8 or 16 or 24 or 32),
                WaveFormatEncoding.IeeeFloat => format.BitsPerSample is not (32 or 64),
                _ => true
            })
            throw new NotSupportedException("PCM または IEEE float 形式の音声が必要です。");

        if (format.SampleRate != SampleRate)
        {
            resampler = new WdlResampler();
            resampler.SetMode(true, 2, false);
            resampler.SetRates(format.SampleRate, SampleRate);
            resampler.SetFeedMode(true);
        }
    }

    public byte[] Convert(ReadOnlySpan<byte> audio)
    {
        int frames = audio.Length / format.BlockAlign;
        inputFrames += frames;
        float[] mono;
        int offset;
        if (resampler is null)
        {
            mono = new float[frames];
            offset = 0;
        }
        else
        {
            resampler.ResamplePrepare(frames, 1, out mono, out offset);
        }

        int sampleSize = format.BitsPerSample / 8;
        for (int i = 0; i < frames; i++)
        {
            double sum = 0;
            for (int channel = 0; channel < format.Channels; channel++)
                sum += ReadSample(audio[(i * format.BlockAlign + channel * sampleSize)..]);
            mono[offset + i] = (float)(sum / format.Channels);
        }

        return resampler is null ? Encode(mono) : Resample(frames);
    }

    public byte[] Finish()
    {
        if (resampler is null || SampleCountRemaining() == 0)
            return [];

        // WDL's linear interpolation needs a sample beyond the end of the input.
        int padding = (int)Math.Ceiling((double)format.SampleRate / SampleRate) + 2;
        resampler.ResamplePrepare(padding, 1, out float[] buffer, out int offset);
        buffer.AsSpan(offset, padding).Clear();
        return Resample(padding);
    }

    public double MeasureDbfs(ReadOnlySpan<byte> audio)
    {
        int sampleSize = format.BitsPerSample / 8;
        int count = audio.Length / sampleSize;
        double squares = 0;
        for (int i = 0; i < count; i++)
        {
            double sample = ReadSample(audio[(i * sampleSize)..]);
            squares += sample * sample;
        }

        return count == 0 || squares == 0 ? double.NegativeInfinity : 10 * Math.Log10(squares / count);
    }

    private int SampleCountRemaining() => checked((int)(inputFrames * SampleRate / format.SampleRate - outputSamples));

    private byte[] Resample(int frames)
    {
        var output = new float[SampleCountRemaining()];
        int count = resampler!.ResampleOut(output, 0, frames, output.Length, 1);
        outputSamples += count;
        return Encode(output.AsSpan(0, count));
    }

    private float ReadSample(ReadOnlySpan<byte> sample)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            double value = format.BitsPerSample == 32
                ? BinaryPrimitives.ReadSingleLittleEndian(sample)
                : BinaryPrimitives.ReadDoubleLittleEndian(sample);
            return double.IsFinite(value) ? (float)Math.Clamp(value, -1, 1) : 0;
        }

        return format.BitsPerSample switch
        {
            8 => (sample[0] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            24 => ((sample[2] << 24) | (sample[1] << 16) | (sample[0] << 8)) / 2147483648f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
            _ => throw new InvalidOperationException()
        };
    }

    private static byte[] Encode(ReadOnlySpan<float> samples)
    {
        var bytes = new byte[samples.Length * sizeof(short)];
        for (int i = 0; i < samples.Length; i++)
        {
            short sample = (short)Math.Clamp(MathF.Round(samples[i] * 32768), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * sizeof(short)), sample);
        }
        return bytes;
    }
}
