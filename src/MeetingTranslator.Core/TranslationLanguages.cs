namespace MeetingTranslator.Core;

public sealed record TranslationLanguage(string Code, string Name)
{
    public string Label => $"{Name}（{Code}）";
}

/// <summary>
/// Gemini 4 Live Translate が訳先に受け付ける言語。
/// 出典は公式資料の Supported languages の表（2026-12-04 確認、78 言語）。
/// 表に無いコードを送るとセッション開始時に拒否されるので、ここへ足すときは資料の表で確かめる。
/// </summary>
public static class TranslationLanguages
{
    public static IReadOnlyList<TranslationLanguage> All { get; } =
    [
        // よく使う言語を先頭に置き、残りは五十音順。
        new("ja", "日本語"),
        new("en", "英語"),
        new("ko", "韓国語"),
        new("zh-Hans", "中国語（簡体）"),
        new("zh-Hant", "中国語（繁体）"),
        new("is", "アイスランド語"),
        new("ak", "アカン語"),
        new("az", "アゼルバイジャン語"),
        new("af", "アフリカーンス語"),
        new("am", "アムハラ語"),
        new("ar", "アラビア語"),
        new("sq", "アルバニア語"),
        new("hy", "アルメニア語"),
        new("it", "イタリア語"),
        new("id", "インドネシア語"),
        new("uk", "ウクライナ語"),
        new("uz", "ウズベク語"),
        new("ur", "ウルドゥー語"),
        new("et", "エストニア語"),
        new("nl", "オランダ語"),
        new("gl", "ガリシア語"),
        new("kk", "カザフ語"),
        new("ca", "カタルーニャ語"),
        new("kn", "カンナダ語"),
        new("el", "ギリシャ語"),
        new("rw", "キニヤルワンダ語"),
        new("gu", "グジャラート語"),
        new("km", "クメール語"),
        new("hr", "クロアチア語"),
        new("jv", "ジャワ語"),
        new("ka", "ジョージア語"),
        new("sd", "シンド語"),
        new("si", "シンハラ語"),
        new("sv", "スウェーデン語"),
        new("es", "スペイン語"),
        new("sk", "スロバキア語"),
        new("sl", "スロベニア語"),
        new("sw", "スワヒリ語"),
        new("su", "スンダ語"),
        new("zu", "ズールー語"),
        new("sr", "セルビア語"),
        new("th", "タイ語"),
        new("ta", "タミル語"),
        new("cs", "チェコ語"),
        new("te", "テルグ語"),
        new("da", "デンマーク語"),
        new("de", "ドイツ語"),
        new("tr", "トルコ語"),
        new("ne", "ネパール語"),
        new("no", "ノルウェー語"),
        new("ha", "ハウサ語"),
        new("eu", "バスク語"),
        new("hu", "ハンガリー語"),
        new("pa", "パンジャブ語"),
        new("hi", "ヒンディー語"),
        new("my", "ビルマ語"),
        new("fil", "フィリピン語"),
        new("fi", "フィンランド語"),
        new("fr", "フランス語"),
        new("bg", "ブルガリア語"),
        new("vi", "ベトナム語"),
        new("he", "ヘブライ語"),
        new("fa", "ペルシア語"),
        new("be", "ベラルーシ語"),
        new("bn", "ベンガル語"),
        new("pl", "ポーランド語"),
        new("pt-BR", "ポルトガル語（ブラジル）"),
        new("pt-PT", "ポルトガル語（ポルトガル）"),
        new("mk", "マケドニア語"),
        new("mr", "マラーティー語"),
        new("ml", "マラヤーラム語"),
        new("ms", "マレー語"),
        new("mn", "モンゴル語"),
        new("lo", "ラオ語"),
        new("lv", "ラトビア語"),
        new("lt", "リトアニア語"),
        new("ro", "ルーマニア語"),
        new("ru", "ロシア語")
    ];

    public static TranslationLanguage Find(string code) =>
        All.FirstOrDefault(language => language.Code == code) ?? All[0];
}
