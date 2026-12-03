using System.Text.Json;
using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public class LiveProtocolTests
{
    [Theory]
    [InlineData("en", true)]
    [InlineData("ja", false)]
    [InlineData("ko", true)]
    [InlineData("zh-Hans", true)]
    public void SetupEnablesBothTranscriptionsAndUsesSelectedLanguage(string code, bool echoTargetLanguage)
    {
        using var document = JsonDocument.Parse(LiveProtocol.Setup(code, echoTargetLanguage));
        var setup = document.RootElement.GetProperty("setup");
        Assert.Equal("models/gemini-4-live-translate", setup.GetProperty("model").GetString());
        Assert.Empty(setup.GetProperty("inputAudioTranscription").EnumerateObject());
        Assert.Empty(setup.GetProperty("outputAudioTranscription").EnumerateObject());
        var config = setup.GetProperty("generationConfig");
        Assert.Equal("AUDIO", Assert.Single(config.GetProperty("responseModalities").EnumerateArray()).GetString());
        var translation = config.GetProperty("translationConfig");
        Assert.Equal(code, translation.GetProperty("targetLanguageCode").GetString());
        Assert.Equal(echoTargetLanguage, translation.GetProperty("echoTargetLanguage").GetBoolean());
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
    public void ParsesTranslatedPcmPartsInOrderAndSkipsOtherParts()
    {
        var message = LiveProtocol.Parse("""
            {"serverContent":{"modelTurn":{"parts":[
                {"text":"ignored"},
                {"inlineData":{"mimeType":"audio/pcm;rate=24000","data":"AID/fw=="}},
                {"inlineData":{"mimeType":"image/png","data":"////"}},
                {"inlineData":{"mimeType":"audio/pcm","data":"AQI="}}
            ]},"outputTranscription":{"text":"translation"}}}
            """u8.ToArray());

        Assert.Equal("translation", message.Translation);
        Assert.NotNull(message.AudioChunks);
        Assert.Collection(message.AudioChunks,
            chunk => Assert.Equal(new byte[] { 0, 128, 255, 127 }, chunk),
            chunk => Assert.Equal(new byte[] { 1, 2 }, chunk));
    }

    [Theory]
    [InlineData("!")]
    [InlineData("AA==")]
    public void RejectsInvalidPcm(string data)
    {
        var json = """
            {"serverContent":{"modelTurn":{"parts":[{"inlineData":{"mimeType":"audio/pcm","data":"INVALID_DATA"}}]}}}
            """.Replace("INVALID_DATA", data, StringComparison.Ordinal);

        Assert.Throws<JsonException>(() => LiveProtocol.Parse(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    [Theory]
    [InlineData("""{"error":{"code":400,"message":"Invalid argument"}}""")]
    [InlineData("""{"code":400,"message":"Invalid argument"}""")]
    public void ReadsServerErrorMessage(string json) =>
        Assert.Equal("Invalid argument", LiveProtocol.Parse(System.Text.Encoding.UTF8.GetBytes(json)).ServerError);

    [Fact]
    public void ParsesGoAwayAndSetupAcknowledgment()
    {
        Assert.True(LiveProtocol.Parse("""{"goAway":{"timeLeft":"4s"}}"""u8.ToArray()).GoAway);
        Assert.True(LiveProtocol.Parse("""{"setupComplete":{}}"""u8.ToArray()).SetupComplete);
    }
}
