using MeetingTranslator.Core;

namespace MeetingTranslator.App;

internal sealed class AppLog
{
    private readonly object gate = new();
    private readonly string directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeetingTranslator", "logs");

    public event Action<string>? LineWritten;

    public void Write(string message, Exception? exception = null, string? apiKey = null)
    {
        apiKey ??= GeminiLiveClient.ReadEnvironmentKey();
        if (exception is not null)
            message += $" {DiagnosticsText.ExceptionMessage(exception, apiKey)}";

        lock (gate)
        {
            var now = DateTimeOffset.Now;
            var line = Line(now, DiagnosticsText.Redact(message, apiKey));
            string? writeFailure = null;
            try
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, $"{now:yyyy-MM-dd}.log"), line + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                writeFailure = Line(now, $"ログファイルに書き込めません。{DiagnosticsText.ExceptionMessage(ex, apiKey)}");
            }

            LineWritten?.Invoke(line);
            if (writeFailure is not null)
                LineWritten?.Invoke(writeFailure);
        }
    }

    private static string Line(DateTimeOffset time, string message) =>
        $"[{time:HH:mm:ss}] {message.ReplaceLineEndings(" ")}";
}
