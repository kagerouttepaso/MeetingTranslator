using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeetingTranslator.Audio;
using MeetingTranslator.Core;

namespace MeetingTranslator.App;

public sealed class CaptionRow(CaptionLine line, string translationLabel)
{
    public CaptionLine Line { get; } = line;
    public string Label => Line.Kind == CaptionKind.Original ? "原文" : translationLabel;
    public IBrush LabelBrush => Line.Kind == CaptionKind.Original ? Brushes.SlateGray : Brushes.Teal;
}

public partial class MainViewModel : ObservableObject
{
    private const string MissingKeyInstructions =
        "Gemini API キーを入力して「保存」を押すか、環境変数 GEMINI_API_KEY を設定してください。";

    private readonly AudioMonitor audio = new();
    private readonly TranslationPlayer translation = new();
    private readonly GeminiLiveClient client = new();
    // 相互通訳で、相手の発話を自分の言語へ訳すセッションと、その訳音声の再生（自分のヘッドホンなどへ）。
    private readonly TranslationPlayer ownTranslation = new();
    private readonly GeminiLiveClient ownClient = new();
    private PcmSplitter? splitter;
    private string translationLabel = "訳";
    private string statusPrefix = "";
    private string ownPrefix = "";
    private readonly IApiKeyStore keyStore = ApiKeyStore.ForCurrentUser();
    private readonly AppLog log = Program.Log;

    public IReadOnlyList<AudioDevice> Inputs { get; } = [];
    public IReadOnlyList<AudioDevice> Outputs { get; } = [];
    public IReadOnlyList<TranslationLanguage> Languages => TranslationLanguages.All;

    public ObservableCollection<CaptionRow> Captions { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TogglePassthroughCommand))]
    private AudioDevice? selectedInput;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TogglePassthroughCommand))]
    private AudioDevice? selectedOutput;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleTranslationCommand))]
    private AudioDevice? translationOutput;

    [ObservableProperty]
    private TranslationLanguage selectedLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MutualSummary))]
    private bool isMutual;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MutualSummary))]
    private TranslationLanguage ownLanguage;

    [ObservableProperty]
    private AudioDevice? ownOutput;

    [ObservableProperty]
    private string? apiKeyInput;

    [ObservableProperty]
    private string apiKeySource = "未設定";

    [ObservableProperty]
    private string logText = "";

    [ObservableProperty]
    private string status = "字幕 OFF";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeterLabel))]
    private double meterValue = -60;

    public string MeterLabel => MeterValue <= -60 ? "−∞ dBFS" : $"{MeterValue:F0} dBFS";
    public bool CanSelectInput => !audio.IsCapturing;
    public bool CanSelectOutput => !audio.IsMonitoring;
    public bool CanSelectTranslationOutput => !translation.IsPlaying;
    public bool CanSelectLanguage => !audio.HasCaptionSource;
    public bool CanEditMutual => !audio.HasCaptionSource && !translation.IsPlaying;
    public string MutualSummary => IsMutual
        ? $"{OwnLanguage.Name}の発話は訳先の言語へ訳して「訳音声の出力先」へ、それ以外の言語の発話は{OwnLanguage.Name}へ訳して「自分向けの訳音声の出力先」へ流します。Gemini へ送る音声は 2 倍になります。"
        : "";
    public string PassthroughAction => audio.IsMonitoring ? "素通しを停止" : "素通しを開始";
    public string CaptionAction => audio.HasCaptionSource ? "字幕を OFF" : "字幕を ON";
    // 相互通訳の訳音声は相手向けと自分向けの2台を対で使う。どちらか一方でも鳴っていれば再生中とする。
    private bool IsTranslationPlaying => translation.IsPlaying || ownTranslation.IsPlaying;
    public string TranslationAction => IsTranslationPlaying ? "訳音声を OFF" : "訳音声を ON";

    public MainViewModel()
    {
        log.LineWritten += AppendLog;
        selectedLanguage = TranslationLanguages.Find("en");
        ownLanguage = TranslationLanguages.Find("ja");
        log.Write("アプリを起動しました。字幕 OFF、訳音声 OFF、素通し停止。");
        ReadKey();

        try
        {
            Inputs = audio.ListInputs();
            Outputs = audio.ListOutputs();
            SelectedInput = Inputs.FirstOrDefault();
            SelectedOutput = Outputs.FirstOrDefault();
            TranslationOutput = Outputs.FirstOrDefault();
            OwnOutput = Outputs.FirstOrDefault();
            if (Inputs.Count == 0 || Outputs.Count == 0)
                Report("利用できるマイクまたは出力デバイスがありません。");
        }
        catch (Exception ex)
        {
            Report("音声デバイスを取得できませんでした。", ex);
        }

        audio.LevelChanged += value => Dispatcher.UIThread.Post(() => MeterValue = Math.Clamp(value, -60, 0));
        audio.PlaybackFailed += error => Dispatcher.UIThread.Post(() =>
        {
            RefreshAudioControls();
            Report("素通し再生が停止しました。", error);
        });
        audio.CaptureFailed += error => Dispatcher.UIThread.Post(async () =>
        {
            Report("マイク入力が停止しました。", error);
            await StopCaptionsAsync();
            RefreshAudioControls();
        });
        // 片方の出力が切断などで止まったら、対のプレーヤーも止める。残った音声だけが鳴り続けるのを防ぐ。
        translation.PlaybackStopped += error =>
        {
            ownTranslation.Stop();
            RefreshAudioControls();
            Report("訳音声の再生が停止しました。", error);
        };
        ownTranslation.PlaybackStopped += error =>
        {
            translation.Stop();
            RefreshAudioControls();
            Report("自分向けの訳音声の再生が停止しました。", error);
        };
        client.StatusChanged += message => Dispatcher.UIThread.Post(() => Report(statusPrefix + message));
        client.SessionFailed += _ => Dispatcher.UIThread.Post(async () => await StopCaptionsAsync());
        client.CaptionUpdated += update => Dispatcher.UIThread.Post(() => ShowCaption(update, translationLabel));
        client.AudioReceived += pcm => Dispatcher.UIThread.Post(() => PlayTranslation(translation, pcm));
        ownClient.StatusChanged += message => Dispatcher.UIThread.Post(() => Report(ownPrefix + message));
        ownClient.SessionFailed += _ => Dispatcher.UIThread.Post(async () => await StopCaptionsAsync());
        // 原文は両方のセッションが書き起こすので、自分向けのセッションからは訳だけを出す。
        ownClient.CaptionUpdated += update =>
        {
            if (update.Current.Kind == CaptionKind.Translation)
                Dispatcher.UIThread.Post(() => ShowCaption(update, $"→{OwnLanguage.Code}"));
        };
        ownClient.AudioReceived += pcm => Dispatcher.UIThread.Post(() => PlayTranslation(ownTranslation, pcm));
    }

    private string? ReadKey()
    {
        try
        {
            if (keyStore.Load() is { Length: > 0 } savedKey)
            {
                ApiKeySource = "保存したキー";
                return savedKey;
            }
        }
        catch (Exception ex)
        {
            Report("保存した API キーを読み込めませんでした。", ex);
        }

        var environmentKey = GeminiLiveClient.ReadEnvironmentKey();
        ApiKeySource = environmentKey is null ? "未設定" : "環境変数 GEMINI_API_KEY";
        return environmentKey;
    }

    [RelayCommand]
    private void SaveApiKey()
    {
        var key = ApiKeyInput?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            Report("保存する Gemini API キーを入力してください。");
            return;
        }

        try
        {
            keyStore.Save(key);
            ApiKeyInput = "";
            ReadKey();
            Report("API キーを保存しました。");
        }
        catch (Exception ex)
        {
            log.Write("API キーを保存できませんでした。", ex, key);
        }
    }

    [RelayCommand]
    private void DeleteApiKey()
    {
        try
        {
            keyStore.Delete();
            ApiKeyInput = "";
            ReadKey();
            Report("保存した API キーを削除しました。");
        }
        catch (Exception ex)
        {
            Report("保存した API キーを削除できませんでした。", ex);
        }
    }

    [RelayCommand]
    private void ClearLog() => LogText = "";

    private void AppendLog(string line) =>
        Dispatcher.UIThread.Post(() => LogText += line + Environment.NewLine);

    private void Report(string message, Exception? exception = null)
    {
        Status = DiagnosticsText.Redact(message, GeminiLiveClient.ReadEnvironmentKey());
        log.Write(Status, exception);
    }

    private bool CanTogglePassthrough() => SelectedInput is not null && SelectedOutput is not null;

    [RelayCommand(CanExecute = nameof(CanTogglePassthrough))]
    private void TogglePassthrough()
    {
        bool stopping = audio.IsMonitoring;
        try
        {
            if (stopping)
                audio.StopPassthrough();
            else
                audio.StartPassthrough(SelectedInput!, SelectedOutput!);
            Report(stopping ? "素通しを停止しました。" : "素通しを開始しました。");
        }
        catch (Exception ex)
        {
            Report(stopping ? "素通しを停止できませんでした。" : "素通しを開始できませんでした。", ex);
        }
        RefreshAudioControls();
    }

    private bool CanToggleTranslation() => TranslationOutput is not null;

    [RelayCommand(CanExecute = nameof(CanToggleTranslation))]
    private void ToggleTranslation()
    {
        bool stopping = IsTranslationPlaying;
        try
        {
            if (stopping)
            {
                translation.Stop();
                ownTranslation.Stop();
            }
            else
            {
                translation.Start(TranslationOutput!);
                if (IsMutual && OwnOutput is { } ownOutput)
                {
                    try
                    {
                        ownTranslation.Start(ownOutput);
                    }
                    catch
                    {
                        translation.Stop();
                        throw;
                    }
                }
            }
            Report(stopping ? "訳音声 OFF" : IsMutual && OwnOutput is not null
                ? $"訳音声 ON（相手向け {TranslationOutput!.Name}、自分向け {OwnOutput.Name}）"
                : $"訳音声 ON（{TranslationOutput!.Name}）");
            if (!stopping && !audio.HasCaptionSource)
            {
                Report(ReadKey() is null
                    ? $"訳音声を受信できません。{MissingKeyInstructions}"
                    : "訳音声の受信待ちです。「字幕を ON」を押してください。");
            }
        }
        catch (Exception ex)
        {
            Report(stopping ? "訳音声を停止できませんでした。" : "訳音声を再生できませんでした。", ex);
        }
        RefreshAudioControls();
    }

    private void PlayTranslation(TranslationPlayer player, byte[] pcm)
    {
        try
        {
            player.AddSamples(pcm);
        }
        catch (Exception ex)
        {
            Report("訳音声を再生バッファに追加できませんでした。", ex);
        }
    }

    [RelayCommand]
    private async Task ToggleCaptionsAsync()
    {
        if (audio.HasCaptionSource)
        {
            await StopCaptionsAsync();
            return;
        }

        var key = ReadKey();
        if (key is null)
        {
            Report($"字幕と訳音声を受信できません。{MissingKeyInstructions}");
            return;
        }
        if (SelectedInput is null)
        {
            Report("字幕を開始できません。利用するマイクを選んでください。");
            return;
        }

        try
        {
            var source = audio.StartCaptionSource(SelectedInput);
            if (IsMutual)
            {
                // 同じマイクの音を 2 セッションへ送る。各セッションは訳先と同じ言語の発話では黙る。
                string partner = SelectedLanguage.Code, own = OwnLanguage.Code;
                translationLabel = $"→{partner}";
                statusPrefix = $"[→{partner}] ";
                ownPrefix = $"[→{own}] ";
                splitter = new PcmSplitter(source, 2);
                client.Start(splitter.Outputs[0], key, partner, echoTargetLanguage: false);
                ownClient.Start(splitter.Outputs[1], key, own, echoTargetLanguage: false);
                Report($"相互通訳 ON（{OwnLanguage.Name} ⇔ {SelectedLanguage.Name}、API キー {ApiKeySource}）");
            }
            else
            {
                translationLabel = "訳";
                statusPrefix = "";
                client.Start(source, key, SelectedLanguage.Code, echoTargetLanguage: true);
                Report($"字幕 ON（訳先 {SelectedLanguage.Name}、API キー {ApiKeySource}）");
            }
        }
        catch (Exception ex)
        {
            await StopSessionsAsync();
            audio.StopCaptionSource();
            log.Write("字幕を開始できませんでした。", ex, key);
        }
        RefreshAudioControls();
    }

    private async Task StopCaptionsAsync()
    {
        try
        {
            await StopSessionsAsync();
        }
        catch (Exception ex)
        {
            Report("Gemini との接続を停止できませんでした。", ex);
        }
        finally
        {
            audio.StopCaptionSource();
            RefreshAudioControls();
        }
    }

    private async Task StopSessionsAsync()
    {
        try
        {
            await Task.WhenAll(client.StopAsync(), ownClient.StopAsync());
        }
        finally
        {
            if (splitter is { } active)
            {
                splitter = null;
                await active.DisposeAsync();
            }
        }
    }

    private void RefreshAudioControls()
    {
        OnPropertyChanged(nameof(CanSelectInput));
        OnPropertyChanged(nameof(CanSelectOutput));
        OnPropertyChanged(nameof(CanSelectTranslationOutput));
        OnPropertyChanged(nameof(CanSelectLanguage));
        OnPropertyChanged(nameof(CanEditMutual));
        OnPropertyChanged(nameof(PassthroughAction));
        OnPropertyChanged(nameof(CaptionAction));
        OnPropertyChanged(nameof(TranslationAction));
    }

    private void ShowCaption(CaptionUpdate update, string label)
    {
        var row = new CaptionRow(update.Current, label);
        if (update.Previous is { } previous)
        {
            for (int i = Captions.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(Captions[i].Line, previous))
                {
                    Captions[i] = row;
                    return;
                }
            }
        }
        Captions.Add(row);
    }

    public async Task CloseAsync()
    {
        log.LineWritten -= AppendLog;
        translation.Dispose();
        ownTranslation.Dispose();
        await StopCaptionsAsync();
        audio.Dispose();
    }
}
