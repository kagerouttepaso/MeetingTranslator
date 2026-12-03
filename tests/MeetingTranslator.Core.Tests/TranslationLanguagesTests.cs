using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public sealed class TranslationLanguagesTests
{
    // 一覧は手で並べているので、言語の抜けや同じコードの二重登録は画面からは気づきにくい。
    [Fact]
    public void ListsEverySupportedLanguageOnce()
    {
        var codes = TranslationLanguages.All.Select(language => language.Code).ToList();

        Assert.Equal(78, codes.Count);
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }
}
