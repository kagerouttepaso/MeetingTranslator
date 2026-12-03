using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using MeetingTranslator.Core;

namespace MeetingTranslator.Android;

public sealed class CaptionRow(CaptionLine line, string translationLabel)
{
    public CaptionLine Line { get; } = line;
    public string Label => Line.Kind == CaptionKind.Original ? "原文" : translationLabel;
    public IBrush LabelBrush => Line.Kind == CaptionKind.Original ? Brushes.SlateGray : Brushes.Teal;
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly TranslationController controller = TranslationController.Instance;

    public IReadOnlyList<TranslationLanguage> Languages => TranslationLanguages.All;

    public MainViewModel()
    {
        SelectedLanguage = TranslationLanguages.Find("ja");
        PartnerLanguage = TranslationLanguages.Find("ko");
    }

    public TranslationLanguage SelectedLanguage { get; set; }
    public TranslationLanguage PartnerLanguage { get; set; }
    public bool IsMutual { get; set; }
    public bool PlayPartnerAudio { get; set; } = true;
    public string? ApiKeyInput { get; set; }
    public string ApiKeyStatus => controller.HasKey ? "保存したキー" : "未設定";
    public string Status => controller.Status;
    public string LogText => controller.LogText;
    public double Level => controller.Level;
    public bool CanEditSettings => !controller.IsRunning;
    public bool CanStart => CanEditSettings && controller.HasKey;
    public bool CanStop => controller.IsRunning;
    public ReadOnlyObservableCollection<CaptionRow> Captions => controller.Captions;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Attach()
    {
        controller.Changed += Refresh;
        controller.LevelChanged += RefreshLevel;
        Refresh();
    }

    public void Detach()
    {
        controller.Changed -= Refresh;
        controller.LevelChanged -= RefreshLevel;
    }

    public void SaveKey()
    {
        if (string.IsNullOrWhiteSpace(ApiKeyInput))
        {
            controller.Report("Gemini API キーを入力してください。");
            return;
        }

        try
        {
            controller.Keys.Save(ApiKeyInput.Trim());
            ClearKeyInput();
            controller.Report("Gemini API キーを保存しました。");
        }
        catch (Exception)
        {
            controller.Report("Gemini API キーを保存できませんでした。");
        }
        controller.RefreshKeyStatus();
    }

    public void DeleteKey()
    {
        try
        {
            controller.Keys.Delete();
            ClearKeyInput();
            controller.Report("保存した Gemini API キーを削除しました。");
        }
        catch (Exception)
        {
            controller.Report("保存した Gemini API キーを削除できませんでした。");
        }
        controller.RefreshKeyStatus();
    }

    public void Start() => MainActivity.Current?.RequestStart(new TranslationRequest(
        SelectedLanguage.Code, IsMutual ? PartnerLanguage.Code : null, PlayPartnerAudio));
    public void Stop() => MainActivity.Current?.RequestStop();
    public void ClearLog() => controller.ClearLog();
    public void ReportCopyFailure() => controller.Report("ログをクリップボードにコピーできませんでした。");

    private void ClearKeyInput()
    {
        ApiKeyInput = null;
        PropertyChanged?.Invoke(this, new(nameof(ApiKeyInput)));
    }

    private void Refresh()
    {
        PropertyChanged?.Invoke(this, new(nameof(ApiKeyStatus)));
        PropertyChanged?.Invoke(this, new(nameof(Status)));
        PropertyChanged?.Invoke(this, new(nameof(LogText)));
        PropertyChanged?.Invoke(this, new(nameof(CanEditSettings)));
        PropertyChanged?.Invoke(this, new(nameof(CanStart)));
        PropertyChanged?.Invoke(this, new(nameof(CanStop)));
        RefreshLevel();
    }

    private void RefreshLevel() => PropertyChanged?.Invoke(this, new(nameof(Level)));
}
