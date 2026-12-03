using System.Buffers.Binary;
using MeetingTranslator.Core;
using NAudio.Wave;

namespace MeetingTranslator.Core.Tests;

public class PcmAudioTests
{
    [Fact]
    public void ConvertsStereoFloatAcrossCallbacksToMonoPcm16()
    {
        const int sampleRate = 48000;
        var converter = new PcmAudio(WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2));
        var input = new byte[sampleRate * 2 * sizeof(float)];
        for (int i = 0; i < sampleRate; i++)
        {
            int offset = i * 2 * sizeof(float);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset), 0.75f);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset + sizeof(float)), -0.25f);
        }

        var output = new List<byte>();
        foreach (var block in input.Chunk(479 * 2 * sizeof(float)))
            output.AddRange(converter.Convert(block));
        output.AddRange(converter.Finish());

        Assert.Equal(PcmAudio.BytesPerSecond, output.Count);
        var bytes = output.ToArray();
        for (int i = 40; i < PcmAudio.SampleRate - 40; i++)
            Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2)), 8188, 8196);
    }

    [Fact]
    public void MeasuresRmsAcrossBothChannels()
    {
        var converter = new PcmAudio(new WaveFormat(48000, 16, 2));
        var audio = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(audio, 16384);
        BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(2), -16384);

        Assert.Equal(-9.0309, converter.MeasureDbfs(audio), 4);
        Assert.Equal(double.NegativeInfinity, converter.MeasureDbfs(new byte[8]));
    }
}
