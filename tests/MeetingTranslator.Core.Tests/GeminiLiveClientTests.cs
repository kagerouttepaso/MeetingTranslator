using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public class GeminiLiveClientTests
{
    private const string Key = "example-secret+value";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GoAwayAndNormalCloseReconnectWithoutBackoff(bool goAway)
    {
        using var transport = new TestTransport();
        using var http = new HttpMessageInvoker(transport);
        var client = new GeminiLiveClient(http);
        var statuses = Channel.CreateUnbounded<string>();
        client.StatusChanged += message => statuses.Writer.TryWrite(message);
        client.Start(new TestAudio(), Key, "ja", echoTargetLanguage: false);
        try
        {
            var first = await transport.NextSocketAsync();
            first.Text("""{"setupComplete":{}}""");
            if (goAway)
                first.Text("""{"goAway":{"timeLeft":"4s"}}""");
            else
                first.Close(1000, "");
            var second = await transport.NextSocketAsync();
            Assert.NotSame(first, second);
            var statusText = string.Join(Environment.NewLine, Drain(statuses.Reader));
            Assert.False(statusText.Contains("秒後"), statusText);
        }
        finally
        {
            await client.StopAsync();
        }
    }

    [Fact]
    public async Task TransientFailuresBackOffFromOneToFifteenSeconds()
    {
        using var transport = new TestTransport(HttpStatusCode.ServiceUnavailable);
        using var http = new HttpMessageInvoker(transport);
        var client = new GeminiLiveClient(http);
        var delays = Channel.CreateUnbounded<(string Message, TimeSpan Time)>();
        var clock = Stopwatch.StartNew();
        client.StatusChanged += message =>
        {
            if (message.Contains("秒後"))
                delays.Writer.TryWrite((message, clock.Elapsed));
        };

        client.Start(new TestAudio(), Key, "ja", echoTargetLanguage: true);
        try
        {
            TimeSpan previous = TimeSpan.Zero;
            int previousDelay = 0;
            foreach (int seconds in new[] { 1, 2, 4, 8, 15, 15 })
            {
                var (message, time) = await delays.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
                Assert.Contains($" {seconds} 秒後に再接続します。", message);
                Assert.True(time - previous >= TimeSpan.FromSeconds(previousDelay) - TimeSpan.FromMilliseconds(100));
                previous = time;
                previousDelay = seconds;
            }
        }
        finally
        {
            await client.StopAsync();
        }
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(1007)]
    [InlineData(1008)]
    public async Task PermanentErrorsReportTheRedactedReasonAndStop(int code)
    {
        using var transport = new TestTransport(code < 1000 ? (HttpStatusCode)code : null);
        using var http = new HttpMessageInvoker(transport);
        var client = new GeminiLiveClient(http);
        var statuses = Channel.CreateUnbounded<string>();
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StatusChanged += message => statuses.Writer.TryWrite(message);
        client.SessionFailed += message => failed.TrySetResult(message);
        client.Start(new TestAudio(), Key, "ja", echoTargetLanguage: true);
        try
        {
            if (code >= 1000)
            {
                var first = await transport.NextSocketAsync();
                // 1007 は setup 応答前、1008 は接続後のクローズも確認する。
                if (code == 1008)
                    first.Text("""{"setupComplete":{}}""");
                first.Close(code, $"Rejected {Key}");
            }
            var reason = await failed.Task.WaitAsync(Timeout);
            Assert.Contains(code < 1000 ? $"HTTP {code}" : $"WebSocket {code}", reason);
            Assert.DoesNotContain(Key, reason);
            if (code >= 1000)
                Assert.Contains("Rejected [伏せ字]", reason);
            var reported = Drain(statuses.Reader);
            Assert.Contains(reason, reported);
            Assert.Single(reported, status => status == "Gemini に接続中");
            Assert.DoesNotContain(reported, status => status.Contains("秒後"));
        }
        finally
        {
            await client.StopAsync();
        }
    }

    [Fact]
    public async Task NextSocketSendsUnsentAudioAndTheNewestTenSecondsAfterSetup()
    {
        using var transport = new TestTransport();
        using var http = new HttpMessageInvoker(transport);
        var source = new TestAudio();
        var client = new GeminiLiveClient(http);
        client.Start(source, Key, "ja", echoTargetLanguage: false);
        try
        {
            var first = await transport.NextSocketAsync();
            Assert.True((await first.NextWriteAsync()).TryGetProperty("setup", out _));
            first.Text("""{"setupComplete":{}}""");
            first.BlockWrites = true;
            source.Add(0);
            await first.WriteBlocked.Task.WaitAsync(Timeout);
            first.Text("""{"goAway":{"timeLeft":"4s"}}""");
            var second = await transport.NextSocketAsync();
            Assert.True((await second.NextWriteAsync()).TryGetProperty("setup", out _));

            for (byte value = 1; value <= 105; value++)
                source.Add(value);
            await source.AllChunksRead.Task.WaitAsync(Timeout);

            Assert.False(second.Writes.Reader.TryPeek(out _));
            second.Text("""{"setupComplete":{}}""");
            var values = new List<int>();
            for (int i = 0; i < 100; i++)
            {
                var json = await second.NextWriteAsync();
                values.Add(json.GetProperty("realtimeInput").GetProperty("audio").GetProperty("data").GetBytesFromBase64()[0]);
            }
            Assert.Equal(new[] { 0 }.Concat(Enumerable.Range(7, 99)), values);
        }
        finally
        {
            await client.StopAsync();
        }
    }

    private static List<string> Drain(ChannelReader<string> reader)
    {
        var messages = new List<string>();
        while (reader.TryRead(out var message))
            messages.Add(message);
        return messages;
    }

    private sealed class TestAudio : IPcmSource
    {
        private readonly Channel<byte> chunks = Channel.CreateUnbounded<byte>();
        public TaskCompletionSource AllChunksRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Add(byte value) => chunks.Writer.TryWrite(value);

        public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync([EnumeratorCancellation] CancellationToken token)
        {
            await foreach (byte value in chunks.Reader.ReadAllAsync(token))
            {
                var chunk = new byte[PcmAudio.ChunkSize];
                chunk[0] = value;
                yield return chunk;
                if (value == 105)
                    AllChunksRead.TrySetResult();
            }
        }
    }

    private sealed class TestTransport(HttpStatusCode? reject = null) : HttpMessageHandler
    {
        private readonly Channel<TestSocketStream> sockets = Channel.CreateUnbounded<TestSocketStream>();

        public Task<TestSocketStream> NextSocketAsync() => sockets.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (reject is { } status)
                return Task.FromResult(new HttpResponseMessage(status));

            var stream = new TestSocketStream();
            var response = new HttpResponseMessage(HttpStatusCode.SwitchingProtocols)
            {
                Content = new UpgradeContent(stream)
            };
            string key = request.Headers.GetValues("Sec-WebSocket-Key").Single();
            response.Headers.TryAddWithoutValidation("Connection", "Upgrade");
            response.Headers.TryAddWithoutValidation("Upgrade", "websocket");
            response.Headers.TryAddWithoutValidation("Sec-WebSocket-Accept", Convert.ToBase64String(
                SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))));
            sockets.Writer.TryWrite(stream);
            return Task.FromResult(response);
        }
    }

    private sealed class UpgradeContent(Stream stream) : HttpContent
    {
        protected override Stream CreateContentReadStream(CancellationToken token) => stream;
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) =>
            throw new NotSupportedException();
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // The real ClientWebSocket reads unmasked server frames and writes masked client frames.
    private sealed class TestSocketStream : Stream
    {
        private readonly Channel<byte[]> reads = Channel.CreateUnbounded<byte[]>();
        private ReadOnlyMemory<byte> remainder;
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<JsonElement> Writes { get; } = Channel.CreateUnbounded<JsonElement>();
        public TaskCompletionSource WriteBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool BlockWrites;

        public Task<JsonElement> NextWriteAsync() => Writes.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        public void Text(string json) => Frame(0x81, Encoding.UTF8.GetBytes(json));
        public void Close(int code, string reason) =>
            Frame(0x88, [(byte)(code >> 8), (byte)code, .. Encoding.UTF8.GetBytes(reason)]);

        private void Frame(byte type, byte[] data) => reads.Writer.TryWrite([type, (byte)data.Length, .. data]);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (remainder.IsEmpty)
                remainder = await reads.Reader.ReadAsync(token);
            int count = Math.Min(buffer.Length, remainder.Length);
            remainder[..count].CopyTo(buffer);
            remainder = remainder[count..];
            return count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (BlockWrites)
            {
                WriteBlocked.TrySetResult();
                return new ValueTask(closed.Task.WaitAsync(token));
            }
            var frame = buffer.Span;
            int maskOffset = (frame[1] & 0x7f) == 126 ? 4 : 2;
            var json = frame[(maskOffset + 4)..].ToArray();
            for (int i = 0; i < json.Length; i++)
                json[i] ^= frame[maskOffset + i % 4];
            using var document = JsonDocument.Parse(json);
            Writes.Writer.TryWrite(document.RootElement.Clone());
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closed.TrySetException(new IOException("テスト用ソケットを閉じました。"));
                if (!BlockWrites)
                    _ = closed.Task.Exception;
                reads.Writer.TryComplete();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
