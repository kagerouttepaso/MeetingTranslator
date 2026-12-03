using System.Net;
using System.Net.WebSockets;
using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public class DiagnosticsTextTests
{
    private const string Key = "example-secret+value";

    [Fact]
    public void ShowsCloseCodeAndRedactedServerReason()
    {
        var error = LiveConnectionException.Closed(WebSocketCloseStatus.PolicyViolation, $"Denied {Key}", Key);

        Assert.Contains("WebSocket 1008", error.Message);
        Assert.Contains("Denied [伏せ字]", error.Message);
        Assert.DoesNotContain(Key, error.Message);
    }

    [Fact]
    public void ShowsHttpStatusAndExceptionDetails()
    {
        var error = LiveConnectionException.Http(HttpStatusCode.Forbidden,
            new WebSocketException($"Rejected wss://example.test/?key={Uri.EscapeDataString(Key)}&keep=1"), Key);

        Assert.Contains("HTTP 403 Forbidden", error.Message);
        Assert.Contains("WebSocketException: Rejected", error.Message);
        Assert.Contains("?key=[伏せ字]&keep=1", error.Message);
        Assert.DoesNotContain(Uri.EscapeDataString(Key), error.Message);
    }

    [Fact]
    public void HidesKeyInHeaderAndQueryWithoutItsValue()
    {
        var result = DiagnosticsText.Redact("x-goog-api-key: header-value and wss://example.test/?key=query-value&keep=1");

        Assert.Equal("x-goog-api-key: [伏せ字] and wss://example.test/?key=[伏せ字]&keep=1", result);
    }

    [Fact]
    public void HidesGoogleApiKeyInUnlabelledText()
    {
        var fakeKey = $"AIza{new string('x', 35)}";
        Assert.Equal("Rejected [伏せ字].", DiagnosticsText.Redact($"Rejected {fakeKey}."));
    }
}
