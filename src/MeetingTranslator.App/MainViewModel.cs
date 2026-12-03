using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeetingTranslator.Audio;
using MeetingTranslator.Core;

namespace MeetingTranslator.App;

public sealed class CaptionRow(CaptionLine line)
{
    public CaptionLine Line { get; } = line;
    public string Label => Line.Kind == CaptionKind.Original ? "原文" : "訳";
    public IBrush LabelBrush => Line.Kind == CaptionKind.Original ? Brushes.SlateGray : Brushes.Teal;
}

public sealed record TranslationLanguage(string Code, string Name);

public partial class MainViewModel : ObservableObject
{
    private const string MissingKeyInstructions =
        "Gemini API キーを入力して「保存」を押すか、環境変数 GEMINI_API_KEY を設定してください。";

    private readonly AudioMonitor audio = new();
    private readonly TranslationPlayer translation = new();
    private readonly GeminiLiveClient client = new();
    private readonly IApiKeyStore keyStore = ApiKeyStore.ForCurrentUser();
    private readonly AppLog log = Program.Log;

    public IReadOnlyList<AudioDevice> Inputs { get; } = [];
    public IReadOnlyList<AudioDevice> Outputs { get; } = [];
    public IReadOnlyList<TranslationLanguage> Languages { get; } =
        [new("en", "英語"), new("ja", "日本語"), new("ko", "韓国語"), new("zh-Hans", "中国語（簡体）")];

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
    public string PassthroughAction => audio.IsMonitoring ? "素通しを停止" : "素通しを開始";
    public string CaptionAction => audio.HasCaptionSource ? "字幕を OFF" : "字幕を ON";
    public string TranslationAction => translation.IsPlaying ? "訳音声を OFF" : "訳音声を ON";

    public MainViewModel()
    {
        log.LineWritten += AppendLog;
        selectedLanguage = Languages[0];
        log.Write("アプリを起動しました。字幕 OFF、訳音声 OFF、素通し停止。");
        ReadKey();

        try
        {
            Inputs = audio.ListInputs();
            Outputs = audio.ListOutputs();
            SelectedInput = Inputs.FirstOrDefault();
            SelectedOutput = Outputs.FirstOrDefault();
            TranslationOutput = Outputs.FirstOrDefault();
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
        translation.PlaybackStopped += error =>
        {
            RefreshAudioControls();
            Report("訳音声の再生が停止しました。", error);
        };
        client.StatusChanged += message => Dispatcher.UIThread.Post(() => Report(message));
        client.SessionFailed += _ => Dispatcher.UIThread.Post(async () => await StopCaptionsAsync());
        client.CaptionUpdated += update => Dispatcher.UIThread.Post(() => ShowCaption(update));
        client.AudioReceived += pcm => Dispatcher.UIThread.Post(() => PlayTranslation(pcm));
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
        bool stopping = translation.IsPlaying;
        try
        {
            if (stopping)
                translation.Stop();
            else
                translation.Start(TranslationOutput!);
            Report(stopping ? "訳音声 OFF" : $"訳音声 ON（{TranslationOutput!.Name}）");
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

    private void PlayTranslation(byte[] pcm)
    {
        try
        {
            translation.AddSamples(pcm);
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
            client.Start(audio.StartCaptionSource(SelectedInput), key, SelectedLanguage.Code, echoTargetLanguage: true);
            Report($"字幕 ON（訳先 {SelectedLanguage.Name}、API キー {ApiKeySource}）");
        }
        catch (Exception ex)
        {
            audio.StopCaptionSource();
            log.Write("字幕を開始できませんでした。", ex, key);
        }
        RefreshAudioControls();
    }

    private async Task StopCaptionsAsync()
    {
        try
        {
            await client.StopAsync();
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

    private void RefreshAudioControls()
    {
        OnPropertyChanged(nameof(CanSelectInput));
        OnPropertyChanged(nameof(CanSelectOutput));
        OnPropertyChanged(nameof(CanSelectTranslationOutput));
        OnPropertyChanged(nameof(CanSelectLanguage));
        OnPropertyChanged(nameof(PassthroughAction));
        OnPropertyChanged(nameof(CaptionAction));
        OnPropertyChanged(nameof(TranslationAction));
    }

    private void ShowCaption(CaptionUpdate update)
    {
        var row = new CaptionRow(update.Current);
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
        await StopCaptionsAsync();
        audio.Dispose();
    }
}
