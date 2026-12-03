using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace MeetingTranslator.Core;

public sealed class GeminiLiveClient
{
    private readonly string? apiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY")?.Trim();
    private CancellationTokenSource? cancellation;
    private Task? running;

    public bool CanConnect => !string.IsNullOrWhiteSpace(apiKey);
    public const string MissingKeyMessage = "字幕を使うには環境変数 GEMINI_API_KEY を設定してください。";

    public event Action<string>? StatusChanged;
    public event Action<CaptionUpdate>? CaptionUpdated;
    public event Action<CaptionLine>? CaptionCompleted;

    public void Start(IPcmSource source)
    {
        if (!CanConnect)
            throw new InvalidOperationException(MissingKeyMessage);
        if (running is not null)
            throw new InvalidOperationException("字幕は開始済みです。");

        var token = (cancellation = new CancellationTokenSource()).Token;
        running = Task.Run(() => RunWithReconnectAsync(source, token));
    }

    public async Task StopAsync()
    {
        if (running is not { } session || cancellation is not { } stop)
            return;

        stop.Cancel();
        try
        {
            await session;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(cancellation, stop))
            {
                cancellation = null;
                running = null;
                stop.Dispose();
                StatusChanged?.Invoke("字幕 OFF");
            }
        }
    }

    public async Task TranscribeOnceAsync(IPcmSource source, CancellationToken cancellationToken)
    {
        if (!CanConnect)
            throw new InvalidOperationException(MissingKeyMessage);

        try
        {
            await RunSessionAsync(source, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionError(ex))
        {
            throw new IOException(ConnectionMessage(ex));
        }
    }

    private async Task RunWithReconnectAsync(IPcmSource source, CancellationToken cancellationToken)
    {
        int retrySeconds = 1;
        while (!cancellationToken.IsCancellationRequested)
        {
            var elapsed = Stopwatch.StartNew();
            try
            {
                await RunSessionAsync(source, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsConnectionError(ex))
            {
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(30))
                    retrySeconds = 1;

                StatusChanged?.Invoke($"{ConnectionMessage(ex)} {retrySeconds} 秒後に再接続します。");
                await Task.Delay(TimeSpan.FromSeconds(retrySeconds), cancellationToken).ConfigureAwait(false);
                retrySeconds = Math.Min(15, retrySeconds * 2);
            }
        }
    }

    private async Task RunSessionAsync(IPcmSource source, CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("x-goog-api-key", apiKey!);
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);

        StatusChanged?.Invoke("Gemini に接続中");
        using (var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            setup.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await socket.ConnectAsync(LiveProtocol.Endpoint, setup.Token).ConfigureAwait(false);
                await SendAsync(socket, LiveProtocol.Setup(), setup.Token).ConfigureAwait(false);
                var message = await ReceiveAsync(socket, setup.Token).ConfigureAwait(false);
                if (!message.SetupComplete)
                    throw new LiveConnectionException("Gemini の初期設定が受理されませんでした。");
            }
            catch (WebSocketException) when ((int)socket.HttpStatusCode != 0 && socket.HttpStatusCode != HttpStatusCode.SwitchingProtocols)
            {
                throw new LiveConnectionException($"Gemini の接続に失敗しました（HTTP {(int)socket.HttpStatusCode}）。");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LiveConnectionException("Gemini の接続がタイムアウトしました。");
            }
        }

        StatusChanged?.Invoke("Gemini に接続済み");
        var captions = new CaptionAssembler();
        captions.Updated += update => CaptionUpdated?.Invoke(update);
        captions.Completed += line => CaptionCompleted?.Invoke(line);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task receive = ReadCaptionsAsync(socket, captions, session.Token);
        Task send = SendAudioAsync(socket, source, session.Token);

        try
        {
            Task first = await Task.WhenAny(receive, send).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            if (first == send)
            {
                try
                {
                    // A finite source sends audioStreamEnd. Transcripts may still arrive after EOF.
                    await receive.WaitAsync(TimeSpan.FromSeconds(8), session.Token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
            }
        }
        finally
        {
            await session.CancelAsync().ConfigureAwait(false);
            socket.Abort();
            await Task.WhenAll(receive, send).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            captions.Finish();
        }
    }

    private static async Task SendAudioAsync(ClientWebSocket socket, IPcmSource source, CancellationToken token)
    {
        await foreach (var chunk in source.ReadAsync(token).WithCancellation(token).ConfigureAwait(false))
            await SendAsync(socket, LiveProtocol.Audio(chunk), token).ConfigureAwait(false);

        await SendAsync(socket, LiveProtocol.AudioStreamEnd(), token).ConfigureAwait(false);
    }

    private static async Task ReadCaptionsAsync(ClientWebSocket socket, CaptionAssembler captions, CancellationToken token)
    {
        while (true)
        {
            var message = await ReceiveAsync(socket, token).ConfigureAwait(false);
            if (message.GoAway)
                throw new LiveConnectionException("Gemini からセッション終了の通知を受けました。");
            captions.Accept(message);
        }
    }

    private static ValueTask SendAsync(ClientWebSocket socket, ReadOnlyMemory<byte> json, CancellationToken token) =>
        socket.SendAsync(json, WebSocketMessageType.Text, true, token);

    private static async Task<LiveMessage> ReceiveAsync(ClientWebSocket socket, CancellationToken token)
    {
        var json = new ArrayBufferWriter<byte>();
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(json.GetMemory(8192), token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new LiveConnectionException($"Gemini との接続が切れました（WebSocket {(int?)socket.CloseStatus ?? 1006}）。");
            json.Advance(result.Count);
            if (json.WrittenCount > 2 * 1024 * 1024)
                throw new LiveConnectionException("Gemini から大きすぎる応答を受けました。");
        }
        while (!result.EndOfMessage);

        return LiveProtocol.Parse(json.WrittenMemory);
    }

    private static bool IsConnectionError(Exception exception) =>
        exception is LiveConnectionException or WebSocketException or HttpRequestException or JsonException;

    private static string ConnectionMessage(Exception exception) => exception switch
    {
        LiveConnectionException safe => safe.Message,
        JsonException => "Gemini の応答を読み取れませんでした。",
        _ => "Gemini との通信に失敗しました。"
    };

    private sealed class LiveConnectionException(string message) : IOException(message);
}
