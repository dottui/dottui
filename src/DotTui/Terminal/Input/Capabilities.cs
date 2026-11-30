// SPDX-License-Identifier: MIT

using System.Text;
namespace DotTui.Terminal;
/// <summary>Outcome of a clipboard read/write request.</summary>
public enum ClipboardStatus
{
    /// <summary>The operation completed and, for a read, returned text.</summary>
    Success,
    /// <summary>No clipboard content is available (e.g. nothing has been written yet).</summary>
    Unavailable,
    /// <summary>The clipboard operation was refused (e.g. by host policy).</summary>
    Denied,
    /// <summary>The text exceeded the clipboard's size limit and was rejected.</summary>
    TooLarge,
    /// <summary>The operation did not complete within its allotted time.</summary>
    Timeout,
}
/// <summary>The result of a clipboard operation.</summary>
/// <param name="Status">The outcome of the operation.</param>
/// <param name="Text">The clipboard text on a successful read; otherwise null.</param>
public readonly record struct ClipboardResult(ClipboardStatus Status, string? Text = null);
/// <summary>Local read/write access to clipboard text. <see cref="LocalClipboard"/> is the only shipped
/// implementation; it is never wired to the host OS clipboard automatically.</summary>
public interface IClipboard
{
    /// <summary>Writes <paramref name="text"/> as the current clipboard content.</summary>
    ValueTask<ClipboardResult> WriteTextAsync(string text, CancellationToken cancellationToken = default);
    /// <summary>Reads the current clipboard content.</summary>
    ValueTask<ClipboardResult> ReadTextAsync(CancellationToken cancellationToken = default);
}
/// <summary>In-process <see cref="IClipboard"/> backed by a single held string; never touches the host
/// OS clipboard or OSC 52.</summary>
public sealed class LocalClipboard : IClipboard
{
    private string? _text;
    /// <summary>Stores <paramref name="text"/>, rejecting it with <see cref="ClipboardStatus.TooLarge"/>
    /// if it exceeds 1 MiB of UTF-8.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public ValueTask<ClipboardResult> WriteTextAsync(string text, CancellationToken cancellationToken = default) { ArgumentNullException.ThrowIfNull(text); if (Encoding.UTF8.GetByteCount(text) > 1_048_576) return ValueTask.FromResult(new ClipboardResult(ClipboardStatus.TooLarge)); _text = text; return ValueTask.FromResult(new ClipboardResult(ClipboardStatus.Success)); }
    /// <summary>Returns the most recently stored text, or <see cref="ClipboardStatus.Unavailable"/> if none has been written.</summary>
    public ValueTask<ClipboardResult> ReadTextAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(_text is null ? new ClipboardResult(ClipboardStatus.Unavailable) : new ClipboardResult(ClipboardStatus.Success, _text));
}
/// <summary>An <see cref="IClipboard"/> that keeps a local copy and mirrors writes to the host terminal's clipboard with OSC 52.
/// Reads from the host clipboard only happen when explicitly allowed (<see cref="ApplicationOptions.AllowClipboardRead"/>); the
/// startup probes never touch the clipboard. Created by <see cref="Application"/>; read it from <see cref="Application.Clipboard"/>.</summary>
public sealed class TerminalClipboard : IClipboard
{
    private const int MaxBytes = 1_048_576;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);
    private readonly Func<TerminalSession?> _session;
    private readonly Dispatcher _dispatcher;
    private readonly bool _allowRead;
    private readonly LocalClipboard _local = new();

    internal TerminalClipboard(Func<TerminalSession?> session, Dispatcher dispatcher, bool allowRead)
    {
        _session = session;
        _dispatcher = dispatcher;
        _allowRead = allowRead;
    }

    private static bool CanReachHost(TerminalSession? session) =>
        session is { IsInteractive: true } && session.Capabilities.Terminal is not (TerminalKind.AppleTerminal or TerminalKind.LinuxConsole);

    /// <summary>Stores <paramref name="text"/> locally and, on a terminal that supports OSC 52, sends it to the host clipboard.
    /// Text over 1 MiB of UTF-8 is rejected with <see cref="ClipboardStatus.TooLarge"/> and nothing is sent. Apple Terminal, the Linux
    /// console and plain output never receive the escape sequence.</summary>
    /// <param name="text">The text to copy.</param>
    /// <param name="cancellationToken">Cancels the write to the terminal.</param>
    /// <returns>Success once the text is stored locally (and sent, where supported).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public async ValueTask<ClipboardResult> WriteTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var utf8 = Encoding.UTF8.GetBytes(text);
        if (utf8.Length > MaxBytes) return new ClipboardResult(ClipboardStatus.TooLarge);
        await _local.WriteTextAsync(text, cancellationToken);
        var session = _session();
        if (CanReachHost(session))
        {
            var sequence = Encoding.ASCII.GetBytes($"\x1b]52;c;{Convert.ToBase64String(utf8)}\x1b\\");
            try { await _dispatcher.InvokeAsync(() => session!.WriteControlAsync(sequence, cancellationToken), cancellationToken); }
            catch (ObjectDisposedException) { /* the session closed: the local copy stands */ }
        }
        return new ClipboardResult(ClipboardStatus.Success);
    }

    /// <summary>Reads the clipboard. With <see cref="ApplicationOptions.AllowClipboardRead"/> set, asks the host terminal with OSC 52 and waits up to one second
    /// for its reply (<see cref="ClipboardStatus.Timeout"/> otherwise); without it, or where the terminal cannot answer, returns the local copy.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The clipboard text, or why there is none.</returns>
    public async ValueTask<ClipboardResult> ReadTextAsync(CancellationToken cancellationToken = default)
    {
        var session = _session();
        if (!_allowRead || !CanReachHost(session)) return await _local.ReadTextAsync(cancellationToken);
        string? text = null;
        var timedOut = false;
        try
        {
            await _dispatcher.InvokeAsync(async () =>
            {
                try { text = await session!.ReadClipboardAsync(ReadTimeout, cancellationToken); }
                catch (TimeoutException) { timedOut = true; }
            }, cancellationToken);
        }
        catch (ObjectDisposedException) { return await _local.ReadTextAsync(cancellationToken); }
        if (timedOut) return new ClipboardResult(ClipboardStatus.Timeout);
        return text is null ? new ClipboardResult(ClipboardStatus.Unavailable) : new ClipboardResult(ClipboardStatus.Success, text);
    }
}
/// <summary>Identifies which outstanding capability-negotiation query a <see cref="CapabilityReply"/> answers.</summary>
public enum CapabilityReplyKind
{
    /// <summary>Reply to the DA1 (primary device attributes) query.</summary>
    PrimaryDeviceAttributes,
    /// <summary>Reply to the DA2 (secondary device attributes) query.</summary>
    SecondaryDeviceAttributes,
    /// <summary>Reply to a DECRQM report-mode query (e.g. synchronized-output mode 2026).</summary>
    DecReportMode,
    /// <summary>Reply to the Kitty keyboard protocol flags query.</summary>
    KittyKeyboardFlags,
    /// <summary>Reply to the cell-size query (<c>CSI 16 t</c>, answered as <c>CSI 6 ; height ; width t</c>).</summary>
    PixelGeometry,
    /// <summary>The contents of the host clipboard, as base64, in reply to an OSC 52 read request; only accepted while a read is outstanding.</summary>
    ClipboardContents,
    /// <summary>Reply to the XTVERSION query (<c>DCS &gt; | name(version) ST</c>); the raw text is the name and version.</summary>
    TerminalVersion,
    /// <summary>Reply to the OSC 10 default-foreground query; the raw text is <c>rgb:RRRR/GGGG/BBBB</c>.</summary>
    DefaultForeground,
    /// <summary>Reply to the OSC 11 default-background query; the raw text is <c>rgb:RRRR/GGGG/BBBB</c>.</summary>
    DefaultBackground,
    /// <summary>An unsolicited or requested colour-scheme report (<c>CSI ? 997 ; 1|2 n</c>); the raw text is <c>1</c> (dark) or <c>2</c> (light).</summary>
    ColorSchemeReport,
    /// <summary>Reply to an OSC 4 palette query (<see cref="TerminalSession.QueryPalette"/>); the raw text is <c>N;</c> followed by the colour, for example <c>1;rgb:cccc/0000/0000</c>.</summary>
    PaletteColor,
}

/// <summary>A parsed capability-negotiation reply from the terminal, correlated by <see cref="CapabilityNegotiator.OnReply"/>.</summary>
public sealed record CapabilityReply(CapabilityReplyKind Kind, string RawParams);

/// <summary>Correlates outbound capability-probe writes with inbound <see cref="CapabilityReply"/> events and
/// resolves each <see cref="TerminalCapabilities"/> field to <see cref="CapabilityState.Supported"/>,
/// <see cref="CapabilityState.Unsupported"/>, or the baseline's value if no reply ever arrives.</summary>
public sealed class CapabilityNegotiator
{
    private readonly TerminalCapabilities _baseline;
    private TerminalCapabilities _negotiated = new();
    private readonly HashSet<CapabilityReplyKind> _received = [];
    internal const int PaletteSize = 16;

    /// <summary>Creates a negotiator with the given fallback capabilities, used by <see cref="Apply"/> for
    /// values a reply never resolves.</summary>
    public CapabilityNegotiator(TerminalCapabilities? baseline = null)
    {
        _baseline = baseline ?? new();
        _negotiated = new TerminalCapabilities { Terminal = _baseline.Terminal };
    }
    /// <summary>The capability set negotiated so far.</summary>
    public TerminalCapabilities Capabilities => _negotiated;

    /// <summary>Every query is bounded/self-terminating; none of these probe or grant clipboard access.</summary>
    public static IReadOnlyList<byte[]> BuildQueries() =>
    [
        "\x1b[>c"u8.ToArray(),          // DA2: secondary device attributes
        "\x1b[?2026$p"u8.ToArray(),     // DECRQM: synchronized-output mode (2026)
        "\x1b[?u"u8.ToArray(),          // Kitty keyboard protocol flags query
        "\x1b[16t"u8.ToArray(),         // cell size in pixels (not 14t, which reports the whole text area)
        "\x1b[?2027$p"u8.ToArray(),     // DECRQM: grapheme clustering
        "\x1b[?2031$p"u8.ToArray(),     // DECRQM: colour-scheme reports
        "\x1b[?1016$p"u8.ToArray(),     // DECRQM: SGR-pixel mouse
        "\x1b[?2004$p"u8.ToArray(),     // DECRQM: bracketed paste
        "\x1b[>0q"u8.ToArray(),         // XTVERSION
        "\x1b]10;?\x1b\\"u8.ToArray(),  // default foreground
        "\x1b]11;?\x1b\\"u8.ToArray(),  // default background
        "\x1b[c"u8.ToArray(),           // DA1: primary device attributes; last, so its reply says no more replies are coming (see OnReply)
    ];

    /// <summary>Correlates a parsed reply against its outstanding query and folds it into the
    /// negotiated capability set. Idempotent per <see cref="CapabilityReplyKind"/>.</summary>
    public bool OnReply(CapabilityReply reply)
    {
        _received.Add(reply.Kind);
        switch (reply.Kind)
        {
            case CapabilityReplyKind.PrimaryDeviceAttributes:
                // DA1 is the last query, so on a terminal that answers in order its reply arrives after every other reply: a terminal
                // that has not answered the Kitty query by now never will. xterm and tmux are then the ones that can take modifyOtherKeys.
                var kittyAnswered = _received.Contains(CapabilityReplyKind.KittyKeyboardFlags);
                _negotiated = _negotiated with
                {
                    KittyKeyboard = kittyAnswered ? _negotiated.KittyKeyboard : CapabilityState.Unsupported,
                    ModifyOtherKeys = kittyAnswered ? CapabilityState.Unsupported : CapabilityState.Supported,
                };
                return true;
            case CapabilityReplyKind.SecondaryDeviceAttributes:
                // A reply of any shape proves the terminal answers DA queries at all; specific
                // feature bits are not portably encoded here, so this only confirms liveness.
                return true;
            case CapabilityReplyKind.KittyKeyboardFlags:
                _negotiated = _negotiated with { KittyKeyboard = CapabilityState.Supported };
                return true;
            case CapabilityReplyKind.PixelGeometry:
                // Only "6 ; height ; width" is a cell size. A "4 ; ..." text-area reply is window-sized and
                // would make every pixel layer thousands of times too large.
                var parts = reply.RawParams.Split(';');
                if (parts.Length == 3 && parts[0] == "6" && int.TryParse(parts[1], out var height) && int.TryParse(parts[2], out var width) && height > 0 && width > 0)
                    _negotiated = _negotiated with { CellPixelWidth = width, CellPixelHeight = height };
                return true;
            case CapabilityReplyKind.DecReportMode:
                return ApplyDecReport(reply.RawParams);
            case CapabilityReplyKind.TerminalVersion:
                {
                    var kind = KindFromVersion(reply.RawParams);
                    _negotiated = _negotiated with { TerminalVersion = reply.RawParams, Terminal = kind != TerminalKind.Unknown ? kind : _negotiated.Terminal };
                    return true;
                }
            case CapabilityReplyKind.DefaultForeground:
                if (!TryParseOscColor(reply.RawParams, out var fg)) return false;
                _negotiated = _negotiated with { DefaultForeground = fg };
                return true;
            case CapabilityReplyKind.DefaultBackground:
                if (!TryParseOscColor(reply.RawParams, out var bg)) return false;
                _negotiated = _negotiated with { DefaultBackground = bg, Scheme = bg.RelativeLuminance() < 0.5 ? ColorScheme.Dark : ColorScheme.Light };
                return true;
            case CapabilityReplyKind.PaletteColor:
                {
                    // "N;colour": only indexes 0-15 are tracked. Each reply copies the list, so a TerminalCapabilities already handed out never changes.
                    var separator = reply.RawParams.IndexOf(';');
                    if (separator < 1 || !int.TryParse(reply.RawParams.AsSpan(0, separator), System.Globalization.NumberStyles.None, null, out var index) || index >= PaletteSize) return false;
                    if (!TryParseOscColor(reply.RawParams[(separator + 1)..], out var entry)) return false;
                    var palette = new Color?[PaletteSize];
                    if (_negotiated.Palette is { } previous) for (var i = 0; i < PaletteSize; i++) palette[i] = previous[i];
                    palette[index] = entry;
                    _negotiated = _negotiated with { Palette = Array.AsReadOnly(palette) };
                    return true;
                }
            case CapabilityReplyKind.ColorSchemeReport:
                if (reply.RawParams is not ("1" or "2")) return false;
                _negotiated = _negotiated with { Scheme = reply.RawParams == "1" ? ColorScheme.Dark : ColorScheme.Light };
                return true;
            default:
                return false;
        }
    }

    private bool ApplyDecReport(string raw)
    {
        var parts = raw.Split(';');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var mode) || !int.TryParse(parts[1], out var value)) return true;
        var state = value is 1 or 2 ? CapabilityState.Supported : value is 0 or 4 ? CapabilityState.Unsupported : CapabilityState.Unknown;
        if (state == CapabilityState.Unknown) return true;
        _negotiated = mode switch
        {
            2026 => _negotiated with { SynchronizedOutput = state },
            2027 => _negotiated with { GraphemeClustering = state },
            2031 => _negotiated with { ThemeReports = state },
            1016 => _negotiated with { PixelMouse = state },
            2004 => _negotiated with { BracketedPaste = state },
            _ => _negotiated,
        };
        return true;
    }

    private static TerminalKind KindFromVersion(string text)
    {
        static bool Starts(string t, string prefix) => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        if (Starts(text, "xterm.js")) return TerminalKind.XtermJs;
        if (Starts(text, "kitty")) return TerminalKind.Kitty;
        if (Starts(text, "WezTerm")) return TerminalKind.WezTerm;
        if (Starts(text, "ghostty")) return TerminalKind.Ghostty;
        if (Starts(text, "iTerm2")) return TerminalKind.ITerm2;
        if (Starts(text, "foot")) return TerminalKind.Foot;
        if (Starts(text, "xterm")) return TerminalKind.Xterm;
        if (Starts(text, "tmux")) return TerminalKind.Tmux;
        return TerminalKind.Unknown;
    }

    // Parses an OSC colour value as pi's parseOscColorValue does: "rgb:R/G/B" or "rgba:R/G/B/A" with 1-4 hex digits per channel (alpha is ignored),
    // "#rrggbb", or "#rrrrggggbbbb"; every channel is scaled to 8 bits.
    private static bool TryParseOscColor(string text, out Color color)
    {
        color = default;
        var value = text.AsSpan().Trim();
        Span<byte> rgb = stackalloc byte[3];
        if (value.StartsWith("#", StringComparison.Ordinal))
        {
            var digits = value[1..];
            if (digits.Length is not (6 or 12)) return false;
            var width = digits.Length / 3;
            for (var i = 0; i < 3; i++)
                if (!TryScaleChannel(digits.Slice(i * width, width), out rgb[i])) return false;
        }
        else
        {
            if (value.StartsWith("rgba:", StringComparison.OrdinalIgnoreCase)) value = value[5..];
            else if (value.StartsWith("rgb:", StringComparison.OrdinalIgnoreCase)) value = value[4..];
            else return false;
            for (var i = 0; i < 3; i++)
            {
                var slash = value.IndexOf('/');
                if (slash < 0 && i < 2) return false;
                var channel = slash < 0 ? value : value[..slash];
                if (!TryScaleChannel(channel, out rgb[i])) return false;
                if (slash >= 0) value = value[(slash + 1)..];
            }
        }
        color = Color.Rgb(rgb[0], rgb[1], rgb[2]);
        return true;
    }

    private static bool TryScaleChannel(ReadOnlySpan<char> hex, out byte channel)
    {
        channel = 0;
        if (hex.Length is < 1 or > 4 || !int.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var v)) return false;
        var max = (1 << (4 * hex.Length)) - 1;
        channel = (byte)((v * 255 + max / 2) / max);
        return true;
    }

    /// <summary>True once every query kind this negotiator sent has produced a reply (or the caller's
    /// negotiation-timeout window has elapsed, at which point unresolved capabilities default to
    /// <see cref="CapabilityState.Unsupported"/> via <see cref="Complete"/>).</summary>
    public bool NegotiationComplete => _received.Count >= 3; // DA1/DA2 liveness + at least Kitty or geometry resolved


    /// <summary>Finalizes negotiation: any capability never confirmed by a reply falls back to
    /// Unsupported (never left Unknown/silently treated as supported).</summary>
    public TerminalCapabilities Complete()
    {
        if (_negotiated.KittyKeyboard == CapabilityState.Unknown) _negotiated = _negotiated with { KittyKeyboard = CapabilityState.Unsupported };
        return Apply(_negotiated);
    }

    /// <summary>Merges <paramref name="negotiated"/> with the constructor's baseline: any capability
    /// <paramref name="negotiated"/> leaves <see cref="CapabilityState.Unknown"/> falls back to the
    /// baseline's value instead.</summary>
    public TerminalCapabilities Apply(TerminalCapabilities negotiated)
    {
        _negotiated = negotiated with
        {
            TrueColor = negotiated.TrueColor == CapabilityState.Unknown ? _baseline.TrueColor : negotiated.TrueColor,
            Mouse = negotiated.Mouse == CapabilityState.Unknown ? _baseline.Mouse : negotiated.Mouse,
        };
        return _negotiated;
    }

    /// <summary>Resolves a capability's effective value by precedence: an explicit application choice wins,
    /// then a negotiated result, then a hint, then <paramref name="baseline"/>.</summary>
    public static CapabilityState Resolve(CapabilityState explicitChoice, CapabilityState negotiated, CapabilityState hint, CapabilityState baseline = CapabilityState.Unsupported) =>
        explicitChoice != CapabilityState.Unknown ? explicitChoice : negotiated != CapabilityState.Unknown ? negotiated : hint != CapabilityState.Unknown ? hint : baseline;
}
