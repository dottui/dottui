// SPDX-License-Identifier: MIT

using System.Net;

namespace DotTui.Web;

/// <summary>Settings for <see cref="DotTuiWebServer.RunAsync"/>. The defaults bind to loopback only and require
/// a freshly generated access token; there is no TLS, so put a reverse proxy in front for anything remote.</summary>
public sealed record DotTuiWebServerOptions
{
    /// <summary>The address and port to listen on. Defaults to <c>127.0.0.1:5280</c>; port 0 picks a free port (see <see cref="Listening"/>).
    /// Binding anything other than loopback exposes the terminal to the network: pair it with a TLS-terminating reverse proxy.</summary>
    public IPEndPoint Endpoint { get; init; } = new(IPAddress.Loopback, 5280);

    /// <summary>The secret a WebSocket client must present, as the subprotocol entry <c>dottui.token.&lt;token&gt;</c> beside <c>dottui</c>. It is never read from the URL. Null generates 32 random bytes as 64 hex characters
    /// for each <see cref="DotTuiWebServer.RunAsync"/> call. A supplied value must be non-empty and use only letters, digits and <c>-._~</c>.</summary>
    public string? AccessToken { get; init; }

    /// <summary>The host names this server answers to, without ports: every request whose <c>Host</c> header names anything else is refused with HTTP 403.
    /// Null allows the loopback names (<c>localhost</c>, <c>127.0.0.1</c> and <c>[::1]</c>). A list replaces them. An <see cref="Endpoint"/> that is not loopback needs a list.</summary>
    public IReadOnlyList<string>? AllowedHosts { get; init; }

    /// <summary>The most WebSocket sessions running at once; further upgrades are refused with HTTP 503. Defaults to 8.</summary>
    public int MaxSessions { get; init; } = 8;

    /// <summary>Called once, after the listener is bound, with <c>http://&lt;endpoint&gt;/#&lt;token&gt;</c>: the URL to open in a browser.
    /// The token is in the fragment, so browsers never send it to the server or in a <c>Referer</c> header.</summary>
    public Action<Uri>? Listening { get; init; }

    /// <summary>Called with each exception that ends a session, other than the client simply disconnecting. The session's socket is
    /// closed; other sessions are unaffected. Null discards them.</summary>
    public Action<Exception>? SessionFaulted { get; init; }
}
