using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;

namespace MeetingTranslator.Android;

[Activity(Label = "ポケット通訳", Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop)]
public sealed class MainActivity : AvaloniaMainActivity
{
    private const int TranslationPermissions = 1;
    internal static MainActivity? Current { get; private set; }
    private string? requestedLanguage;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
        // 設定画面のキー欄に Android の自動入力サービスを接続しない。
        if (Window?.DecorView is { } decor)
            decor.ImportantForAutofill = global::Android.Views.ImportantForAutofill.NoExcludeDescendants;
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this))
            Current = null;
        base.OnDestroy();
    }

    internal void RequestStart(string language)
    {
        if (requestedLanguage is not null)
            return;
        var missing = new List<string>();
        if (CheckSelfPermission(Manifest.Permission.RecordAudio) != Permission.Granted)
            missing.Add(Manifest.Permission.RecordAudio);
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            missing.Add(Manifest.Permission.PostNotifications);

        if (missing.Count == 0)
        {
            StartTranslation(language);
            return;
        }

        // while-in-use の録音許可を、表示中の Activity から求める。
        requestedLanguage = language;
        RequestPermissions([.. missing], TranslationPermissions);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != TranslationPermissions || requestedLanguage is not { } language)
            return;
        requestedLanguage = null;

        if (CheckSelfPermission(Manifest.Permission.RecordAudio) != Permission.Granted)
        {
            TranslationController.Instance.Report("通訳を開始するにはマイクを許可してください。");
            return;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            TranslationController.Instance.Report("通知が許可されていません。通訳はアプリの画面から停止できます。");
        StartTranslation(language);
    }

    private void StartTranslation(string language)
    {
        using var intent = new Intent(this, typeof(TranslationService)).PutExtra(TranslationService.LanguageExtra, language);
        try
        {
            StartForegroundService(intent);
        }
        catch (Exception)
        {
            TranslationController.Instance.Report("通訳を開始できませんでした。アプリの画面で開始し直してください。");
        }
    }

    internal void RequestStop()
    {
        using var intent = new Intent(this, typeof(TranslationService)).SetAction(TranslationService.StopAction);
        StartService(intent);
    }
}
