# Meeting Translator

Gemini 4 Live Translate を使う個人用の通訳アプリです。Windows 版では Web 会議で話す自分の声を訳し、原文と訳の字幕を表示します。Android 版「ポケット通訳」ではスマホ本体のマイクで周りの声を拾い、字幕を表示しながら訳音声をイヤホンで聞けます。

| プロジェクト | 対象 | 役割 |
| --- | --- | --- |
| `src/MeetingTranslator.Core` | `net10.0` | PCM 変換、Live API 接続と再接続、字幕の組み立て、API キー保存の共通インターフェイスと Windows 用 DPAPI 実装 |
| `src/MeetingTranslator.Audio` | `net10.0-windows` | WASAPI のデバイス一覧、マイク録音、素通しと訳音声の再生 |
| `src/MeetingTranslator.App` | `net10.0-windows` | Windows 用の Avalonia 画面 |
| `src/MeetingTranslator.Android` | `net10.0-android` | Android 用の Avalonia 画面、録音、再生、フォアグラウンドサービス、Keystore によるキーの暗号化 |
| `tools/MeetingTranslator.Probe` | `net10.0` | WAV ファイルを実時間の速さで送る試験用コンソール |
| `tests/MeetingTranslator.Core.Tests` | `net10.0` | ネットワークと音声デバイスを使わない単体試験。DPAPI の試験は Windows で実行 |

UI には両版とも Avalonia 12.2.1 を使います。Gemini API キーは Google AI Studio で発行し、使う端末の画面で設定します。 [API キーの発行](https://aistudio.google.com/docs/api-key) · [Gemini 4 Live Translate の料金](https://aistudio.google.com/docs/pricing#gemini-4-live-translate)

## Windows

### ビルドと起動

Windows と .NET 10 SDK を用意し、リポジトリのルートで実行します。

```powershell
dotnet build src/MeetingTranslator.App
dotnet test tests/MeetingTranslator.Core.Tests
dotnet run --project src/MeetingTranslator.App
```

### キーと訳先の設定

1. 「Gemini API キー」欄にキーを貼り付け、「保存」を押します。入力は伏せ字で、保存すると欄が空になります。
2. 「マイク」と「訳先の言語」を選びます。既定の訳先は英語で、Gemini 4 Live Translate が対応する 78 言語から選べます。Gemini が話す言語を判別します。訳先やキーを変更するときは、先に「字幕を OFF」を押します。
3. 相手の発話も自分の言語で聞くときは、「相互通訳（2 セッション）」をオンにして、「自分の言語」（既定は日本語）と「自分向けの訳音声の出力先」（ヘッドホンなど）を選びます。同じマイクの音を、訳先の言語へ訳すセッションと自分の言語へ訳すセッションの 2 本へ送ります。各セッションは訳先と同じ言語の発話では黙るので、自分の言語の発話は訳先の言語へ訳して「訳音声の出力先」へ、それ以外の発話は自分の言語へ訳して「自分向けの訳音声の出力先」へ流します。字幕の訳には訳先の言語コード（例：→en）が付きます。Gemini へ送る音声は 2 倍になります。
   - 相互通訳の切り替えと「自分向けの訳音声の出力先」は、「字幕を OFF」「訳音声を OFF」の状態で変えます。
   - 訳音声をスピーカーで鳴らしてマイクが拾うと、訳し戻すことがあります。訳先と同じ言語の発話を、訳さずにそのまま読み返すこともあります。

保存したキーを優先します。「削除」を押すと保存したキーが消え、環境変数 `GEMINI_API_KEY` が設定されていればその値を使います。キーの状態は「保存したキー」「環境変数 GEMINI_API_KEY」「未設定」のいずれかで表示されます。キーは Windows の現在のユーザーで暗号化し、`%APPDATA%\MeetingTranslator\gemini-api-key.dpapi` に保存します。

### 手動確認

1. 「訳音声の出力先」でヘッドホンを選び、「訳音声を ON」を押します。
2. 「字幕を ON」を押し、訳先と異なる言語で短く話します。「原文」と「訳」が表示され、選んだ出力先から訳音声が聞こえることを確認します。
3. 素通しも試す場合は、「素通しの出力先」を選んで「素通しを開始」を押します。話した声が選んだ出力先から聞こえ、入力レベルが動くことを確認します。
4. 「字幕を OFF」「訳音声を OFF」「素通しを停止」で使った機能を停止します。

接続や再生で問題が起きたら「ログ」の末尾を確認します。「全文をコピー」で表示中のログをコピーでき、「消去」で画面の表示を消せます。日付ごとのログは `%LOCALAPPDATA%\MeetingTranslator\logs\yyyy-MM-dd.log` に残ります。

## Android

### ビルドと起動

.NET 10 SDK、.NET for Android の `android` ワークロード、Android SDK（API 36 と Build Tools）、JDK 17 を用意します。Android SDK と JDK はそれぞれ `ANDROID_HOME` と `JAVA_HOME` で指定できます。

```powershell
dotnet build src/MeetingTranslator.Android -c Debug
```

`src/MeetingTranslator.Android/bin/Debug/net10.0-android/io.github.kagerouttepaso.meetingtranslator-Signed.apk` を Android 12（API 31）以降の端末（arm64 または x86-64）にインストールし、「ポケット通訳」を開きます。リポジトリのルートで `dotnet build` を実行すると、両方のアプリを含むソリューション全体をビルドします。

### キーと訳先の設定

1. 「Gemini API キー」欄にキーを貼り付け、「保存」を押します。入力は伏せ字で、保存後は欄が空になり「保存したキー」と表示されます。「削除」を押すと「未設定」に戻ります。
2. 「訳先の言語」を選びます（既定は日本語）。Gemini 4 Live Translate が訳先に対応する 78 言語から選べます。キーや訳先を変えるときは、先に「停止」を押します。
3. 2 人の会話を互いの言語へ訳すときは、「相互通訳」をオンにして「相手の言語」を選びます（既定は韓国語）。同じマイクの音を、「訳先の言語」へ訳すセッションと「相手の言語」へ訳すセッションの 2 本へ送ります。各セッションは訳先と同じ言語の発話では黙るので、相手の言語の発話は訳先の言語へ、訳先の言語の発話は相手の言語へ訳されます。字幕の訳には訳先の言語コード（例：→ko）が付きます。Gemini へ送る音声は 2 倍になります。
   - 訳音声は、どちらも同じ出力先（イヤホンなど）で鳴ります。「相手の言語への訳も音声で鳴らす」をオフにすると、相手の言語への訳は字幕だけになります。
   - スピーカーで鳴らすと、マイクが訳音声を拾って訳し戻すことがあります。訳先と同じ言語の発話を、訳さずにそのまま読み返すこともあります。

API キーは Android Keystore の鍵で AES-GCM 暗号化し、SharedPreferences に保存します。

### 手動確認

1. イヤホンをつなぎ、Android のメディア出力先がそのイヤホンになっていることを確認します。
2. 画面の「開始」を押し、マイクを許可します。Android 13 以降では、通知から停止できるように通知も許可します。
3. スマホ本体の近くで、訳先と異なる言語で話します。入力レベルが動き、字幕の「原文」と「訳」が表示され、イヤホンから訳音声が聞こえることを確認します。Bluetooth イヤホンでも同じ手順で、スマホ本体の近くで話して確認します。
4. 画面を消しても訳音声が聞こえることを確認します。通知の「停止」を押し、通知が消えて通訳が止まることを確認します。通知の許可を見送った場合は、アプリの画面で「停止」を押します。
5. 「全文をコピー」でログがコピーでき、「消去」で表示が空になることを確認します。

## 接続と再接続

録音は 16 kHz・モノラル・16 bit PCM にそろえ、約 100 ms ずつ WebSocket で送信します。訳音声は 24 kHz・モノラル・16 bit PCM で受け取ります。Gemini の `echoTargetLanguage` は Windows 版では有効、Android 版では無効です。

- `GoAway` または WebSocket の正常終了（1000）を受けると、待たずに新しいセッションを開きます。
- ネットワーク障害や接続タイムアウトでは、1、2、4、8、15 秒と待ち時間を延ばします。15 秒に達した後は 15 秒間隔です。接続試行から切断までが 30 秒以上なら、次の待ち時間は 1 秒に戻ります。
- ハンドシェイクの HTTP 400・401・403、または WebSocket の 1007・1008 では停止し、キーを伏せた理由を状態表示とログに出します。
- 接続を待つ間もマイク音声を約 10 秒分保ちます。いっぱいになると古いバッファ内の音声から捨て、切断時に送信を完了していないチャンクは先頭に残します。新しい接続で `setupComplete` を受け取ってから送信します。毎回新しいセッションを開始します。

[Live Translate の設定と音声形式](https://aistudio.google.com/docs/live-api/live-translate) · [GoAway](https://aistudio.google.com/docs/live-api/session-management#goaway-message)

## WAV で確認する

`GEMINI_API_KEY` を設定したシェルから Probe を起動し、PCM または IEEE float 形式の WAV ファイルを指定します。字幕は標準出力、接続状態は標準エラー出力に表示します。

```powershell
dotnet run --project tools/MeetingTranslator.Probe -- "C:\path\sample.wav"
```
