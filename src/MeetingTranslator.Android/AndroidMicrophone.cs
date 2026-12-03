using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Android.Content;
using Android.Media;
using MeetingTranslator.Core;

namespace MeetingTranslator.Android;

internal sealed class AndroidMicrophone : IPcmSource, IDisposable
{
    private readonly AudioRecord recorder;

    public AndroidMicrophone(Context context)
    {
        int minimum = AudioRecord.GetMinBufferSize(PcmAudio.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
        if (minimum <= 0)
            throw new IOException($"マイクのバッファサイズを取得できませんでした（{minimum}）。");

        // 音声認識用の録音設定を使い、通話モードや Bluetooth SCO へは切り替えない。
        recorder = new AudioRecord(AudioSource.VoiceRecognition, PcmAudio.SampleRate, ChannelIn.Mono,
            Encoding.Pcm16bit, Math.Max(minimum, PcmAudio.ChunkSize * 2));
        try
        {
            if (recorder.State != State.Initialized)
                throw new IOException("マイクを初期化できませんでした。");

            using var manager = (AudioManager)context.GetSystemService(Context.AudioService)!;
            var inputs = manager.GetDevices(GetDevicesTargets.Inputs) ?? [];
            try
            {
                var microphone = inputs.FirstOrDefault(device => device.Type == AudioDeviceType.BuiltinMic);
                if (microphone is null || !recorder.SetPreferredDevice(microphone))
                    throw new IOException("本体のマイクを選べませんでした。");
            }
            finally
            {
                foreach (var device in inputs)
                    device.Dispose();
            }

            recorder.StartRecording();
            if (recorder.RecordingState != RecordState.Recording)
                throw new IOException("本体のマイクで録音を開始できませんでした。");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public event Action<double>? LevelChanged;

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(
        [EnumeratorCancellation] CancellationToken token)
    {
        while (true)
            yield return await Task.Run(() => ReadChunk(token), token).ConfigureAwait(false);
    }

    private byte[] ReadChunk(CancellationToken token)
    {
        // PCM16 を約100 ms 単位で読み、短い読み取りも1チャンクにまとめる。
        var chunk = new byte[PcmAudio.ChunkSize];
        for (int offset = 0; offset < chunk.Length;)
        {
            token.ThrowIfCancellationRequested();
            int count = recorder.Read(chunk, offset, chunk.Length - offset);
            if (count <= 0)
                throw new IOException($"マイクを読み取れませんでした（{count}）。");
            offset += count;
        }

        var samples = MemoryMarshal.Cast<byte, short>(chunk);
        double sum = 0;
        foreach (short sample in samples)
        {
            double normalized = sample / 32768.0;
            sum += normalized * normalized;
        }
        LevelChanged?.Invoke(sum == 0 ? double.NegativeInfinity : 10 * Math.Log10(sum / samples.Length));
        return chunk;
    }

    public void Dispose()
    {
        try
        {
            if (recorder.RecordingState == RecordState.Recording)
                recorder.Stop();
        }
        finally
        {
            recorder.Release();
            recorder.Dispose();
        }
    }
}
