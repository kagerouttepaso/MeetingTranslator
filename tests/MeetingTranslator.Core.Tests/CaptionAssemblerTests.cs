using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public class CaptionAssemblerTests
{
    [Fact]
    public void CombinesFragmentsPerTrackAndStartsFreshOnNextTurn()
    {
        var captions = new CaptionAssembler();
        var updates = new List<CaptionUpdate>();
        var completed = new List<CaptionLine>();
        captions.Updated += updates.Add;
        captions.Completed += completed.Add;

        captions.Accept(new(false, false, false, "Good", null));
        captions.Accept(new(false, false, false, null, "おは"));
        captions.Accept(new(false, false, true, " morning", "よう"));
        captions.Accept(new(false, false, false, "Next", null));
        captions.Finish();
        captions.Finish();

        Assert.Null(updates[0].Previous);
        Assert.Same(updates[0].Current, updates[2].Previous);
        Assert.Same(updates[1].Current, updates[3].Previous);
        Assert.Null(updates[4].Previous);
        Assert.Collection(completed,
            line => Assert.Equal((CaptionKind.Original, "Good morning"), (line.Kind, line.Text)),
            line => Assert.Equal((CaptionKind.Translation, "おはよう"), (line.Kind, line.Text)),
            line => Assert.Equal((CaptionKind.Original, "Next"), (line.Kind, line.Text)));
    }
}
