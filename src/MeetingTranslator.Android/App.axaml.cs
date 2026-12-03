using Android.Runtime;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Android;
using Avalonia.Markup.Xaml;

namespace MeetingTranslator.Android;

[global::Android.App.Application]
public sealed class AndroidApplication(IntPtr reference, JniHandleOwnership ownership)
    : AvaloniaAndroidApplication<App>(reference, ownership);

public sealed partial class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Activity の再生成時には画面だけを作り直し、通訳はサービスで継続する。
        if (ApplicationLifetime is IActivityApplicationLifetime lifetime)
            lifetime.MainViewFactory = () => new MainView();

        base.OnFrameworkInitializationCompleted();
    }
}
