# Meeting Translator

Windows の会議通訳アプリの技術検証版です。選んだマイクの音を出力デバイスに素通しし、同じ音を Gemini 4 Live Translate に送って原文と日本語訳を表示します。

| プロジェクト | 役割 |
| --- | --- |
| `src/MeetingTranslator.Core` | PCM 変換、入力レベル計算、Live API 接続、字幕の組み立て |
| `src/MeetingTranslator.Audio` | WASAPI のデバイス一覧、マイク録音、共有モードでの素通し再生 |
| `src/MeetingTranslator.App` | Avalonia 11 の画面 |
| `tools/MeetingTranslator.Probe` | WAV ファイルを実時間の速さで送る試験用コンソール |
| `tests/MeetingTranslator.Core.Tests` | ネットワークと音声デバイスを使わない単体試験 |

## ビルドと起動

Windows と .NET 9 SDK を用意し、リポジトリのルートで実行します。

```powershell
dotnet build
dotnet test
dotnet run --project src/MeetingTranslator.App
```

## 字幕の設定

Google AI Studio で Gemini API の無料枠プロジェクトのキーを発行します。PowerShell 7 で次を実行し、同じシェルからアプリや Probe を起動します。キーは WebSocket の認証ヘッダーに使います。 [Google AI Studio の API キー設定](https://aistudio.google.com/docs/api-key) · [Gemini 4 Live Translate の料金](https://aistudio.google.com/docs/pricing#gemini-4-live-translate)

```powershell
$env:GEMINI_API_KEY = Read-Host 'Gemini API キー' -MaskInput
dotnet run --project src/MeetingTranslator.App
```

## 手動確認

1. マイクとヘッドホンを選び、「素通しを開始」を押します。話した声がヘッドホンから聞こえ、入力レベルが動くことを確認します。
2. 「字幕を ON」を押して、英語などで短く話します。「原文」と日本語の「訳」が表示され、新しい行までスクロールすることを確認します。
3. 「字幕を OFF」にして素通しが続くことを確認し、「素通しを停止」を押します。キー未設定の場合も、素通しの確認はできます。

WAV で確認するには次を実行します。PCM または IEEE float 形式の WAV を指定します。字幕は標準出力、接続状態は標準エラー出力に出ます。

```powershell
dotnet run --project tools/MeetingTranslator.Probe -- "C:\path\sample.wav"
```

## 音声と字幕の流れ

マイクの録音コールバックから、素通し用バッファへ録音データを渡します。字幕が ON の間は、同じ録音データを容量制限つきのキューにコピーします。キューが満杯になると古い録音データを捨て、別スレッドで 16 kHz・モノラル・16 bit PCM に変換して、約 100 ms ずつ送ります。WAV も同じ形式に変換し、同じクライアントに渡します。

クライアントは原文と訳の文字起こしを受け取り、Gemini が返した音声は破棄します。切断や `GoAway` の後、字幕が ON なら新しいセッションを開きます。 [Live Translate の設定と音声形式](https://aistudio.google.com/docs/live-api/live-translate) · [GoAway](https://aistudio.google.com/docs/live-api/session-management#goaway-message)

## 第2段以降

- 訳音声を Voicemeeter の仮想入力へ出し、会議アプリのマイクに渡す。
- 相手の音声を日本語に訳し、ヘッドホンへ流す。
- 切断後にセッションを再開する。
