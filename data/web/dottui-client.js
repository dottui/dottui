// DotTui browser client: bridges an xterm.js terminal to DotTuiWebServer's WebSocket endpoint.
// Terminal bytes travel as binary frames in both directions; the only text frames sent are resize messages.
(() => {
  "use strict";

  const encoder = new TextEncoder();
  const decoder = new TextDecoder();
  const token = decodeURIComponent(location.hash.slice(1));
  const term = new Terminal({
    allowProposedApi: true,
    cursorBlink: false,
    fontFamily: "ui-monospace, Menlo, Consolas, 'DejaVu Sans Mono', monospace",
    fontSize: 14,
    scrollback: 0,
  });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  term.open(document.getElementById("terminal"));

  if (!token) {
    term.write("No access token: open the full URL printed by the server, including the #token part.\r\n");
    return;
  }

  const scheme = location.protocol === "https:" ? "wss:" : "ws:";
  // The token goes in a subprotocol entry, not the URL: request lines end up in proxy and access logs.
  const socket = new WebSocket(`${scheme}//${location.host}/ws`, ["dottui", `dottui.token.${token}`]);
  socket.binaryType = "arraybuffer";

  const sendBytes = (bytes) => { if (socket.readyState === WebSocket.OPEN) socket.send(bytes); };
  const sendSize = () => {
    if (socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ type: "resize", cols: term.cols, rows: term.rows }));
  };

  socket.onopen = () => {
    fit.fit();
    sendSize();
    term.focus();
  };
  socket.onmessage = (event) => {
    term.write(typeof event.data === "string" ? event.data : new Uint8Array(event.data));
  };
  socket.onclose = (event) => {
    term.write(`\x1b[0m\x1b[?25h\r\n[connection closed${event.code ? ` (${event.code})` : ""}]\r\n`);
    term.options.disableStdin = true;
  };

  term.onData((text) => sendBytes(encoder.encode(text)));
  term.onBinary((text) => sendBytes(Uint8Array.from(text, (c) => c.charCodeAt(0))));
  term.onResize(sendSize);
  term.onTitleChange((title) => { document.title = title || "DotTui"; });

  // OSC 52 clipboard write (the terminal-side half of DotTui's clipboard). Reads ("?") are never answered.
  term.parser.registerOscHandler(52, (data) => {
    const separator = data.indexOf(";");
    const payload = separator < 0 ? "" : data.slice(separator + 1);
    if (payload && payload !== "?" && navigator.clipboard) {
      try {
        const text = decoder.decode(Uint8Array.from(atob(payload), (c) => c.charCodeAt(0)));
        navigator.clipboard.writeText(text).catch(() => {});
      } catch { /* malformed base64 */ }
    }
    return true;
  });

  window.addEventListener("resize", () => fit.fit());
})();
