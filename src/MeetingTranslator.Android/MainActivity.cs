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
    private TranslationRequest? pendingRequest;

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

    internal void RequestStart(TranslationRequest request)
    {
        if (pendingRequest is not null)
            return;
        var missing = new List<string>();
        if (CheckSelfPermission(Manifest.Permission.RecordAudio) != Permission.Granted)
            missing.Add(Manifest.Permission.RecordAudio);
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            missing.Add(Manifest.Permission.PostNotifications);

        if (missing.Count == 0)
        {
            StartTranslation(request);
            return;
        }

        // while-in-use の録音許可を、表示中の Activity から求める。
        pendingRequest = request;
        RequestPermissions([.. missing], TranslationPermissions);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != TranslationPermissions || pendingRequest is not { } request)
            return;
        pendingRequest = null;

        if (CheckSelfPermission(Manifest.Permission.RecordAudio) != Permission.Granted)
        {
            TranslationController.Instance.Report("通訳を開始するにはマイクを許可してください。");
            return;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            TranslationController.Instance.Report("通知が許可されていません。通訳はアプリの画面から停止できます。");
        StartTranslation(request);
    }

    private void StartTranslation(TranslationRequest request)
    {
        using var intent = new Intent(this, typeof(TranslationService))
            .PutExtra(TranslationService.LanguageExtra, request.Language)
            .PutExtra(TranslationService.PartnerLanguageExtra, request.PartnerLanguage)
            .PutExtra(TranslationService.PlayPartnerAudioExtra, request.PlayPartnerAudio);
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
