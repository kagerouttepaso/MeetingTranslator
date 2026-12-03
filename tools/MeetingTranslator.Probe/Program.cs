using System.Text;
using MeetingTranslator.Core;

Console.OutputEncoding = Encoding.UTF8;
var client = new GeminiLiveClient();
if (!client.CanConnect)
{
    Console.Error.WriteLine(GeminiLiveClient.MissingKeyMessage);
    return 2;
}

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("使い方: MeetingTranslator.Probe <WAV ファイルのパス>");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
client.StatusChanged += Console.Error.WriteLine;
client.CaptionCompleted += line =>
    Console.WriteLine($"[{(line.Kind == CaptionKind.Original ? "原文" : "訳")}] {line.Text}");

try
{
    await client.TranscribeOnceAsync(new WavPcmSource(args[0]), cancellation.Token);
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    return 130;
}
catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or ArgumentException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
