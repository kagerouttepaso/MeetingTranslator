using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace MeetingTranslator.App;

public partial class App : Application
{
    public override void Initialize()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) => Program.Log.Write("未処理の UI 例外。", e.Exception);
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(new MainViewModel());

        base.OnFrameworkInitializationCompleted();
    }
}
