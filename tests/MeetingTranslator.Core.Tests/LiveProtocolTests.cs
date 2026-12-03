using System.Text.Json;
using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public class LiveProtocolTests
{
    [Fact]
    public void SetupEnablesBothTranscriptionsAndJapaneseTranslation()
    {
        using var document = JsonDocument.Parse(LiveProtocol.Setup());
        var setup = document.RootElement.GetProperty("setup");
        Assert.Equal("models/gemini-4-live-translate", setup.GetProperty("model").GetString());
        Assert.Empty(setup.GetProperty("inputAudioTranscription").EnumerateObject());
        Assert.Empty(setup.GetProperty("outputAudioTranscription").EnumerateObject());
        var config = setup.GetProperty("generationConfig");
        Assert.Equal("AUDIO", Assert.Single(config.GetProperty("responseModalities").EnumerateArray()).GetString());
        var translation = config.GetProperty("translationConfig");
        Assert.Equal("ja", translation.GetProperty("targetLanguageCode").GetString());
        Assert.True(translation.GetProperty("echoTargetLanguage").GetBoolean());
    }

    [Fact]
    public void WrapsLittleEndianPcmAsBase64Audio()
    {
        byte[] pcm = [0, 128, 255, 127];
        using var document = JsonDocument.Parse(LiveProtocol.Audio(pcm));
        var audio = document.RootElement.GetProperty("realtimeInput").GetProperty("audio");
        Assert.Equal("audio/pcm;rate=16000", audio.GetProperty("mimeType").GetString());
        Assert.Equal(pcm, audio.GetProperty("data").GetBytesFromBase64());
    }

    [Fact]
    public void ParsesTranscriptionsAndCompletion()
    {
        var message = LiveProtocol.Parse("""
            {"serverContent":{"inputTranscription":{"text":" world"},
            "outputTranscription":{"text":" 世界"},"turnComplete":true,
            "modelTurn":{"parts":[{"inlineData":{"data":"AAAA"}}]}}}
            """u8.ToArray());

        Assert.Equal(new LiveMessage(false, false, true, " world", " 世界"), message);
    }

    [Fact]
    public void ParsesGoAwayAndSetupAcknowledgment()
    {
        Assert.True(LiveProtocol.Parse("""{"goAway":{"timeLeft":"4s"}}"""u8.ToArray()).GoAway);
        Assert.True(LiveProtocol.Parse("""{"setupComplete":{}}"""u8.ToArray()).SetupComplete);
    }
}
