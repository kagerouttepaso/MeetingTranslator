using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using MeetingTranslator.Core;

namespace MeetingTranslator.Android;

// サービスと画面が同じプロセスで参照する。状態の更新と通知は UI スレッドで行う。
internal sealed class TranslationController
{
    internal static TranslationController Instance { get; } = new();
    private readonly global::Android.Content.Context context = global::Android.App.Application.Context;
    private readonly StringBuilder log = new();
    private GeminiLiveClient? client;
    private AndroidMicrophone? microphone;
    private AndroidTranslationPlayer? player;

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

    public bool Start(string language)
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

        var active = new GeminiLiveClient();
        try
        {
            client = active;
            var output = player = new AndroidTranslationPlayer(error => Notify(() =>
            {
                Report($"訳音声を停止しました。{DiagnosticsText.ExceptionMessage(error, key)}");
                StopRequested?.Invoke();
            }));
            microphone = new AndroidMicrophone(context);
            microphone.LevelChanged += value => Notify(() =>
            {
                Level = double.IsFinite(value) ? Math.Clamp(value, -60, 0) : -60;
                LevelChanged?.Invoke();
            });
            active.StatusChanged += status => Notify(() => Report(status));
            active.SessionFailed += _ => Notify(() => StopRequested?.Invoke());
            active.CaptionUpdated += update => Notify(() => ShowCaption(update));
            active.AudioReceived += output.Enqueue;

            captions.Clear();
            active.Start(microphone, key, language, echoTargetLanguage: false);
            Report("通訳を開始しました。");
            return true;
        }
        catch (Exception ex)
        {
            Report($"通訳を開始できませんでした。{DiagnosticsText.ExceptionMessage(ex, key)}");
            return false;
        }

        void Notify(Action update) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(client, active))
                update();
        });
    }

    public async Task StopAsync(string? message)
    {
        var active = client;
        client = null;
        try
        {
            if (active is not null)
                await active.StopAsync();
        }
        catch (Exception)
        {
            Report("Gemini との接続を停止する際にエラーが発生しました。");
        }

        try
        {
            microphone?.Dispose();
        }
        catch (Exception)
        {
            Report("マイクを停止する際にエラーが発生しました。");
        }

        try
        {
            if (player is not null)
                await player.DisposeAsync();
        }
        catch (Exception)
        {
            Report("訳音声を停止する際にエラーが発生しました。");
        }
        finally
        {
            microphone = null;
            player = null;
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

    private void ShowCaption(CaptionUpdate update)
    {
        if (update.Previous is { } previous)
        {
            for (int i = captions.Count - 1; i >= 0; i--)
            {
                if (!ReferenceEquals(captions[i].Line, previous))
                    continue;
                captions[i] = new CaptionRow(update.Current);
                return;
            }
        }
        captions.Add(new CaptionRow(update.Current));
    }
}
