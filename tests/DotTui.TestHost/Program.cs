// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DotTui;
using DotTui.Widgets;

// Real TestHost scenario for PTY/ConPTY fixtures: runs an actual
// DotTui Application against the real terminal it inherited (the PTY slave a native launcher
// dup2'd onto fd 0/1/2), so entering/restoring raw mode, real input parsing and real rendering all
// happen exactly as they would for an end user. Optionally reports readiness/observed-input/state/
// exiting telemetry over a loopback TCP control channel, authenticated by a per-test token passed
// through an environment variable - never
// multiplexed into the terminal's own presentation bytes.

var controlPortText = Environment.GetEnvironmentVariable("DOTTUI_TESTHOST_CONTROL_PORT");
var controlToken = Environment.GetEnvironmentVariable("DOTTUI_TESTHOST_CONTROL_TOKEN") ?? "";

StreamWriter? controlWriter = null;
TcpClient? controlClient = null;

if (controlPortText is not null && int.TryParse(controlPortText, out var controlPort))
{
    controlClient = new TcpClient();
    using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // readiness deadline
    await controlClient.ConnectAsync(IPAddress.Loopback, controlPort, connectCts.Token);
    controlWriter = new StreamWriter(controlClient.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
}

// Written field by field with Utf8JsonWriter rather than reflected from anonymous objects, so the host
// stays trim- and native-AOT-safe (native.yml publishes it with PublishAot); the JSON is unchanged.
void SendControl(string type, params ReadOnlySpan<(string Name, object? Value)> fields)
{
    if (controlWriter is null) return;
    var buffer = new ArrayBufferWriter<byte>();
    using (var json = new Utf8JsonWriter(buffer))
    {
        json.WriteStartObject();
        json.WriteString("token", controlToken);
        json.WriteString("type", type);
        foreach (var (name, value) in fields)
        {
            switch (value)
            {
                case null: json.WriteNull(name); break;
                case int number: json.WriteNumber(name, number); break;
                case string text: json.WriteString(name, text); break;
                default: throw new InvalidOperationException($"Unsupported control field type {value.GetType().Name} for '{name}'.");
            }
        }
        json.WriteEndObject();
    }
    var line = Encoding.UTF8.GetString(buffer.WrittenSpan);
    lock (controlWriter) controlWriter.WriteLine(line);
}

var root = new TestHostRoot(
    onReady: (width, height) => SendControl("ready", ("width", width), ("height", height)),
    onInput: (key, text, modifiers, keyCount) => SendControl("input", ("key", key), ("text", text), ("modifiers", modifiers), ("keyCount", keyCount)),
    onState: (keyCount, lastKey) => SendControl("state", ("keyCount", keyCount), ("lastKey", lastKey)));

var exitCode = 0;
try
{
    await using var app = new Application(new ApplicationOptions { TerminalOptions = TerminalOptionsFromEnvironment() });
    exitCode = await app.RunAsync(root);
}
finally
{
    SendControl("exiting", ("exitCode", exitCode));
    controlClient?.Dispose();
}

return exitCode;

// Optional keyboard-protocol scenario switches for the native PTY keyboard tests; unset means the library defaults.
static TerminalOptions TerminalOptionsFromEnvironment()
{
    var options = new TerminalOptions();
    if (int.TryParse(Environment.GetEnvironmentVariable("DOTTUI_TESTHOST_KITTY_FLAGS"), out var flags))
        options = options with { KittyKeyboardFlags = (KittyKeyboardFlags)flags };
    var drain = Environment.GetEnvironmentVariable("DOTTUI_TESTHOST_EXIT_DRAIN");
    if (drain == "none")
        options = options with { ExitInputDrain = ExitInputDrain.None };
    else if (int.TryParse(drain, out var idleMilliseconds))
        options = options with { ExitInputDrain = new ExitInputDrain(TimeSpan.FromMilliseconds(idleMilliseconds * 5L), TimeSpan.FromMilliseconds(idleMilliseconds), true) };
    return options;
}

sealed class TestHostRoot : Component
{
    private readonly Action<int, int> _onReady;
    private readonly Action<string, string?, string, int> _onInput;
    private readonly Action<int, string> _onState;
    private Label? _label;
    private int _keyCount;
    private bool _readySent;

    public TestHostRoot(Action<int, int> onReady, Action<string, string?, string, int> onInput, Action<int, string> onState)
    {
        _onReady = onReady;
        _onInput = onInput;
        _onState = onState;
    }

    protected override Control CreateContent() => _label = new Label("DotTui TestHost ready (q or Ctrl+C exits)");

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        _keyCount++;
        _onInput(e.Key.ToString(), e.Text, e.Modifiers.ToString(), _keyCount);
        var last = e.Key == Key.Character ? e.Text ?? "" : e.Key.ToString();
        if (_label is not null) { _label.Text = $"keys={_keyCount} last={last}"; Invalidate(); }
        _onState(_keyCount, last);

        var isQuit = (e.Key == Key.Character && e.Text == "q") ||
                     (e.Key == Key.Character && e.Text == "\u0003") || // Ctrl+C as a literal control byte
                     (e.Key == Key.Character && e.Text == "c" && e.Modifiers.HasFlag(KeyModifiers.Control));
        if (e.Key == Key.Character && e.Text == "z" && e.Modifiers.HasFlag(KeyModifiers.Control)) { _ = SuspendProcessAsync(); return true; }
        if (isQuit) { Application.RequestExit(0); return true; }
        return true;
    }

    // Ctrl+Z is a key in raw mode, so stopping the process is the application's job; the label proves the application is alive and repainted after the shell continued it.
    private async Task SuspendProcessAsync()
    {
        var stopped = await Application.SuspendProcessAsync();
        if (_label is not null) { _label.Text = $"RESUMED stopped={stopped}"; Invalidate(); } // upper case so the diff against "keys=… last=…" is one contiguous run
    }

    protected override void RenderCore(Frame frame)
    {
        base.RenderCore(frame);
        if (_readySent) return;
        _readySent = true;
        _onReady(frame.Buffer.Width, frame.Buffer.Height);
    }
}
