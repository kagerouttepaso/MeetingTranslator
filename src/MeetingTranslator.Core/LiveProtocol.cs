using System.Text.Json;

namespace MeetingTranslator.Core;

public sealed record LiveMessage(
    bool SetupComplete, bool GoAway, bool TurnComplete, string? Original, string? Translation);

public static class LiveProtocol
{
    public static readonly Uri Endpoint = new(
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");

    public static byte[] Setup() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        setup = new
        {
            model = "models/gemini-4-live-translate",
            inputAudioTranscription = new { },
            outputAudioTranscription = new { },
            generationConfig = new
            {
                responseModalities = new[] { "AUDIO" },
                translationConfig = new { targetLanguageCode = "ja", echoTargetLanguage = true }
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

        root.TryGetProperty("serverContent", out var content);
        return new LiveMessage(
            HasObject(root, "setupComplete"),
            HasObject(root, "goAway"),
            content.ValueKind == JsonValueKind.Object &&
                content.TryGetProperty("turnComplete", out var complete) && complete.ValueKind == JsonValueKind.True,
            ReadTranscript(content, "inputTranscription"),
            ReadTranscript(content, "outputTranscription"));
    }

    private static bool HasObject(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object;

    private static string? ReadTranscript(JsonElement content, string name) =>
        content.ValueKind == JsonValueKind.Object && content.TryGetProperty(name, out var transcript) &&
        transcript.ValueKind == JsonValueKind.Object && transcript.TryGetProperty("text", out var text) &&
        text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}
