using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace MeetingTranslator.Android;

public sealed partial class MainView : UserControl
{
    private readonly MainViewModel viewModel = new();

    public MainView()
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ((INotifyCollectionChanged)viewModel.Captions).CollectionChanged += ScrollCaptions;
        viewModel.PropertyChanged += ScrollLog;
        viewModel.Attach();
        ScrollCaptions(null, null);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        viewModel.Detach();
        ((INotifyCollectionChanged)viewModel.Captions).CollectionChanged -= ScrollCaptions;
        viewModel.PropertyChanged -= ScrollLog;
        base.OnDetachedFromVisualTree(e);
    }

    private void ScrollCaptions(object? sender, NotifyCollectionChangedEventArgs? e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.Captions.Count > 0)
                CaptionList.ScrollIntoView(viewModel.Captions.Count - 1);
        }, DispatcherPriority.Background);

    private void ScrollLog(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LogText) && !LogBox.IsFocused)
            LogBox.CaretIndex = LogBox.Text?.Length ?? 0;
    }

    private void SaveKey(object? sender, RoutedEventArgs e) => viewModel.SaveKey();
    private void DeleteKey(object? sender, RoutedEventArgs e) => viewModel.DeleteKey();
    private void Start(object? sender, RoutedEventArgs e) => viewModel.Start();
    private void Stop(object? sender, RoutedEventArgs e) => viewModel.Stop();
    private void ClearLog(object? sender, RoutedEventArgs e) => viewModel.ClearLog();

    private async void CopyLog(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(viewModel.LogText);
        }
        catch (Exception)
        {
            viewModel.ReportCopyFailure();
        }
    }
}

public sealed class ApiKeyTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    // 伏せ字の入力内容をアクセシビリティの値として公開しない。
    protected override AutomationPeer OnCreateAutomationPeer() => new KeyAutomationPeer(this);

    private sealed class KeyAutomationPeer(ApiKeyTextBox owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
    }
}
