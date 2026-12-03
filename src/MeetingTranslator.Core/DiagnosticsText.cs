using System.Text.RegularExpressions;

namespace MeetingTranslator.Core;

public static partial class DiagnosticsText
{
    private const string Hidden = "[伏せ字]";

    public static string Redact(string text, string? apiKey = null)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            text = text.Replace(Uri.EscapeDataString(apiKey), Hidden, StringComparison.OrdinalIgnoreCase)
                       .Replace(apiKey, Hidden, StringComparison.Ordinal);
        }
        text = CredentialValue().Replace(text, "${prefix}" + Hidden);
        return GoogleApiKey().Replace(text, Hidden);
    }

    public static string ExceptionMessage(Exception exception, string? apiKey = null)
    {
        var details = $"{exception.GetType().Name}: {exception.Message}";
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
            details += $" → {inner.GetType().Name}: {inner.Message}";
        return Redact(details, apiKey);
    }

    [GeneratedRegex("""(?<prefix>(?:[?&](?:key|api_key|access_token)=|["']?(?:x-goog-api-key|GEMINI_API_KEY)["']?\s*[:=]\s*["']?))[^&\s"'<>]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialValue();

    [GeneratedRegex(@"AIza[0-9A-Za-z_-]{35}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKey();
}
