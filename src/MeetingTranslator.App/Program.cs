using Avalonia;

namespace MeetingTranslator.App;

internal static class Program
{
    internal static AppLog Log { get; } = new();

    [STAThread]
    public static void Main(string[] args)
    {
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Write("未監視のタスク例外。", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Write("未処理の例外。", e.ExceptionObject as Exception);
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
