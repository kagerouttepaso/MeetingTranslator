using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using MeetingTranslator.Core;

namespace MeetingTranslator.Android;

// 自分が聞く言語（Language）へ訳す。PartnerLanguage があれば相互通訳として、相手の言語へ訳すセッションも並べる。
internal sealed record TranslationRequest(string Language, string? PartnerLanguage, bool PlayPartnerAudio);

// サービスと画面が同じプロセスで参照する。状態の更新と通知は UI スレッドで行う。
internal sealed class TranslationController
{
    internal static TranslationController Instance { get; } = new();
    private readonly global::Android.Content.Context context = global::Android.App.Application.Context;
    private readonly StringBuilder log = new();
    private readonly List<GeminiLiveClient> clients = [];
    private readonly List<AndroidTranslationPlayer> players = [];
    private object? run;
    private AndroidMicrophone? microphone;
    private PcmSplitter? splitter;

    private TranslationController()
    {
        Keys = new AndroidApiKeyStore(context);
        Captions = new ReadOnlyObservableCollection<CaptionRow>(captions);
        RefreshKeyStatus();
    }

    public IApiKeyStore Keys { get; }
    public ReadOnlyObservableCollection<CaptionRow> Captions { get; }
    private readonly ObservableCollection<CaptionRow> captions = [];
    public string Status { get; private set; } = "停止中";
    public bool HasKey { get; private set; }
    public double Level { get; private set; } = -60;
    public bool IsRunning => microphone is not null;
    public string LogText => log.ToString();

    public event Action? Changed;
    public event Action? LevelChanged;
    public event Action? StopRequested;

    public void RefreshKeyStatus()
    {
        try
        {
            HasKey = !string.IsNullOrWhiteSpace(Keys.Load());
            Changed?.Invoke();
        }
        catch (Exception)
        {
            HasKey = false;
            Report("保存したキーを読み出せません。削除するか、もう一度保存してください。");
        }
    }

    public bool Start(TranslationRequest request)
    {
        if (IsRunning)
            return true;

        string? key;
        try
        {
            key = Keys.Load();
        }
        catch (Exception)
        {
            Report("保存したキーを読み出せません。もう一度保存してください。");
            return false;
        }
        if (string.IsNullOrWhiteSpace(key))
        {
            Report("開始するには Gemini API キーを保存してください。");
            return false;
        }

        bool mutual = request.PartnerLanguage is not null;
        // 相互通訳では各セッションが訳先と同じ言語の発話で黙り、相手の言語の発話だけを訳す。
        var targets = mutual
            ? new[] { (Code: request.Language, Play: true), (Code: request.PartnerLanguage!, Play: request.PlayPartnerAudio) }
            : [(Code: request.Language, Play: true)];
        var active = run = new object();
        try
        {
            microphone = new AndroidMicrophone(context);
            microphone.LevelChanged += value => Notify(() =>
            {
                Level = double.IsFinite(value) ? Math.Clamp(value, -60, 0) : -60;
                LevelChanged?.Invoke();
            });
            IReadOnlyList<IPcmSource> sources = mutual
                ? (splitter = new PcmSplitter(microphone, targets.Length)).Outputs
                : [microphone];

            captions.Clear();
            for (int i = 0; i < targets.Length; i++)
            {
                var (code, play) = targets[i];
                var client = new GeminiLiveClient();
                clients.Add(client);
                if (play)
                {
                    var output = new AndroidTranslationPlayer(error => Notify(() =>
                    {
                        Report($"訳音声を停止しました。{DiagnosticsText.ExceptionMessage(error, key)}");
                        StopRequested?.Invoke();
                    }));
                    players.Add(output);
                    client.AudioReceived += output.Enqueue;
                }

                // 原文は全セッションが書き起こすので、最初のセッションの分だけを字幕に出す。
                bool showOriginal = i == 0;
                string prefix = mutual ? $"[→{code}] " : "";
                string label = mutual ? $"→{code}" : "訳";
                client.StatusChanged += status => Notify(() => Report(prefix + status));
                client.SessionFailed += _ => Notify(() => StopRequested?.Invoke());
                client.CaptionUpdated += update =>
                {
                    if (showOriginal || update.Current.Kind == CaptionKind.Translation)
                        Notify(() => ShowCaption(update, label));
                };
                client.Start(sources[i], key, code, echoTargetLanguage: false);
            }

            Report(mutual
                ? $"相互通訳を開始しました（{request.Language} ⇔ {request.PartnerLanguage}）。"
                : "通訳を開始しました。");
            return true;
        }
        catch (Exception ex)
        {
            Report($"通訳を開始できませんでした。{DiagnosticsText.ExceptionMessage(ex, key)}");
            return false;
        }

        void Notify(Action update) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(run, active))
                update();
        });
    }

    public async Task StopAsync(string? message)
    {
        run = null;
        try
        {
            await Task.WhenAll(clients.Select(client => client.StopAsync()));
        }
        catch (Exception)
        {
            Report("Gemini との接続を停止する際にエラーが発生しました。");
        }

        try
        {
            if (splitter is not null)
                await splitter.DisposeAsync();
            microphone?.Dispose();
        }
        catch (Exception)
        {
            Report("マイクを停止する際にエラーが発生しました。");
        }

        try
        {
            foreach (var player in players)
                await player.DisposeAsync();
        }
        catch (Exception)
        {
            Report("訳音声を停止する際にエラーが発生しました。");
        }
        finally
        {
            clients.Clear();
            players.Clear();
            splitter = null;
            microphone = null;
            Level = -60;
            if (message is not null)
                Report(message);
            else
                Changed?.Invoke();
        }
    }

    public void Report(string message)
    {
        Status = message;
        log.AppendLine($"[{DateTimeOffset.Now:HH:mm:ss}] {message.ReplaceLineEndings(" ")}");
        Changed?.Invoke();
    }

    public void ClearLog()
    {
        log.Clear();
        Changed?.Invoke();
    }

    private void ShowCaption(CaptionUpdate update, string translationLabel)
    {
        var row = new CaptionRow(update.Current, translationLabel);
        if (update.Previous is { } previous)
        {
            for (int i = captions.Count - 1; i >= 0; i--)
            {
                if (!ReferenceEquals(captions[i].Line, previous))
                    continue;
                captions[i] = row;
                return;
            }
        }
        captions.Add(row);
    }
}
