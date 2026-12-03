using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace MeetingTranslator.Core;

public sealed class GeminiLiveClient
{
    private const int BufferedChunks = 10 * PcmAudio.BytesPerSecond / PcmAudio.ChunkSize;
    private readonly HttpMessageInvoker? webSocketTransport;
    private CancellationTokenSource? cancellation;
    private Task? running;

    public GeminiLiveClient() { }

    // ClientWebSocket still handles the handshake and frames when a test supplies the transport.
    internal GeminiLiveClient(HttpMessageInvoker webSocketTransport) =>
        this.webSocketTransport = webSocketTransport;

    public bool CanConnect => ReadEnvironmentKey() is not null;
    public static string? ReadEnvironmentKey() =>
        Environment.GetEnvironmentVariable("GEMINI_API_KEY")?.Trim() is { Length: > 0 } key ? key : null;
    public const string MissingKeyMessage = "字幕を使うには環境変数 GEMINI_API_KEY を設定してください。";

    public event Action<string>? StatusChanged;
    public event Action<CaptionUpdate>? CaptionUpdated;
    public event Action<CaptionLine>? CaptionCompleted;
    public event Action<byte[]>? AudioReceived;
    public event Action<string>? SessionFailed;

    public void Start(IPcmSource source, string apiKey, string targetLanguageCode, bool echoTargetLanguage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        if (running is not null)
            throw new InvalidOperationException("字幕は開始済みです。");

        var token = (cancellation = new CancellationTokenSource()).Token;
        running = Task.Run(() => RunAsync(source, apiKey, targetLanguageCode, echoTargetLanguage, reconnect: true, token));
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
            await RunAsync(source, apiKey, "ja", echoTargetLanguage: true, reconnect: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException(DiagnosticsText.ExceptionMessage(ex, apiKey));
        }
    }

    private async Task RunAsync(IPcmSource source, string apiKey, string targetLanguageCode, bool echoTargetLanguage,
        bool reconnect, CancellationToken token)
    {
        using var recording = CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var input = source.ReadAsync(recording.Token).GetAsyncEnumerator(recording.Token);
        var buffered = new Queue<ReadOnlyMemory<byte>>(BufferedChunks);
        ReadOnlyMemory<byte>? pending = null;
        Task<bool>? read = null;
        int retrySeconds = 1;
        try
        {
            if (reconnect)
                read = input.MoveNextAsync().AsTask();

            while (!token.IsCancellationRequested)
            {
                using var socket = new ClientWebSocket();
                var elapsed = Stopwatch.StartNew();
                try
                {
                    var setup = ConnectAsync(socket, apiKey, targetLanguageCode, echoTargetLanguage, token);
                    try
                    {
                        if (reconnect)
                            await BufferUntilAsync(setup).ConfigureAwait(false);
                    }
                    catch
                    {
                        socket.Abort();
                        await ((Task)setup).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                        throw;
                    }
                    var reply = await setup.ConfigureAwait(false);
                    if (reply is { SetupComplete: true, GoAway: false })
                    {
                        StatusChanged?.Invoke("Gemini に接続済み");
                        if (!reconnect)
                            read = input.MoveNextAsync().AsTask();
                        if (await ExchangeAudioAsync(socket).ConfigureAwait(false))
                            return;
                    }

                    if (!reconnect)
                        throw SessionEnded(socket, apiKey);
                    retrySeconds = 1;
                    StatusChanged?.Invoke("Gemini のセッションが終了しました。すぐに再接続します。");
                }
                catch (Exception ex) when (reconnect && !token.IsCancellationRequested &&
                    IsConnectionError(ex) && !IsPermanent(socket))
                {
                    socket.Abort();
                    if (elapsed.Elapsed >= TimeSpan.FromSeconds(30))
                        retrySeconds = 1;

                    StatusChanged?.Invoke($"{DiagnosticsText.ExceptionMessage(ex, apiKey)} {retrySeconds} 秒後に再接続します。");
                    await BufferUntilAsync(Task.Delay(TimeSpan.FromSeconds(retrySeconds), token)).ConfigureAwait(false);
                    retrySeconds = Math.Min(15, retrySeconds * 2);
                }
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested && IsConnectionError(ex))
        {
            token.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (reconnect && !token.IsCancellationRequested)
        {
            string reason = $"字幕を停止しました。{DiagnosticsText.ExceptionMessage(ex, apiKey)}";
            StatusChanged?.Invoke(reason);
            SessionFailed?.Invoke(reason);
        }
        finally
        {
            await recording.CancelAsync().ConfigureAwait(false);
            if (read is not null)
                await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        token.ThrowIfCancellationRequested();

        // 接続や送信を待っている間も同じ列挙子から読み続ける。キューを更新するのはこの実行だけ。
        async Task BufferUntilAsync(Task operation)
        {
            while (!operation.IsCompleted && read is { } currentRead &&
                   await Task.WhenAny(operation, currentRead).ConfigureAwait(false) == currentRead)
                await BufferChunkAsync().ConfigureAwait(false);
        }

        async Task BufferChunkAsync()
        {
            if (!await read!.ConfigureAwait(false))
            {
                read = null;
                return;
            }

            int capacity = pending.HasValue ? BufferedChunks - 1 : BufferedChunks;
            if (buffered.Count == capacity)
                buffered.Dequeue();
            buffered.Enqueue(input.Current);
            read = input.MoveNextAsync().AsTask();
        }

        async Task<bool> ExchangeAudioAsync(ClientWebSocket socket)
        {
            var captions = new CaptionAssembler();
            captions.Updated += update => CaptionUpdated?.Invoke(update);
            captions.Completed += line => CaptionCompleted?.Invoke(line);
            Task receive = ReadMessagesAsync(socket, captions, apiKey, token);
            Task? send = null;
            try
            {
                while (!receive.IsCompleted)
                {
                    if (pending is null && buffered.TryDequeue(out var chunk))
                        pending = chunk;

                    if (pending is { } audio)
                    {
                        send = SendAsync(socket, LiveProtocol.Audio(audio), token).AsTask();
                        await BufferUntilAsync(Task.WhenAny(receive, send)).ConfigureAwait(false);
                        if (send.IsCompletedSuccessfully)
                            pending = null;
                        if (receive.IsCompleted)
                            break;
                        await send.ConfigureAwait(false);
                        pending = null;
                    }
                    else if (read is not null)
                    {
                        if (await Task.WhenAny(receive, read).ConfigureAwait(false) == read)
                            await BufferChunkAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        send = SendAsync(socket, LiveProtocol.AudioStreamEnd(), token).AsTask();
                        if (await Task.WhenAny(receive, send).ConfigureAwait(false) == receive)
                            break;
                        await send.ConfigureAwait(false);
                        try
                        {
                            await receive.WaitAsync(TimeSpan.FromSeconds(8), token).ConfigureAwait(false);
                            if (!reconnect)
                                throw SessionEnded(socket, apiKey);
                        }
                        catch (TimeoutException)
                        {
                        }
                        return true;
                    }
                }

                await receive.ConfigureAwait(false);
                return false;
            }
            finally
            {
                socket.Abort();
                await receive.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (send is not null)
                {
                    await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if (send.IsCompletedSuccessfully)
                        pending = null;
                }
                captions.Finish();
            }
        }
    }

    private async Task<LiveMessage?> ConnectAsync(ClientWebSocket socket, string apiKey, string targetLanguageCode,
        bool echoTargetLanguage, CancellationToken token)
    {
        socket.Options.SetRequestHeader("x-goog-api-key", apiKey);
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);

        StatusChanged?.Invoke("Gemini に接続中");
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await socket.ConnectAsync(LiveProtocol.Endpoint, webSocketTransport, setup.Token).ConfigureAwait(false);
            await SendAsync(socket, LiveProtocol.Setup(targetLanguageCode, echoTargetLanguage), setup.Token).ConfigureAwait(false);
            var message = await ReceiveAsync(socket, apiKey, setup.Token).ConfigureAwait(false);
            if (message is { SetupComplete: false, GoAway: false })
                throw new LiveConnectionException("Gemini の初期設定が受理されませんでした。");
            return message;
        }
        catch (WebSocketException ex) when ((int)socket.HttpStatusCode != 0 && socket.HttpStatusCode != HttpStatusCode.SwitchingProtocols)
        {
            throw LiveConnectionException.Http(socket.HttpStatusCode, ex, apiKey);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new LiveConnectionException($"Gemini の接続がタイムアウトしました。{DiagnosticsText.ExceptionMessage(ex, apiKey)}");
        }
    }

    private async Task ReadMessagesAsync(
        WebSocket socket, CaptionAssembler captions, string apiKey, CancellationToken token)
    {
        while (await ReceiveAsync(socket, apiKey, token).ConfigureAwait(false) is { GoAway: false } message)
        {
            captions.Accept(message);
            if (message.AudioChunks is { } chunks)
            {
                foreach (var pcm in chunks)
                    AudioReceived?.Invoke(pcm);
            }
        }
    }

    private static ValueTask SendAsync(WebSocket socket, ReadOnlyMemory<byte> json, CancellationToken token) =>
        socket.SendAsync(json, WebSocketMessageType.Text, true, token);

    private static async Task<LiveMessage?> ReceiveAsync(WebSocket socket, string apiKey, CancellationToken token)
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
            {
                if (socket.CloseStatus == WebSocketCloseStatus.NormalClosure)
                    return null;
                throw LiveConnectionException.Closed(socket.CloseStatus, socket.CloseStatusDescription, apiKey);
            }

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

    private static LiveConnectionException SessionEnded(WebSocket socket, string apiKey) =>
        socket.CloseStatus is { } status
            ? LiveConnectionException.Closed(status, socket.CloseStatusDescription, apiKey)
            : new LiveConnectionException("Gemini からセッション終了の通知を受けました。");

    private static bool IsPermanent(ClientWebSocket socket) =>
        socket.HttpStatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
        socket.CloseStatus is WebSocketCloseStatus.InvalidPayloadData or WebSocketCloseStatus.PolicyViolation;

    private static bool IsConnectionError(Exception exception) =>
        exception is LiveConnectionException or WebSocketException or HttpRequestException or JsonException;
}
