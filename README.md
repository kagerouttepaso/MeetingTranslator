# Meeting Translator

Windows の会議通訳アプリの技術検証版です。マイクの音を Gemini 4 Live Translate で指定の言語に訳し、原文と訳の字幕を表示します。マイクの素通しと訳音声は、それぞれ出力先を選んで再生できます。

| プロジェクト | 役割 |
| --- | --- |
| `src/MeetingTranslator.Core` | PCM 変換、入力レベル計算、Live API 接続、字幕の組み立て |
| `src/MeetingTranslator.Audio` | WASAPI のデバイス一覧、マイク録音、共有モードでの素通し・訳音声の再生 |
| `src/MeetingTranslator.App` | Avalonia 11 の画面 |
| `tools/MeetingTranslator.Probe` | WAV ファイルを実時間の速さで送る試験用コンソール |
| `tests/MeetingTranslator.Core.Tests` | ネットワークと音声デバイスを使わない単体試験（キーの保存と読み出しは Windows で実行） |

## ビルドと起動

Windows と .NET 9 SDK を用意し、リポジトリのルートで実行します。

```powershell
dotnet build
dotnet test
dotnet run --project src/MeetingTranslator.App
```

## 字幕の設定

1. Google AI Studio で Gemini API キーを発行します。 [API キーの発行](https://aistudio.google.com/docs/api-key) · [Gemini 4 Live Translate の料金](https://aistudio.google.com/docs/pricing#gemini-4-live-translate)
2. 画面の「Gemini API キー」欄に貼り付け、「保存」を押します。入力は伏せ字で表示され、保存すると欄が空になります。
3. 「マイク」と「訳先の言語」を選びます。既定の訳先は英語です。Gemini が話す言語を判別します。訳先を変更するには、「字幕を OFF」を押してから選び直します。

保存したキーを優先します。「削除」で保存したキーを消すと、環境変数 `GEMINI_API_KEY` が設定されていればその値を使います。字幕が ON の間にキーを変更したいときは、「字幕を OFF」にしてから保存または削除します。欄の右上に「保存したキー」「環境変数 GEMINI_API_KEY」「未設定」のいずれかが表示されます。保存したキーは Windows の現在のユーザーで暗号化し、`%APPDATA%\MeetingTranslator\gemini-api-key.dpapi` に記録します。

## 手動確認

1. 「訳音声の出力先」でヘッドホンを選び、「訳音声を ON」を押します。
2. 「字幕を ON」を押し、訳先と異なる言語で短く話します。「原文」と「訳」が字幕に表示され、選んだ出力先から訳音声が聞こえることを確認します。
3. 素通しも試すには、「素通しの出力先」を選んで「素通しを開始」を押します。話した声が選んだ出力先から聞こえ、入力レベルが動くことを確認します。
4. 「字幕を OFF」「訳音声を OFF」「素通しを停止」で、使った機能を停止します。

接続や再生で問題が起きたときは、画面下の「ログ」の末尾を確認します。キーの表示が「未設定」の状態で「字幕を ON」または「訳音声を ON」を押すと、受信できない理由とキーの設定方法がログに出ます。「全文をコピー」で表示中のログをコピーできます。「消去」は画面の表示を消します。日付ごとのログは `%LOCALAPPDATA%\MeetingTranslator\logs\yyyy-MM-dd.log` に残ります。

WAV で確認するときは、`GEMINI_API_KEY` を設定したシェルから Probe を起動します。PCM または IEEE float 形式の WAV を指定します。字幕は標準出力、接続状態は標準エラー出力に出ます。

```powershell
dotnet run --project tools/MeetingTranslator.Probe -- "C:\path\sample.wav"
```

## 音声と字幕の流れ

マイクの録音コールバックから、素通し用バッファへ録音データを渡します。字幕が ON の間は、同じ録音データを容量制限つきのキューにコピーします。キューが満杯になると古い録音データを捨て、別スレッドで 16 kHz・モノラル・16 bit PCM に変換して、約 100 ms ずつ送ります。WAV も同じ形式に変換し、同じクライアントに渡します。

クライアントは原文と訳の文字起こしを字幕に渡します。訳音声は 24 kHz・モノラル・16 bit PCM で受け取り、訳音声が ON のときは選んだ出力先へ WASAPI の共有モードで再生します。切断や `GoAway` の後、字幕が ON なら新しいセッションを開きます。 [Live Translate の設定と音声形式](https://aistudio.google.com/docs/live-api/live-translate) · [GoAway](https://aistudio.google.com/docs/live-api/session-management#goaway-message)

## 第2段以降

- 訳音声を Voicemeeter の仮想入力へ出し、会議アプリのマイクに渡す。
- 相手の音声を日本語に訳し、ヘッドホンへ流す。
- 切断後にセッションを再開する。
