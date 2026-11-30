// SPDX-License-Identifier: MIT

using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Text;
using DotTui.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class WebSocketTerminalTransportTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Connects a server-side and a client-side <see cref="WebSocket"/> through two in-memory pipes.</summary>
    private static (WebSocket Server, WebSocket Client) CreatePair()
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var server = WebSocket.CreateFromStream(new DuplexPipeStream(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()),
            new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
        var client = WebSocket.CreateFromStream(new DuplexPipeStream(serverToClient.Reader.AsStream(), clientToServer.Writer.AsStream()),
            new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero });
        return (server, client);
    }

    private static async Task<(WebSocketReceiveResult Last, byte[] Data)> ReceiveMessageAsync(WebSocket socket, CancellationToken token)
    {
        var data = new List<byte>();
        var buffer = new byte[1024];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, token);
            data.AddRange(buffer.AsSpan(0, result.Count).ToArray());
            if (result.EndOfMessage || result.MessageType == WebSocketMessageType.Close) return (result, data.ToArray());
        }
    }

    private static Task SendBinaryAsync(WebSocket socket, string text, CancellationToken token) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, token);

    private static Task SendTextAsync(WebSocket socket, string text, CancellationToken token) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);

    private static async Task<string> ReadExactlyAsync(WebSocketTerminalTransport transport, int count, CancellationToken token)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count) read += await transport.ReadAsync(buffer.AsMemory(read), token);
        return Encoding.UTF8.GetString(buffer);
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task ClientBinaryFramesAreReadAsTerminalBytesEvenThroughASmallerBuffer()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        await using var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));

        await SendBinaryAsync(client, "hello", cts.Token);
        await SendBinaryAsync(client, " world", cts.Token);

        var small = new byte[4];
        var first = await transport.ReadAsync(small, cts.Token);
        Assert.AreEqual("hell", Encoding.UTF8.GetString(small, 0, first));
        Assert.AreEqual("o world", await ReadExactlyAsync(transport, 7, cts.Token), "the rest of the first frame and the whole second frame follow in order.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task WritesArriveAtTheClientAsBinaryFramesAndConcurrentWritesStayWhole()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        await using var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));

        Assert.IsTrue(transport.IsInteractive);
        var writes = Enumerable.Range(0, 40).Select(i => transport.WriteAsync(Encoding.UTF8.GetBytes($"frame-{i:D2}|" + new string('x', 5000)), cts.Token).AsTask()).ToArray();
        var received = new List<string>();
        for (var i = 0; i < writes.Length; i++)
        {
            var (last, data) = await ReceiveMessageAsync(client, cts.Token);
            Assert.AreEqual(WebSocketMessageType.Binary, last.MessageType);
            received.Add(Encoding.UTF8.GetString(data));
        }
        await Task.WhenAll(writes);

        Assert.AreEqual(40, received.Distinct().Count());
        Assert.IsTrue(received.All(r => r.Length == 5009 && r.AsSpan(9).IndexOfAnyExcept('x') < 0), "no frame was interleaved with another.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task ResizeMessagesUpdateTheSizeAndEverythingElseIsIgnored()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        await using var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));
        Assert.AreEqual(new TerminalSize(80, 24), transport.GetSize());

        // Control messages are processed in order with the binary frames, so reading a marker proves the text before it was handled.
        foreach (var ignored in new[]
        {
            "not json", "[1,2]", "{\"type\":\"other\",\"cols\":10,\"rows\":10}", "{\"type\":\"resize\",\"cols\":0,\"rows\":10}",
            "{\"type\":\"resize\",\"cols\":10,\"rows\":-3}", "{\"type\":\"resize\",\"cols\":100000,\"rows\":10}", "{\"type\":\"resize\",\"cols\":\"9\",\"rows\":10}",
            "{\"type\":\"resize\",\"cols\":10}", "{\"cols\":10,\"rows\":10}", "{\"type\":\"resize\",\"cols\":10,\"rows\":10",
        })
        {
            await SendTextAsync(client, ignored, cts.Token);
        }
        await SendBinaryAsync(client, "m1", cts.Token);
        Assert.AreEqual("m1", await ReadExactlyAsync(transport, 2, cts.Token));
        Assert.AreEqual(new TerminalSize(80, 24), transport.GetSize(), "malformed, unknown or out-of-range messages never change the size.");

        await SendTextAsync(client, "{\"extra\":{\"deep\":[1,2,{}]},\"type\":\"resize\",\"rows\":40,\"cols\":132}", cts.Token);
        await SendBinaryAsync(client, "m2", cts.Token);
        Assert.AreEqual("m2", await ReadExactlyAsync(transport, 2, cts.Token));
        Assert.AreEqual(new TerminalSize(132, 40), transport.GetSize());
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task ControlMessagesOverFourKibCloseTheSocketWith1009()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        await using var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));

        await SendTextAsync(client, "{\"type\":\"resize\",\"pad\":\"" + new string('a', 4096) + "\"}", cts.Token);

        var (last, _) = await ReceiveMessageAsync(client, cts.Token);
        Assert.AreEqual(WebSocketMessageType.Close, last.MessageType);
        Assert.AreEqual(WebSocketCloseStatus.MessageTooBig, last.CloseStatus);
        Assert.AreEqual(0, await transport.ReadAsync(new byte[8], cts.Token), "input ends once the socket is closed.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task AClientCloseEndsInputAndIsAnswered()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        await using var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));

        await SendBinaryAsync(client, "tail", cts.Token);
        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);

        Assert.AreEqual("tail", await ReadExactlyAsync(transport, 4, cts.Token), "bytes sent before the close are still delivered.");
        Assert.AreEqual(0, await transport.ReadAsync(new byte[8], cts.Token));
        var (last, _) = await ReceiveMessageAsync(client, cts.Token);
        Assert.AreEqual(WebSocketMessageType.Close, last.MessageType, "the server completes the close handshake.");
        await Assert.ThrowsExactlyAsync<IOException>(async () => await transport.WriteAsync(new byte[] { 1 }, cts.Token));
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task CancellingAReadDoesNotDropTheConnection()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        await using var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));

        // TerminalSession cancels its read every 100 ms; cancelling a WebSocket receive would abort the connection.
        for (var i = 0; i < 3; i++)
        {
            using var poll = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await transport.ReadAsync(new byte[8], poll.Token));
        }

        await SendBinaryAsync(client, "still here", cts.Token);
        Assert.AreEqual("still here", await ReadExactlyAsync(transport, 10, cts.Token));
        await transport.WriteAsync("reply"u8.ToArray(), cts.Token);
        var (_, data) = await ReceiveMessageAsync(client, cts.Token);
        Assert.AreEqual("reply", Encoding.UTF8.GetString(data));
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public async Task DisposingSendsACloseFrameAndRejectsFurtherWrites()
    {
        using var cts = new CancellationTokenSource(Timeout);
        var (server, client) = CreatePair();
        var transport = new WebSocketTerminalTransport(server, new TerminalSize(80, 24));

        var dispose = transport.DisposeAsync().AsTask();
        var (last, _) = await ReceiveMessageAsync(client, cts.Token);
        Assert.AreEqual(WebSocketMessageType.Close, last.MessageType);
        Assert.AreEqual(WebSocketCloseStatus.NormalClosure, last.CloseStatus);
        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);
        await dispose;

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await transport.WriteAsync(new byte[] { 1 }, cts.Token));
        await transport.DisposeAsync();
    }

    [TestMethod]
    [TestCategory("acceptance:web-transport")]
    public void ConstructorRejectsANullSocketAndANonPositiveSize()
    {
        var (server, client) = CreatePair();
        using (server)
        using (client)
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => new WebSocketTerminalTransport(null!, new TerminalSize(80, 24)));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new WebSocketTerminalTransport(server, new TerminalSize(0, 24)));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new WebSocketTerminalTransport(server, new TerminalSize(80, -1)));
        }
    }

    /// <summary>A bidirectional stream built from one readable and one writable stream.</summary>
    private sealed class DuplexPipeStream(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => read.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => write.WriteAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing) { read.Dispose(); write.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
