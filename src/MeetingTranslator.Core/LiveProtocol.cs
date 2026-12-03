using System.Text.Json;

namespace MeetingTranslator.Core;

public sealed record LiveMessage(
    bool SetupComplete, bool GoAway, bool TurnComplete, string? Original, string? Translation)
{
    public IReadOnlyList<byte[]>? AudioChunks { get; init; }
    public string? ServerError { get; init; }
}

public static class LiveProtocol
{
    public const int OutputSampleRate = 24000;

    public static readonly Uri Endpoint = new(
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");

    public static byte[] Setup(string targetLanguageCode, bool echoTargetLanguage) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        setup = new
        {
            model = "models/gemini-4-live-translate",
            inputAudioTranscription = new { },
            outputAudioTranscription = new { },
            generationConfig = new
            {
                responseModalities = new[] { "AUDIO" },
                translationConfig = new { targetLanguageCode, echoTargetLanguage }
            }
        }
    });

    public static byte[] Audio(ReadOnlyMemory<byte> pcm) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        realtimeInput = new { audio = new { mimeType = "audio/pcm;rate=16000", data = pcm } }
    });

    public static byte[] AudioStreamEnd() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        realtimeInput = new { audioStreamEnd = true }
    });

    public static LiveMessage Parse(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("Live API の応答は JSON オブジェクトである必要があります。");

        var content = Property(root, "serverContent");
        return new LiveMessage(
            Property(root, "setupComplete").ValueKind == JsonValueKind.Object,
            Property(root, "goAway").ValueKind == JsonValueKind.Object,
            Property(content, "turnComplete").ValueKind == JsonValueKind.True,
            ReadString(Property(content, "inputTranscription"), "text"),
            ReadString(Property(content, "outputTranscription"), "text"))
        {
            AudioChunks = ReadAudio(content),
            ServerError = ReadError(root)
        };
    }

    private static IReadOnlyList<byte[]>? ReadAudio(JsonElement content)
    {
        var parts = Property(Property(content, "modelTurn"), "parts");
        if (parts.ValueKind != JsonValueKind.Array)
            return null;

        List<byte[]>? chunks = null;
        foreach (var part in parts.EnumerateArray())
        {
            var inlineData = Property(part, "inlineData");
            var mimeType = ReadString(inlineData, "mimeType");
            if (!string.Equals(mimeType?.Split(';', 2)[0].Trim(), "audio/pcm", StringComparison.OrdinalIgnoreCase))
                continue;

            var data = Property(inlineData, "data");
            if (data.ValueKind != JsonValueKind.String || !data.TryGetBytesFromBase64(out var pcm) ||
                pcm.Length % sizeof(short) != 0)
                throw new JsonException("Gemini の訳音声が 16 bit PCM として読み取れません。");

            if (pcm.Length > 0)
                (chunks ??= []).Add(pcm);
        }
        return chunks;
    }

    private static string? ReadError(JsonElement root)
    {
        var error = Property(root, "error");
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString();
        if (error.ValueKind == JsonValueKind.Object)
            return ReadString(error, "message") ?? "エラー応答にメッセージがありません。";
        if (Property(root, "code").ValueKind is JsonValueKind.Number or JsonValueKind.String)
            return ReadString(root, "message");
        return null;
    }

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var result) ? result : default;

    private static string? ReadString(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;
}
