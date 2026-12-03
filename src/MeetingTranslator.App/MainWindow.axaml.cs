using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace MeetingTranslator.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel? viewModel;

    public MainWindow() => InitializeComponent();

    public MainWindow(MainViewModel viewModel) : this()
    {
        this.viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Captions.CollectionChanged += (_, _) =>
            Dispatcher.UIThread.Post(CaptionScroll.ScrollToEnd, DispatcherPriority.Background);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.LogText) && !LogBox.IsFocused)
                LogBox.CaretIndex = viewModel.LogText.Length;
        };
    }

    private async void CopyLog(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard is { } clipboard && viewModel is not null)
                await clipboard.SetTextAsync(viewModel.LogText);
        }
        catch (Exception ex)
        {
            Program.Log.Write("ログをクリップボードにコピーできませんでした。", ex);
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (viewModel is not null)
            await viewModel.CloseAsync();
    }
}
