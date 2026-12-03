using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace MeetingTranslator.Android;

[Service(ForegroundServiceType = ForegroundService.TypeMicrophone, Exported = false)]
public sealed class TranslationService : Service
{
    internal const string StopAction = "io.github.kagerouttepaso.meetingtranslator.STOP";
    internal const string LanguageExtra = "language";
    internal const string PartnerLanguageExtra = "partnerLanguage";
    internal const string PlayPartnerAudioExtra = "playPartnerAudio";
    private const string ChannelId = "translation";
    private const int NotificationId = 1;
    private readonly TranslationController controller = TranslationController.Instance;
    private Task? stopping;

    public override void OnCreate()
    {
        base.OnCreate();
        controller.StopRequested += StopOnFailure;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == StopAction)
            stopping ??= StopTranslationAsync("通訳を停止しました。");
        else if (stopping is null && !controller.IsRunning)
        {
            try
            {
                // 画面からマイク許可を得て起動し、録音の前にマイク種別で昇格する。
                using var notification = CreateNotification();
                StartForeground(NotificationId, notification, ForegroundService.TypeMicrophone);
                if (!controller.Start(new TranslationRequest(intent?.GetStringExtra(LanguageExtra) ?? "ja",
                        intent?.GetStringExtra(PartnerLanguageExtra),
                        intent?.GetBooleanExtra(PlayPartnerAudioExtra, true) ?? true)))
                    stopping ??= StopTranslationAsync(null);
            }
            catch (Exception)
            {
                controller.Report("マイクのフォアグラウンドサービスを開始できませんでした。");
                stopping ??= StopTranslationAsync(null);
            }
        }

        // Android にサービスを再生成させず、録音の再開は画面から行う。
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        controller.StopRequested -= StopOnFailure;
        stopping ??= controller.StopAsync("通訳を停止しました。");
        base.OnDestroy();
    }

    private void StopOnFailure() => stopping ??= StopTranslationAsync(null);

    private async Task StopTranslationAsync(string? message)
    {
        await controller.StopAsync(message);
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    private Notification CreateNotification()
    {
        using var manager = (NotificationManager)GetSystemService(NotificationService)!;
        using var channel = new NotificationChannel(ChannelId, "通訳中", NotificationImportance.Low);
        manager.CreateNotificationChannel(channel);

        using var open = new Intent(this, typeof(MainActivity));
        using var stop = new Intent(this, typeof(TranslationService)).SetAction(StopAction);
        // 通知から開く先と停止の命令を、変更できない PendingIntent として渡す。
        using var openAction = PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable);
        using var stopAction = PendingIntent.GetService(this, 1, stop, PendingIntentFlags.Immutable);
        using var action = new Notification.Action.Builder(null, "停止", stopAction).Build();
        using var builder = new Notification.Builder(this, ChannelId);
        return builder.SetContentTitle("ポケット通訳")
            .SetContentText("本体のマイクで通訳中")
            .SetSmallIcon(Resource.Drawable.ic_microphone)
            .SetContentIntent(openAction)
            .AddAction(action)
            .SetOngoing(true)
            .Build();
    }
}
