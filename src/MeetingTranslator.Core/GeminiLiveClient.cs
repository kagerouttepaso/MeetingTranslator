using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace MeetingTranslator.Core;

public sealed class GeminiLiveClient
{
    private CancellationTokenSource? cancellation;
    private Task? running;

    public bool CanConnect => ReadEnvironmentKey() is not null;
    public static string? ReadEnvironmentKey() =>
        Environment.GetEnvironmentVariable("GEMINI_API_KEY")?.Trim() is { Length: > 0 } key ? key : null;
    public const string MissingKeyMessage = "字幕を使うには環境変数 GEMINI_API_KEY を設定してください。";

    public event Action<string>? StatusChanged;
    public event Action<CaptionUpdate>? CaptionUpdated;
    public event Action<CaptionLine>? CaptionCompleted;
    public event Action<byte[]>? AudioReceived;
    public event Action? SessionFailed;

    public void Start(IPcmSource source, string apiKey, string targetLanguageCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        if (running is not null)
            throw new InvalidOperationException("字幕は開始済みです。");

        var token = (cancellation = new CancellationTokenSource()).Token;
        running = Task.Run(() => RunWithReconnectAsync(source, apiKey, targetLanguageCode, token));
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
        var apiKey = ReadEnvironmentKey() ?? throw new InvalidOperationException(MissingKeyMessage);
        try
        {
            await RunSessionAsync(source, apiKey, "ja", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException(DiagnosticsText.ExceptionMessage(ex, apiKey));
        }
    }

    private async Task RunWithReconnectAsync(
        IPcmSource source, string apiKey, string targetLanguageCode, CancellationToken cancellationToken)
    {
        int retrySeconds = 1;
        while (!cancellationToken.IsCancellationRequested)
        {
            var elapsed = Stopwatch.StartNew();
            try
            {
                await RunSessionAsync(source, apiKey, targetLanguageCode, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsConnectionError(ex))
            {
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(30))
                    retrySeconds = 1;

                StatusChanged?.Invoke($"{DiagnosticsText.ExceptionMessage(ex, apiKey)} {retrySeconds} 秒後に再接続します。");
                await Task.Delay(TimeSpan.FromSeconds(retrySeconds), cancellationToken).ConfigureAwait(false);
                retrySeconds = Math.Min(15, retrySeconds * 2);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"字幕を停止しました。{DiagnosticsText.ExceptionMessage(ex, apiKey)}");
                SessionFailed?.Invoke();
                return;
            }
        }
    }

    private async Task RunSessionAsync(
        IPcmSource source, string apiKey, string targetLanguageCode, CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("x-goog-api-key", apiKey);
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
                await SendAsync(socket, LiveProtocol.Setup(targetLanguageCode), setup.Token).ConfigureAwait(false);
                var message = await ReceiveAsync(socket, apiKey, setup.Token).ConfigureAwait(false);
                if (!message.SetupComplete)
                    throw new LiveConnectionException("Gemini の初期設定が受理されませんでした。");
            }
            catch (WebSocketException ex) when ((int)socket.HttpStatusCode != 0 && socket.HttpStatusCode != HttpStatusCode.SwitchingProtocols)
            {
                throw LiveConnectionException.Http(socket.HttpStatusCode, ex, apiKey);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LiveConnectionException($"Gemini の接続がタイムアウトしました。{DiagnosticsText.ExceptionMessage(ex, apiKey)}");
            }
        }

        StatusChanged?.Invoke("Gemini に接続済み");
        var captions = new CaptionAssembler();
        captions.Updated += update => CaptionUpdated?.Invoke(update);
        captions.Completed += line => CaptionCompleted?.Invoke(line);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task receive = ReadMessagesAsync(socket, captions, apiKey, session.Token);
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

    private async Task ReadMessagesAsync(
        ClientWebSocket socket, CaptionAssembler captions, string apiKey, CancellationToken token)
    {
        while (true)
        {
            var message = await ReceiveAsync(socket, apiKey, token).ConfigureAwait(false);
            if (message.GoAway)
                throw new LiveConnectionException("Gemini からセッション終了の通知を受けました。");
            captions.Accept(message);
            if (message.AudioChunks is { } chunks)
            {
                foreach (var pcm in chunks)
                    AudioReceived?.Invoke(pcm);
            }
        }
    }

    private static ValueTask SendAsync(ClientWebSocket socket, ReadOnlyMemory<byte> json, CancellationToken token) =>
        socket.SendAsync(json, WebSocketMessageType.Text, true, token);

    private static async Task<LiveMessage> ReceiveAsync(
        ClientWebSocket socket, string apiKey, CancellationToken token)
    {
        var json = new ArrayBufferWriter<byte>();
        ValueWebSocketReceiveResult result;
        do
        {
            try
            {
                result = await socket.ReceiveAsync(json.GetMemory(8192), token).ConfigureAwait(false);
            }
            catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely &&
                                                !token.IsCancellationRequested)
            {
                throw LiveConnectionException.Closed(null, DiagnosticsText.ExceptionMessage(ex, apiKey), apiKey);
            }
            if (result.MessageType == WebSocketMessageType.Close)
                throw LiveConnectionException.Closed(socket.CloseStatus, socket.CloseStatusDescription, apiKey);
            json.Advance(result.Count);
            if (json.WrittenCount > 2 * 1024 * 1024)
                throw new LiveConnectionException("Gemini から大きすぎる応答を受けました。");
        }
        while (!result.EndOfMessage);

        var message = LiveProtocol.Parse(json.WrittenMemory);
        if (message.ServerError is { } error)
            throw new LiveConnectionException($"Gemini のエラー応答。{DiagnosticsText.Redact(error, apiKey)}");

        return message;
    }

    private static bool IsConnectionError(Exception exception) =>
        exception is LiveConnectionException or WebSocketException or HttpRequestException or JsonException;
}
