using Avalonia.Controls;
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
    }

    protected override void OnClosed(EventArgs e)
    {
        viewModel?.Close();
        base.OnClosed(e);
    }
}
