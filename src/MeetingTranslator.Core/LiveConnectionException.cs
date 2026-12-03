using System.Net;
using System.Net.WebSockets;

namespace MeetingTranslator.Core;

public sealed class LiveConnectionException(string message) : IOException(message)
{
    public static LiveConnectionException Http(HttpStatusCode status, Exception exception, string apiKey) =>
        new($"Gemini の接続に失敗しました（HTTP {(int)status} {status}）。{DiagnosticsText.ExceptionMessage(exception, apiKey)}");

    public static LiveConnectionException Closed(WebSocketCloseStatus? status, string? reason, string apiKey)
    {
        string description = string.IsNullOrWhiteSpace(reason) ? "理由なし" : DiagnosticsText.Redact(reason, apiKey);
        return new($"Gemini との接続が切れました（WebSocket {(int?)status ?? 1006}）。{description}");
    }
}
