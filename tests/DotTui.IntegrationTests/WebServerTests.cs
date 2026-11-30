// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using DotTui.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui.IntegrationTests;

[TestClass]
public sealed class WebServerTests
{
    private const string Token = "test-token-123";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>A real server on a free loopback port whose sessions run a tiny app that quits on <c>q</c>.</summary>
    private sealed class ServerFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task _server = Task.CompletedTask;
        public int Port { get; private set; }
        public Uri ListeningUri { get; private set; } = null!;
        public ConcurrentQueue<QuitRoot> Roots { get; } = new();
        public ConcurrentQueue<Exception> Faults { get; } = new();
        public int SessionsEnded;

        public static async Task<ServerFixture> StartAsync(int maxSessions = 8, Func<ITerminalTransport, CancellationToken, Task>? session = null, IReadOnlyList<string>? allowedHosts = null)
        {
            var fixture = new ServerFixture();
            var listening = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture._server = DotTuiWebServer.RunAsync(new DotTuiWebServerOptions
            {
                Endpoint = new IPEndPoint(IPAddress.Loopback, 0),
                AccessToken = Token,
                AllowedHosts = allowedHosts,
                MaxSessions = maxSessions,
                Listening = uri => listening.TrySetResult(uri),
                SessionFaulted = fixture.Faults.Enqueue,
            }, session ?? fixture.RunQuitApp, fixture._stop.Token);
            fixture.ListeningUri = await listening.Task.WaitAsync(Timeout);
            fixture.Port = fixture.ListeningUri.Port;
            return fixture;
        }

        private async Task RunQuitApp(ITerminalTransport transport, CancellationToken cancellationToken)
        {
            try
            {
                var root = new QuitRoot();
                Roots.Enqueue(root);
                await using var app = new Application(new ApplicationOptions { TransportFactory = (_, _) => ValueTask.FromResult(transport) });
                await app.RunAsync(root, cancellationToken);
            }
            finally { Interlocked.Increment(ref SessionsEnded); }
        }

        public Uri WebSocketUri(string query = "") => new($"ws://127.0.0.1:{Port}/ws{query}");

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _server.WaitAsync(Timeout);
            _stop.Dispose();
        }
    }

    private sealed class QuitRoot : Component
    {
        public Size LastSize;
        protected override Control CreateContent() => new Label("web ready");
        protected override bool OnKey(KeyEvent e)
        {
            if (e.Action == KeyAction.Press && e.Key == Key.Character && e.Text == "q") { Application.RequestExit(0); return true; }
            return false;
        }

        protected override void RenderCore(Frame frame)
        {
            base.RenderCore(frame);
            LastSize = new Size(frame.Buffer.Width, frame.Buffer.Height);
        }
    }

    /// <summary>Offers what the browser client offers: the protocol name, and the token as a second subprotocol entry.</summary>
    private static void OfferToken(ClientWebSocket socket, string? token)
    {
        if (token is null) return;
        socket.Options.AddSubProtocol("dottui");
        socket.Options.AddSubProtocol("dottui.token." + token);
    }

    private static async Task<ClientWebSocket> ConnectAsync(Uri uri, string? origin = null, string? token = Token)
    {
        var socket = new ClientWebSocket();
        OfferToken(socket, token);
        if (origin is not null) socket.Options.SetRequestHeader("Origin", origin);
        using var cts = new CancellationTokenSource(Timeout);
        await socket.ConnectAsync(uri, cts.Token);
        return socket;
    }

    private static async Task<HttpStatusCode> ConnectStatusAsync(Uri uri, string? origin = null, string? token = Token)
    {
        using var socket = new ClientWebSocket();
        OfferToken(socket, token);
        socket.Options.CollectHttpResponseDetails = true;
        if (origin is not null) socket.Options.SetRequestHeader("Origin", origin);
        using var cts = new CancellationTokenSource(Timeout);
        await Assert.ThrowsExactlyAsync<WebSocketException>(async () => await socket.ConnectAsync(uri, cts.Token));
        return socket.HttpStatusCode;
    }

    /// <summary>Reads binary frames until <paramref name="until"/> returns true for the text received so far, or the socket closes.</summary>
    private static async Task<(string Text, bool Closed)> ReceiveUntilAsync(WebSocket socket, Func<string, bool> until)
    {
        using var cts = new CancellationTokenSource(Timeout);
        var text = new StringBuilder();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cts.Token);
            if (result.MessageType == WebSocketMessageType.Close) return (text.ToString(), true);
            text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (until(text.ToString())) return (text.ToString(), false);
        }
    }

    private static async Task<string> RawExchangeAsync(int port, string request)
    {
        using var client = new TcpClient();
        using var cts = new CancellationTokenSource(Timeout);
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cts.Token);
        using var response = new MemoryStream();
        await stream.CopyToAsync(response, cts.Token);
        return Encoding.ASCII.GetString(response.ToArray());
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task ABrowserSessionRendersOverTheSocketAndEndsWhenTheUserQuits()
    {
        await using var server = await ServerFixture.StartAsync();
        Assert.AreEqual($"http://127.0.0.1:{server.Port}/#{Token}", server.ListeningUri.ToString(), "the printed URL carries the token in the fragment.");
        using var socket = await ConnectAsync(server.WebSocketUri());
        using var cts = new CancellationTokenSource(Timeout);

        var (initial, _) = await ReceiveUntilAsync(socket, t => t.Contains("\x1b[?1049h", StringComparison.Ordinal) && t.Contains("web ready", StringComparison.Ordinal));
        StringAssert.Contains(initial, "\x1b[?1049h", "the session enters the alternate screen on the browser's terminal.");

        await socket.SendAsync("q"u8.ToArray(), WebSocketMessageType.Binary, true, cts.Token);
        var (rest, closed) = await ReceiveUntilAsync(socket, t => t.Contains("\x1b[?1049l", StringComparison.Ordinal));
        StringAssert.Contains(rest, "\x1b[?1049l", "quitting restores the terminal before the connection closes.");
        if (!closed) await ReceiveUntilAsync(socket, _ => false);
        SpinWait.SpinUntil(() => Volatile.Read(ref server.SessionsEnded) == 1, Timeout);
        Assert.AreEqual(1, Volatile.Read(ref server.SessionsEnded));
        Assert.IsTrue(server.Faults.IsEmpty, "a normal quit is not a fault.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task ResizeMessagesFromTheBrowserResizeTheApplication()
    {
        await using var server = await ServerFixture.StartAsync();
        using var socket = await ConnectAsync(server.WebSocketUri());
        using var cts = new CancellationTokenSource(Timeout);
        await ReceiveUntilAsync(socket, t => t.Contains("web ready", StringComparison.Ordinal));
        Assert.IsTrue(server.Roots.TryPeek(out var root));

        await socket.SendAsync("{\"type\":\"resize\",\"cols\":100,\"rows\":30}"u8.ToArray(), WebSocketMessageType.Text, true, cts.Token);

        Assert.IsTrue(SpinWait.SpinUntil(() => root!.LastSize == new Size(100, 30), Timeout), $"the app laid out at {root!.LastSize} instead of 100x30.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task TheUpgradeNeedsTheTokenAndABrowserOriginMatchingTheHost()
    {
        await using var server = await ServerFixture.StartAsync();

        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri(), token: "wrong"));
        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri(), token: null));
        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri(), token: Token + "x"), "a token that merely starts with the secret is wrong.");
        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri("?token=" + Token), token: null), "the token is not read from the URL, where proxies and logs record it.");
        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri(), "http://evil.example"));
        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri(), $"http://127.0.0.1:{server.Port + 1}"), "a different port is a different origin.");
        Assert.AreEqual(HttpStatusCode.Forbidden, await ConnectStatusAsync(server.WebSocketUri(), "null"));

        using var sameOrigin = await ConnectAsync(server.WebSocketUri(), $"http://127.0.0.1:{server.Port}");
        Assert.AreEqual(WebSocketState.Open, sameOrigin.State);
        Assert.AreEqual("dottui", sameOrigin.SubProtocol, "the server selects the protocol name and never echoes the entry that carries the token.");
        Assert.IsTrue(SpinWait.SpinUntil(() => !server.Roots.IsEmpty, Timeout));
        Assert.AreEqual(1, server.Roots.Count, "the refused upgrades never started a session.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task OverMaxSessionsTheUpgradeIsRefusedWith503ThenAcceptedOnceASlotFrees()
    {
        await using var server = await ServerFixture.StartAsync(maxSessions: 1);
        using var first = await ConnectAsync(server.WebSocketUri());
        await ReceiveUntilAsync(first, t => t.Contains("web ready", StringComparison.Ordinal));

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, await ConnectStatusAsync(server.WebSocketUri()));

        using var cts = new CancellationTokenSource(Timeout);
        await first.SendAsync("q"u8.ToArray(), WebSocketMessageType.Binary, true, cts.Token);
        await ReceiveUntilAsync(first, _ => false);
        SpinWait.SpinUntil(() => Volatile.Read(ref server.SessionsEnded) == 1, Timeout);
        using var second = await ConnectAsync(server.WebSocketUri());
        Assert.AreEqual(WebSocketState.Open, second.State);
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task ServesTheClientAssetsAndRejectsEverythingElse()
    {
        await using var server = await ServerFixture.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}/"), Timeout = Timeout };

        using var page = await http.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        Assert.AreEqual("text/html; charset=utf-8", page.Content.Headers.ContentType!.ToString());
        Assert.AreEqual("no-store", page.Headers.CacheControl!.ToString());
        StringAssert.Contains(await page.Content.ReadAsStringAsync(), "dottui-client.js");

        foreach (var (path, type, minimumBytes) in new[] { ("/xterm.js", "text/javascript", 100_000), ("/addon-fit.js", "text/javascript", 500), ("/xterm.css", "text/css", 1000), ("/dottui-client.js", "text/javascript", 500) })
        {
            using var asset = await http.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK, asset.StatusCode, path);
            Assert.AreEqual(type, asset.Content.Headers.ContentType!.MediaType, path);
            Assert.IsTrue((await asset.Content.ReadAsByteArrayAsync()).Length >= minimumBytes, $"{path} is unexpectedly small.");
        }

        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/missing")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/index.html")).StatusCode);
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PostAsync("/", new StringContent("x"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync("/ws")).StatusCode, "/ws without upgrade headers is not a page.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task MalformedAndOversizedRequestsAreAnswered400()
    {
        await using var server = await ServerFixture.StartAsync();

        StringAssert.StartsWith(await RawExchangeAsync(server.Port, "GET / HTTP/1.1\r\nHost: localhost\r\nX-Pad: " + new string('a', 20_000) + "\r\n\r\n"), "HTTP/1.1 400 ");
        StringAssert.StartsWith(await RawExchangeAsync(server.Port, "NOT A REQUEST\r\n\r\n"), "HTTP/1.1 400 ");
        StringAssert.StartsWith(await RawExchangeAsync(server.Port, "GET / HTTP/1.1\r\n\r\n"), "HTTP/1.1 400 ", "HTTP/1.1 requires a Host header.");
        StringAssert.StartsWith(await RawExchangeAsync(server.Port, "GET / HTTP/1.1\r\nHost: localhost\r\nbroken header\r\n\r\n"), "HTTP/1.1 400 ");
        StringAssert.StartsWith(await RawExchangeAsync(server.Port, "GET / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n"), "HTTP/1.1 400 ", "request bodies are never read.");
        StringAssert.StartsWith(await RawExchangeAsync(server.Port, "GET / HTTP/1.1\r\nHost: localhost\r\n\r\n"), "HTTP/1.1 200 ");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task AFailingSessionIsReportedAndClosesOnlyItsOwnConnection()
    {
        var calls = 0;
        await using var server = await ServerFixture.StartAsync(session: (transport, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("boom");
            return Task.Delay(Timeout, token);
        });

        using var failing = await ConnectAsync(server.WebSocketUri());
        var (_, closed) = await ReceiveUntilAsync(failing, _ => false);
        Assert.IsTrue(closed, "the failed session's socket is closed.");
        Assert.IsTrue(SpinWait.SpinUntil(() => !server.Faults.IsEmpty, Timeout));
        Assert.IsTrue(server.Faults.TryPeek(out var fault));
        Assert.AreEqual("boom", fault!.Message);

        using var healthy = await ConnectAsync(server.WebSocketUri());
        Assert.AreEqual(WebSocketState.Open, healthy.State, "the server keeps accepting after a session fault.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task RequestsForAHostThatIsNotAllowedAreRefused()
    {
        await using var server = await ServerFixture.StartAsync();
        Task<string> Get(string host) => RawExchangeAsync(server.Port, $"GET / HTTP/1.1\r\nHost: {host}\r\n\r\n");

        foreach (var host in new[] { "localhost", $"localhost:{server.Port}", "LOCALHOST", $"127.0.0.1:{server.Port}", $"[::1]:{server.Port}" })
            StringAssert.StartsWith(await Get(host), "HTTP/1.1 200 ", $"{host} is a loopback name.");
        foreach (var host in new[] { "evil.example", $"evil.example:{server.Port}", "localhost.evil.example", "127.0.0.1.evil.example", "[::2]" })
            StringAssert.StartsWith(await Get(host), "HTTP/1.1 403 ", $"{host} is not this server: a page on another site whose name was re-pointed at 127.0.0.1 must get nothing.");

        var upgrade = await RawExchangeAsync(server.Port, $"GET /ws HTTP/1.1\r\nHost: evil.example\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Protocol: dottui, dottui.token.{Token}\r\n\r\n");
        StringAssert.StartsWith(upgrade, "HTTP/1.1 403 ", "the right token does not make up for the wrong host.");
        Assert.IsTrue(server.Roots.IsEmpty, "no session started.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task AConfiguredHostListReplacesTheLoopbackNames()
    {
        await using var server = await ServerFixture.StartAsync(allowedHosts: ["tui.example"]);
        Task<string> Get(string host) => RawExchangeAsync(server.Port, $"GET / HTTP/1.1\r\nHost: {host}\r\n\r\n");

        StringAssert.StartsWith(await Get("tui.example"), "HTTP/1.1 200 ");
        StringAssert.StartsWith(await Get("TUI.example:8443"), "HTTP/1.1 200 ", "the name is compared without its port and without regard to case: a reverse proxy listens on its own port.");
        StringAssert.StartsWith(await Get("localhost"), "HTTP/1.1 403 ", "the list replaces the default names; it does not add to them.");
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task ListeningBeyondLoopbackNeedsTheHostsNamed()
    {
        // 192.0.2.1 is a documentation address (TEST-NET-1) that no machine has, so this test can never open a listener to the network:
        // a server that fails to refuse it fails to bind, with a SocketException and not the ArgumentException asked for here.
        var open = new DotTuiWebServerOptions { Endpoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 0) };
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => DotTuiWebServer.RunAsync(open, (_, _) => Task.CompletedTask, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => DotTuiWebServer.RunAsync(open with { AllowedHosts = [] }, (_, _) => Task.CompletedTask, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => DotTuiWebServer.RunAsync(new DotTuiWebServerOptions { Endpoint = new IPEndPoint(IPAddress.Loopback, 0), AllowedHosts = ["bad host/name"] }, (_, _) => Task.CompletedTask, CancellationToken.None));
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task InvalidOptionsAreRejectedBeforeListening()
    {
        static Task Run(DotTuiWebServerOptions options) => DotTuiWebServer.RunAsync(options with { Endpoint = new IPEndPoint(IPAddress.Loopback, 0) }, (_, _) => Task.CompletedTask, CancellationToken.None);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Run(new DotTuiWebServerOptions { MaxSessions = 0 }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Run(new DotTuiWebServerOptions { AccessToken = "" }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Run(new DotTuiWebServerOptions { AccessToken = "a&b#c" }));
    }

    [TestMethod]
    [TestCategory("acceptance:web-server")]
    public async Task WithoutAConfiguredTokenARandomOneIsGeneratedPerRun()
    {
        var uris = new List<Uri>();
        for (var i = 0; i < 2; i++)
        {
            using var stop = new CancellationTokenSource();
            var listening = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = DotTuiWebServer.RunAsync(new DotTuiWebServerOptions { Endpoint = new IPEndPoint(IPAddress.Loopback, 0), Listening = u => listening.TrySetResult(u) }, (_, _) => Task.CompletedTask, stop.Token);
            uris.Add(await listening.Task.WaitAsync(Timeout));
            await stop.CancelAsync();
            await run.WaitAsync(Timeout);
        }

        Assert.AreEqual(64, uris[0].Fragment.Length - 1, "32 random bytes as hex.");
        Assert.IsTrue(uris[0].Fragment.Skip(1).All(Uri.IsHexDigit));
        Assert.AreNotEqual(uris[0].Fragment, uris[1].Fragment);
    }
}
