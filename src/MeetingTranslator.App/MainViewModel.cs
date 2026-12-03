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

public partial class MainViewModel : ObservableObject
{
    private readonly AudioMonitor audio;
    private readonly GeminiLiveClient client = new();

    public IReadOnlyList<AudioDevice> Inputs { get; } = [];
    public IReadOnlyList<AudioDevice> Outputs { get; } = [];
    public ObservableCollection<CaptionRow> Captions { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TogglePassthroughCommand), nameof(ToggleCaptionsCommand))]
    private AudioDevice? selectedInput;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TogglePassthroughCommand))]
    private AudioDevice? selectedOutput;

    [ObservableProperty]
    private string status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeterLabel))]
    private double meterValue = -60;

    public string MeterLabel => MeterValue <= -60 ? "−∞ dBFS" : $"{MeterValue:F0} dBFS";
    public bool CanSelectInput => !audio.IsCapturing;
    public bool CanSelectOutput => !audio.IsMonitoring;
    public string PassthroughAction => audio.IsMonitoring ? "素通しを停止" : "素通しを開始";
    public string CaptionAction => audio.HasCaptionSource ? "字幕を OFF" : "字幕を ON";

    public MainViewModel()
    {
        audio = new AudioMonitor();
        status = client.CanConnect ? "字幕 OFF" : GeminiLiveClient.MissingKeyMessage;

        try
        {
            Inputs = audio.ListInputs();
            Outputs = audio.ListOutputs();
            SelectedInput = Inputs.FirstOrDefault();
            SelectedOutput = Outputs.FirstOrDefault();
            if (Inputs.Count == 0 || Outputs.Count == 0)
                Status = "利用できるマイクまたは出力デバイスがありません。";
        }
        catch (Exception ex)
        {
            Status = $"音声デバイスを取得できませんでした。{ex.Message}";
        }

        audio.LevelChanged += value => Dispatcher.UIThread.Post(() => MeterValue = Math.Clamp(value, -60, 0));
        audio.PlaybackFailed += message => Dispatcher.UIThread.Post(() =>
        {
            RefreshAudioControls();
            Status = message;
        });
        audio.CaptureFailed += message => Dispatcher.UIThread.Post(async () =>
        {
            await client.StopAsync();
            RefreshAudioControls();
            Status = message;
        });
        client.StatusChanged += message => Dispatcher.UIThread.Post(() => Status = message);
        client.CaptionUpdated += update => Dispatcher.UIThread.Post(() => ShowCaption(update));
    }

    private bool CanTogglePassthrough() => SelectedInput is not null && SelectedOutput is not null;

    [RelayCommand(CanExecute = nameof(CanTogglePassthrough))]
    private void TogglePassthrough()
    {
        try
        {
            if (audio.IsMonitoring)
                audio.StopPassthrough();
            else
                audio.StartPassthrough(SelectedInput!, SelectedOutput!);
        }
        catch (Exception ex)
        {
            Status = $"素通しを開始できませんでした。{ex.Message}";
        }
        RefreshAudioControls();
    }

    private bool CanToggleCaptions() => SelectedInput is not null;

    [RelayCommand(CanExecute = nameof(CanToggleCaptions))]
    private async Task ToggleCaptionsAsync()
    {
        if (audio.HasCaptionSource)
        {
            await client.StopAsync();
            audio.StopCaptionSource();
        }
        else if (client.CanConnect)
        {
            try
            {
                client.Start(audio.StartCaptionSource(SelectedInput!));
            }
            catch (Exception ex)
            {
                audio.StopCaptionSource();
                Status = $"字幕を開始できませんでした。{ex.Message}";
            }
        }
        else
        {
            Status = GeminiLiveClient.MissingKeyMessage;
        }
        RefreshAudioControls();
    }

    private void RefreshAudioControls()
    {
        OnPropertyChanged(nameof(CanSelectInput));
        OnPropertyChanged(nameof(CanSelectOutput));
        OnPropertyChanged(nameof(PassthroughAction));
        OnPropertyChanged(nameof(CaptionAction));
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

    public void Close()
    {
        _ = client.StopAsync();
        audio.Dispose();
    }
}
