# Serving to a browser

> **Experimental.** `DotTui.Web` is marked `[Experimental("DOTTUI001")]` in this beta: its API may change without the notice the rest of the framework gets. Using it is a compile error until you opt in, with `<NoWarn>$(NoWarn);DOTTUI001</NoWarn>` in the project file or `#pragma warning disable DOTTUI001` in the file. See [Experimental packages](../installation.md#experimental-packages).

`DotTui.Web` runs a dotTUI application in a browser tab. The browser hosts an [xterm.js](https://xtermjs.org/) terminal; the application runs on the server and talks to it over a WebSocket. Nothing about the application changes: it still draws through a `TerminalSession`, it just gets a different `ITerminalTransport`.

Add a project reference to `src/DotTui.Web/DotTui.Web.csproj` (see [Installation](../installation.md)). The package has no NuGet dependencies: the xterm.js client is checked in unmodified under `data/web/xterm/` and embedded in the assembly.

## Quick start

```csharp
using System.Net;
using DotTui;
using DotTui.Web;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

await DotTuiWebServer.RunAsync(
    new DotTuiWebServerOptions
    {
        Listening = uri => Console.WriteLine($"Open {uri}"),
    },
    async (transport, cancellationToken) =>
    {
        await using var app = new Application(new ApplicationOptions
        {
            TransportFactory = (_, _) => ValueTask.FromResult(transport),
        });
        await app.RunAsync(new MyRoot(), cancellationToken);
    },
    stop.Token);
```

`runSession` is called once for every browser that connects, each on its own task, with a transport for that connection. Create a new `Application` and root control per call: sessions are independent. When the user closes the tab the transport reports end of input and `RunAsync` returns normally. When your application exits (for example `RequestExit`), the transport sends a normal WebSocket close and the browser shows "connection closed".

`Listening` receives `http://127.0.0.1:5280/#<token>`. Open that exact URL: the token after `#` is what authorises the WebSocket. Because it is in the fragment, the browser never sends it to the server in a request line or a `Referer` header. The page's script reads it and offers it to the WebSocket upgrade as a subprotocol entry (`Sec-WebSocket-Protocol: dottui, dottui.token.<token>`), so it does not appear in a URL that a proxy or an access log would record. The server selects `dottui` and never echoes the entry that carries the token.

The Gallery does exactly this:

```sh
dotnet run --project samples/DotTui.Gallery -- --serve
```

## Security defaults

The server gives a browser full control of a process, so the defaults are conservative.

| Default | Detail |
|---|---|
| Loopback only | `Endpoint` is `127.0.0.1:5280`. An endpoint that is not loopback is refused with `ArgumentException` unless `AllowedHosts` names the hosts the server answers to: listening on the network is something you ask for in so many words. |
| Host check | Every request, for a page as well as for the socket, must carry a `Host` header naming this server, otherwise `403`. With `AllowedHosts` unset the names are `localhost`, `127.0.0.1` and `[::1]`; a list you supply replaces them. Names are compared without the port and without regard to case. This stops a page on another site, whose name has been re-pointed at `127.0.0.1`, from being served as if it were yours (DNS rebinding). |
| Mandatory access token | `AccessToken` defaults to 32 random bytes as 64 hex characters, regenerated every `RunAsync` call. The WebSocket upgrade without the right token in its subprotocol offer is answered `403`; a `?token=` in the URL is ignored. The comparison is constant time. A token you supply must be non-empty and use only letters, digits and `-._~`. |
| Origin check | If the upgrade carries an `Origin` header (every browser sends one), its host and port must equal the request's `Host` header, otherwise `403`. This stops a web page on another origin from connecting to your local server. Clients that send no `Origin` (scripts, tests) still need the token. |
| Session limit | `MaxSessions` (default 8) caps concurrent WebSocket sessions. Further upgrades get `503`. |
| Minimal HTTP | GET only (`405` otherwise), request head at most 16 KiB, no request bodies, no keep-alive, `400` for anything malformed. Control messages from the browser are limited to 4 KiB. |
| Cache and framing | Every response is `Cache-Control: no-store`; the page is sent with a restrictive `Content-Security-Policy` and cannot be framed. |

**There is no TLS.** For anything beyond your own machine put a reverse proxy that terminates TLS in front of the server and keep the original `Host` header so the origin check still compares like with like. With nginx:

```nginx
location / {
    proxy_pass http://127.0.0.1:5280;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_read_timeout 1h;
}
```

The proxy passes the public name through in `Host`, so tell the server that name: `AllowedHosts = ["tui.example.com"]`. Without it every proxied request is answered `403`.

The browser then uses `wss://` automatically because the page was loaded over `https://`. Treat the token as a password: anyone holding the URL can run your application's commands.

## Colour

A session honours the usual colour rules, including `NO_COLOR`, using the *server* process's environment. If the server runs with `NO_COLOR` set, browser sessions will be monochrome; set `TerminalOptions.ColorMode` explicitly on the application to override it:

```csharp
new ApplicationOptions
{
    TransportFactory = (_, _) => ValueTask.FromResult(transport),
    TerminalOptions = new TerminalOptions { ColorMode = ColorMode.TrueColor },
}
```

xterm.js answers the device-attribute, mode (DECRQM, including synchronised output) and default foreground/background colour queries a session sends, so `Theme` auto-selection follows the browser terminal's background; it does not answer XTVERSION, so the terminal kind stays unidentified. It also supports bracketed paste. The page forwards OSC 52 clipboard writes to the browser clipboard (it needs a secure context, which `localhost` is) and never answers clipboard read requests, and it mirrors the window title into the tab title.

## Using the transport directly

`WebSocketTerminalTransport` is public so you can host the WebSocket yourself, for example in an ASP.NET Core endpoint, and still reuse the framing and resize handling:

```csharp
public sealed class WebSocketTerminalTransport : ITerminalTransport
{
    public WebSocketTerminalTransport(WebSocket socket, TerminalSize initialSize);
    // IsInteractive is always true; EnterAsync and ExitAsync do nothing.
}
```

- Binary frames carry terminal bytes in both directions (keyboard and mouse input to the application, rendered output to the browser).
- A client text frame is a JSON control message. `{"type":"resize","cols":N,"rows":M}` changes the size reported by `GetSize` (both between 1 and 1000); anything else is ignored. A text message over 4 KiB closes the socket with status 1009.
- A close frame, or the connection dropping, ends input; the session sees a closed terminal.
- Writes are serialised, so the session and any other writer never interleave frames.
- The transport takes ownership of the socket and disposes it. Disposing sends a normal close and waits up to a second for the browser's reply.

The wire protocol is deliberately tiny, so a different client (for example a native app, or `websocat` for debugging) only needs to speak binary frames and the one resize message.

## Notes

- Several sessions can run in one process because terminal ownership is only enforced for the real system terminal; a session over any other transport coexists freely.
- The vendored client is `@xterm/xterm` and `@xterm/addon-fit`, MIT licensed. The versions, upstream paths and SHA-256 hashes are recorded in `data/web/xterm/manifest.json` and checked by a test; the licence text is `data/web/xterm/LICENSE`.
- The server reports an exception that ends a session through `DotTuiWebServerOptions.SessionFaulted`, closes only that connection, and keeps serving. A browser simply disconnecting is not an error.
- Cancelling the token passed to `RunAsync` stops the listener, cancels every running session and returns once they have finished.
