namespace MeetingTranslator.Core;

public enum CaptionKind { Original, Translation }

public sealed class CaptionLine(CaptionKind kind, string text)
{
    public CaptionKind Kind { get; } = kind;
    public string Text { get; } = text;
}

public sealed record CaptionUpdate(CaptionLine? Previous, CaptionLine Current);

public sealed class CaptionAssembler
{
    private CaptionLine? original;
    private CaptionLine? translation;

    public event Action<CaptionUpdate>? Updated;
    public event Action<CaptionLine>? Completed;

    public void Accept(LiveMessage message)
    {
        Append(ref original, CaptionKind.Original, message.Original);
        Append(ref translation, CaptionKind.Translation, message.Translation);
        if (message.TurnComplete)
            Finish();
    }

    public void Finish()
    {
        if (original is { } sourceLine)
            Completed?.Invoke(sourceLine);
        if (translation is { } translatedLine)
            Completed?.Invoke(translatedLine);
        original = null;
        translation = null;
    }

    private void Append(ref CaptionLine? line, CaptionKind kind, string? fragment)
    {
        if (string.IsNullOrEmpty(fragment))
            return;
        var previous = line;
        line = new CaptionLine(kind, previous?.Text + fragment);
        Updated?.Invoke(new CaptionUpdate(previous, line));
    }
}
