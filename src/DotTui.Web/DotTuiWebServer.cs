// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using DotTui.Terminal;

namespace DotTui.Web;

/// <summary>Serves a DotTui application to browsers: a tiny HTTP/1.1 server that hands out the embedded xterm.js page
/// and upgrades <c>/ws</c> to a WebSocket, running one session per connection over a <see cref="WebSocketTerminalTransport"/>.</summary>
/// <remarks>
/// <para>Security defaults: it listens on loopback only and answers only requests whose <c>Host</c> header names it
/// (<see cref="DotTuiWebServerOptions.AllowedHosts"/>; an endpoint that is not loopback must set it); the WebSocket upgrade needs the access token, offered as a subprotocol entry (compared in constant
/// time) and, when the browser sends an <c>Origin</c>, that origin's authority must equal the request's <c>Host</c>, which stops
/// other web pages from driving the terminal. There is no TLS; put a TLS-terminating reverse proxy in front for remote use
/// (and keep the <c>Host</c> header intact so the origin check still holds).</para>
/// <para>The parser is deliberately minimal: GET only, request head of at most 16 KiB, no request bodies, no keep-alive.</para>
/// </remarks>
public static class DotTuiWebServer
{
    private const int MaxHeaderBytes = 16 * 1024;
    /// <summary>Open connections allowed on top of <see cref="DotTuiWebServerOptions.MaxSessions"/> (asset fetches and handshakes in flight).</summary>
    private const int ExtraConnections = 64;
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(10);
    private static readonly TerminalSize InitialSize = new(80, 24);

    /// <summary>Listens until <paramref name="cancellationToken"/> is cancelled, running <paramref name="runSession"/> for every
    /// accepted browser connection and cancelling the sessions on shutdown. Returns normally once the listener and all sessions have stopped.</summary>
    /// <param name="options">Endpoint, token and limits.</param>
    /// <param name="runSession">Runs one application over the supplied transport (for example through <c>ApplicationOptions.TransportFactory</c>),
    /// returning when the session ends. The transport is disposed afterwards if the application has not already done so.</param>
    /// <param name="cancellationToken">Stops the server; also passed to every session.</param>
    /// <exception cref="ArgumentException"><paramref name="options"/> has an invalid <see cref="DotTuiWebServerOptions.MaxSessions"/> or <see cref="DotTuiWebServerOptions.AccessToken"/>.</exception>
    /// <exception cref="SocketException">The endpoint could not be bound.</exception>
    public static async Task RunAsync(DotTuiWebServerOptions options, Func<ITerminalTransport, CancellationToken, Task> runSession, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(runSession);
        ArgumentNullException.ThrowIfNull(options.Endpoint);
        if (options.MaxSessions < 1) throw new ArgumentException("MaxSessions must be at least 1.", nameof(options));
        var token = options.AccessToken ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        if (token.Length == 0 || !token.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~'))
            throw new ArgumentException("AccessToken must be non-empty and use only letters, digits and '-._~'.", nameof(options));

        var allowedHosts = ResolveAllowedHosts(options);

        var server = new Server(Encoding.UTF8.GetBytes(token), allowedHosts, options, runSession);
        var listener = new TcpListener(options.Endpoint);
        listener.Start();
        try
        {
            var bound = (IPEndPoint)listener.LocalEndpoint;
            var host = bound.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{bound.Address}]" : bound.Address.ToString();
            options.Listening?.Invoke(new Uri($"http://{host}:{bound.Port}/#{token}"));
            await server.AcceptLoopAsync(listener, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            listener.Stop();
            await server.DrainAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The subprotocol the browser client offers and the server selects.</summary>
    private const string Protocol = "dottui";
    /// <summary>The prefix of the second subprotocol entry the client offers, which carries the access token. The server never echoes it.</summary>
    private const string TokenProtocolPrefix = "dottui.token.";

    /// <summary>The host names requests may be addressed to: the configured list, or the loopback names for a loopback endpoint.</summary>
    /// <exception cref="ArgumentException">The endpoint is not loopback and no hosts are named, the list is empty, or an entry is not a host name.</exception>
    private static HashSet<string> ResolveAllowedHosts(DotTuiWebServerOptions options)
    {
        if (options.AllowedHosts is null)
        {
            if (!IPAddress.IsLoopback(options.Endpoint.Address))
                throw new ArgumentException("An Endpoint that is not loopback exposes the terminal to the network: name the hosts this server answers to in AllowedHosts.", nameof(options));
            return new HashSet<string>(["localhost", "127.0.0.1", "[::1]"], StringComparer.OrdinalIgnoreCase);
        }
        if (options.AllowedHosts.Count == 0) throw new ArgumentException("AllowedHosts must name at least one host.", nameof(options));
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in options.AllowedHosts)
        {
            var bracketed = host is ['[', .., ']'] && host.Length > 2 && host.AsSpan(1, host.Length - 2).IndexOfAnyExcept("0123456789abcdefABCDEF:.") < 0;
            var named = !string.IsNullOrEmpty(host) && host.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');
            if (!bracketed && !named) throw new ArgumentException("AllowedHosts entries are host names or addresses without a port, such as 'tui.example', '192.0.2.10' or '[::1]'.", nameof(options));
            hosts.Add(host);
        }
        return hosts;
    }

    /// <summary>The name in a <c>Host</c> header value, without its port, or null when the value is not a name with an optional numeric port.</summary>
    private static string? HostName(string hostHeader)
    {
        var value = hostHeader.Trim();
        int nameLength;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close < 0) return null;
            nameLength = close + 1;
        }
        else
        {
            var colon = value.IndexOf(':');
            nameLength = colon < 0 ? value.Length : colon;
        }
        var rest = value.AsSpan(nameLength);
        if (rest.Length != 0 && (rest[0] != ':' || rest.Length == 1 || rest[1..].IndexOfAnyExceptInRange('0', '9') >= 0)) return null;
        return nameLength == 0 ? null : value[..nameLength];
    }

    private sealed class Server(byte[] token, HashSet<string> allowedHosts, DotTuiWebServerOptions options, Func<ITerminalTransport, CancellationToken, Task> runSession)
    {
        private readonly ConcurrentDictionary<Task, byte> _connections = new();
        private int _pending;
        private int _sessions;

        public async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (SocketException) when (cancellationToken.IsCancellationRequested) { return; }
                catch (SocketException) { continue; } // the peer reset while queued: keep serving others
                if (Interlocked.Increment(ref _pending) > options.MaxSessions + ExtraConnections)
                {
                    Interlocked.Decrement(ref _pending);
                    client.Dispose();
                    continue;
                }
                var connection = Task.Run(() => HandleAsync(client, cancellationToken), CancellationToken.None);
                _connections.TryAdd(connection, 0);
                _ = connection.ContinueWith(t => _connections.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        public Task DrainAsync() => Task.WhenAll(_connections.Keys);

        private async Task HandleAsync(TcpClient client, CancellationToken serverToken)
        {
            using var owned = client;
            NetworkStream? stream = null;
            try
            {
                client.NoDelay = true;
                stream = client.GetStream();
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                headerTimeout.CancelAfter(HeaderTimeout);
                var request = await ReadRequestAsync(stream, headerTimeout.Token).ConfigureAwait(false);
                // A page on another site can point its own name at 127.0.0.1 and then talk to this server as "same origin". Its requests still
                // carry its own name in Host, so answering only to the names this server was given stops that, for assets and the socket alike.
                if (HostName(request.Headers["Host"]) is not { } hostName || !allowedHosts.Contains(hostName)) throw new RequestRejectedException(403, "Forbidden");
                if (request.Path == "/ws") await UpgradeAndRunAsync(stream, request, serverToken).ConfigureAwait(false);
                else await ServeAssetAsync(stream, request, serverToken).ConfigureAwait(false);
            }
            catch (RequestRejectedException e) when (stream is not null)
            {
                try
                {
                    await WriteResponseAsync(stream, e.Status, e.Reason, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(e.Reason), e.ExtraHeaders, serverToken).ConfigureAwait(false);
                    await LingeringCloseAsync(client, stream).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                // The peer went away or stalled mid-request, or the server is shutting down: nothing to report.
            }
            finally { Interlocked.Decrement(ref _pending); }
        }

        /// <summary>Half-closes the connection and discards what the client is still sending (briefly, and only a little), so that
        /// closing with unread data does not reset the connection and lose the error response we just wrote.</summary>
        private static async Task LingeringCloseAsync(TcpClient client, NetworkStream stream)
        {
            client.Client.Shutdown(SocketShutdown.Send);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var sink = new byte[4096];
            var total = 0;
            while (total < 64 * 1024)
            {
                var read = await stream.ReadAsync(sink, timeout.Token).ConfigureAwait(false);
                if (read == 0) return;
                total += read;
            }
        }

        private static async Task ServeAssetAsync(NetworkStream stream, RequestHead request, CancellationToken cancellationToken)
        {
            RequireBodylessGet(request);
            // "/index.html" is not an alias: one canonical URL keeps the surface small.
            if (!WebAssets.TryGet(request.Path, out var content, out var contentType)) throw new RequestRejectedException(404, "Not Found");
            var csp = request.Path == "/"
                ? "Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self' ws: wss:; img-src 'self' data:; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"
                : null;
            await WriteResponseAsync(stream, 200, "OK", contentType, content, csp, cancellationToken).ConfigureAwait(false);
        }

        private async Task UpgradeAndRunAsync(NetworkStream stream, RequestHead request, CancellationToken serverToken)
        {
            RequireBodylessGet(request);
            if (!request.Headers.TryGetValue("Upgrade", out var upgrade) || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase)
                || !request.Headers.TryGetValue("Connection", out var connection) || !HasToken(connection, "upgrade")
                || !request.Headers.TryGetValue("Sec-WebSocket-Key", out var key) || !IsValidKey(key))
                throw new RequestRejectedException(400, "Bad Request");
            if (!request.Headers.TryGetValue("Sec-WebSocket-Version", out var version) || version != "13")
                throw new RequestRejectedException(426, "Upgrade Required", "Sec-WebSocket-Version: 13");
            if (request.LeftoverBytes != 0) throw new RequestRejectedException(400, "Bad Request");

            // The token travels as a subprotocol entry, not in the URL: a request line is what proxies and access logs record.
            if (!request.Headers.TryGetValue("Sec-WebSocket-Protocol", out var offered) || !OffersProtocolAndToken(offered))
                throw new RequestRejectedException(403, "Forbidden");
            if (request.Headers.TryGetValue("Origin", out var origin) && !OriginMatchesHost(origin, request.Headers["Host"]))
                throw new RequestRejectedException(403, "Forbidden");

            if (Interlocked.Increment(ref _sessions) > options.MaxSessions)
            {
                Interlocked.Decrement(ref _sessions);
                throw new RequestRejectedException(503, "Service Unavailable", "Retry-After: 5");
            }
            WebSocketTerminalTransport? transport = null;
            WebSocket? socket = null;
            try
            {
#pragma warning disable CA5350 // SHA-1 is mandated by RFC 6455 for the handshake accept value; it is not used for security here.
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
#pragma warning restore CA5350
                var response = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\nSec-WebSocket-Protocol: {Protocol}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), serverToken).ConfigureAwait(false);
                await stream.FlushAsync(serverToken).ConfigureAwait(false);

                socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
                transport = new WebSocketTerminalTransport(socket, InitialSize);
                await runSession(transport, serverToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (serverToken.IsCancellationRequested) { }
            catch (Exception e) when (socket is { State: not WebSocketState.Open } && e is IOException or WebSocketException or ObjectDisposedException)
            {
                // The browser closed the tab while the application was drawing.
            }
            catch (Exception e)
            {
                try { options.SessionFaulted?.Invoke(e); }
                catch (Exception callback) when (callback is not OutOfMemoryException) { }
            }
            finally
            {
                if (transport is not null) await transport.DisposeAsync().ConfigureAwait(false);
                else socket?.Dispose();
                Interlocked.Decrement(ref _sessions);
            }
        }

        /// <summary>True when the offered subprotocols include the protocol name and an entry carrying the access token (compared in constant time).</summary>
        private bool OffersProtocolAndToken(string offered)
        {
            bool protocol = false, authorised = false;
            foreach (var part in offered.Split(','))
            {
                var entry = part.Trim();
                if (entry == Protocol) protocol = true;
                else if (entry.StartsWith(TokenProtocolPrefix, StringComparison.Ordinal))
                    authorised |= CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(entry[TokenProtocolPrefix.Length..]), token);
            }
            return protocol && authorised;
        }

        private static bool HasToken(string headerValue, string token)
        {
            foreach (var part in headerValue.Split(','))
                if (part.Trim().Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsValidKey(string key)
        {
            Span<byte> decoded = stackalloc byte[16];
            return key.Length == 24 && Convert.TryFromBase64String(key, decoded, out var written) && written == 16;
        }

        /// <summary>True when the origin's scheme-aware authority (host plus any non-default port) equals the <c>Host</c> header's.</summary>
        private static bool OriginMatchesHost(string origin, string host)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) || originUri.Scheme is not ("http" or "https")) return false;
            if (!Uri.TryCreate($"{originUri.Scheme}://{host}", UriKind.Absolute, out var hostUri)) return false;
            return originUri.Authority.Equals(hostUri.Authority, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class RequestRejectedException(int status, string reason, string? extraHeaders = null) : Exception(reason)
    {
        public int Status { get; } = status;
        public string Reason { get; } = reason;
        public string? ExtraHeaders { get; } = extraHeaders;
    }

    private sealed record RequestHead(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers, int LeftoverBytes)
    {
        public bool HasBody => Headers.ContainsKey("Transfer-Encoding") || (Headers.TryGetValue("Content-Length", out var length) && length != "0");
    }

    /// <summary>Only GET is served, and request bodies are never read, so a GET that announces one is refused.</summary>
    private static void RequireBodylessGet(RequestHead request)
    {
        if (request.Method != "GET") throw new RequestRejectedException(405, "Method Not Allowed", "Allow: GET");
        if (request.HasBody) throw new RequestRejectedException(400, "Bad Request");
    }

    private static async Task<RequestHead> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        int end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (length == buffer.Length) throw new RequestRejectedException(400, "Bad Request");
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0) throw new IOException("The client closed the connection before sending a request.");
            length += read;
        }
        foreach (var b in buffer.AsSpan(0, end))
            if (b >= 0x80 || (b < 0x20 && b is not ((byte)'\r' or (byte)'\n' or (byte)'\t'))) throw new RequestRejectedException(400, "Bad Request");

        var lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || requestLine[0].Length == 0 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            throw new RequestRejectedException(400, "Bad Request");
        var target = requestLine[1];
        if (target.Length == 0 || target[0] != '/' || target.Contains('#')) throw new RequestRejectedException(400, "Bad Request");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':');
            if (colon <= 0 || line.Contains('\r') || line.Contains('\n') || line[0] is ' ' or '\t' || line.AsSpan(0, colon).ContainsAny(' ', '\t'))
                throw new RequestRejectedException(400, "Bad Request");
            if (!headers.TryAdd(line[..colon], line[(colon + 1)..].Trim(' ', '\t'))) throw new RequestRejectedException(400, "Bad Request");
        }
        if (!headers.ContainsKey("Host")) throw new RequestRejectedException(400, "Bad Request");

        var question = target.IndexOf('?');
        var path = question < 0 ? target : target[..question];
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        if (question >= 0)
        {
            foreach (var pair in target[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                var name = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
                query.TryAdd(name, equals < 0 ? "" : Uri.UnescapeDataString(pair[(equals + 1)..]));
            }
        }
        return new RequestHead(requestLine[0], path, query, headers, length - (end + 4));
    }

    private static async Task WriteResponseAsync(Stream stream, int status, string reason, string contentType, ReadOnlyMemory<byte> body, string? extraHeader, CancellationToken cancellationToken)
    {
        var head = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
            .Append("Content-Type: ").Append(contentType).Append("\r\n")
            .Append("Content-Length: ").Append(body.Length).Append("\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Referrer-Policy: no-referrer\r\n")
            .Append("Connection: close\r\n");
        if (extraHeader is not null) head.Append(extraHeader).Append("\r\n");
        head.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
