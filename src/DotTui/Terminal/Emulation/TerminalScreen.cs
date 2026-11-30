// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Text;

namespace DotTui.Terminal.Emulation;

using DotTui;
using DotTui.Terminal.Pty;

/// <summary>Bounds on <see cref="TerminalScreen"/>'s scrollback retention. Whichever bound is reached
/// first evicts the oldest lines.</summary>
public sealed record TerminalScreenOptions
{
    /// <summary>Maximum number of retained scrollback lines. Default 10,000.</summary>
    public int ScrollbackLines { get; init; } = 10_000;
    /// <summary>Maximum retained scrollback size in bytes. Default 16 MiB.</summary>
    public long ScrollbackBytes { get; init; } = 16 * 1024 * 1024;
}

/// <summary>Real incremental VT/ANSI screen-state machine for embedded terminal output (a child process's
/// stdout, not the user's own input). Ground/Escape/Charset/Csi/Osc/Dcs/Apc/Pm states persist across
/// arbitrary <see cref="Feed"/> chunk boundaries, mirroring <see cref="DotTui.Terminal.InputParser"/>'s
/// framing conventions (OSC terminates on BEL or ST; DCS/APC/PM terminate on ST only; a persistent
/// <see cref="Decoder"/> reassembles UTF-8 sequences split across calls). Unlike the input parser, this
/// machine interprets terminal *output*: cursor motion, SGR, erase, scrolling, alternate screen, tab
/// stops, and DEC line-drawing, and answers DSR/DA queries by writing directly back to the child via
/// <see cref="OnResponse"/> - never toward the outer/real terminal.</summary>
public sealed class TerminalScreen
{
    private enum State { Ground, Escape, Charset, Csi, Osc, Dcs, Apc, Pm }

    private readonly Lock _sync = new();
    private readonly TerminalScreenOptions _options;
    private readonly Decoder _textDecoder = Encoding.UTF8.GetDecoder();
    private readonly ITextWidthProvider _widthProvider = new DefaultTextWidthProvider();
    private readonly List<byte> _sequence = [];
    private readonly Queue<Cell[]> _scrollback = new();
    private readonly Dictionary<int, bool> _modes = new();
    private readonly Dictionary<int, bool> _ansiModes = new();

    private const string DecGraphicsTarget = "◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·"; // indices 0 = 0x60 '`' .. 30 = 0x7E '~'

    private State _state;
    private Cell[] _mainCells = [];
    private Cell[] _altCells = [];
    private bool _altActive;
    private int _width;
    private int _height;
    private int _x;
    private int _y;
    private bool _wrapPending;
    private bool _autoWrap = true;
    private bool _cursorVisible = true;
    private Style _style = Style.Default;
    private bool _g0Special;
    private bool _charsetTargetG1;
    private int _scrollTop;
    private int _scrollBottom;
    private bool[] _tabStops = [];
    private SavedCursorState? _savedCursor;
    private long _scrollbackBytes;

    /// <summary>Creates a screen of the given <paramref name="size"/>, using <paramref name="options"/>
    /// (or its defaults) for scrollback retention.</summary>
    public TerminalScreen(Size size, TerminalScreenOptions? options = null)
    {
        _options = options ?? new();
        _width = size.Width; _height = size.Height;
        _mainCells = new CellBuffer(size).RawCells;
        _altCells = new CellBuffer(size).RawCells;
        _scrollTop = 0; _scrollBottom = Math.Max(0, size.Height - 1);
        InitTabStops();
    }

    /// <summary>The screen's current column/row dimensions.</summary>
    public Size Size => new(_width, _height);
    /// <summary>The current column count.</summary>
    public int Width => _width;
    /// <summary>The current row count.</summary>
    public int Height => _height;
    /// <summary>The current cursor position, clamped to the visible width.</summary>
    public Point Cursor { get { lock (_sync) return new Point(Math.Min(_x, Math.Max(0, Width - 1)), _y); } }
    /// <summary>The window title set via OSC 0/2, or null if never set.</summary>
    public string? Title { get; private set; }
    /// <summary>True once the connected stream has reached EOF (see <see cref="Disconnect"/>).</summary>
    public bool IsDisconnected { get; private set; }
    /// <summary>True while the cursor is shown (DECTCEM).</summary>
    public bool CursorVisible { get { lock (_sync) return _cursorVisible; } }
    /// <summary>True while the alternate screen buffer is active.</summary>
    public bool IsAlternateScreenActive { get { lock (_sync) return _altActive; } }
    /// <summary>Reports whether the child currently has the DEC private mode <paramref name="mode"/> set (<c>CSI ? mode h</c>), for example 1 (application cursor keys), 1000/1002/1003 (mouse tracking), 1006 (SGR mouse encoding) or 2004 (bracketed paste). Modes the child never touched report their power-on state: autowrap (7) and cursor visibility (25) are on, everything else is off.</summary>
    /// <param name="mode">The DEC private mode number.</param>
    /// <returns>True when the mode is set.</returns>
    public bool IsDecModeEnabled(int mode)
    {
        lock (_sync)
        {
            return mode switch
            {
                7 => _autoWrap,
                25 => _cursorVisible,
                47 or 1047 or 1049 => _altActive,
                _ => _modes.TryGetValue(mode, out var enabled) && enabled,
            };
        }
    }
    /// <summary>The number of lines currently retained in <see cref="Scrollback"/>.</summary>
    public int ScrollbackLineCount { get { lock (_sync) return _scrollback.Count; } }
    /// <summary>The retained main-screen scrollback, oldest line first, bounded by
    /// <see cref="TerminalScreenOptions"/>.</summary>
    public IReadOnlyList<IReadOnlyList<Cell>> Scrollback { get { lock (_sync) return _scrollback.Select(row => (IReadOnlyList<Cell>)row).ToArray(); } }

    /// <summary>Invoked with raw bytes that must be written back to the child process's own input stream
    /// (DSR/DA replies). Never routed to the outer/real terminal - <see cref="TerminalStreamConnection"/>
    /// wires this to the child stream.</summary>
    public Action<ReadOnlyMemory<byte>>? OnResponse { get; set; }

    /// <summary>Raised for the BEL control character. Payload is the literal bell character; carries no
    /// other information.</summary>
    public event Action<string>? BellRequested;

    /// <summary>Raised for OSC 52 (clipboard) payloads. The content is never applied to any real
    /// clipboard - the screen is isolated from the host environment; a consumer may act on it explicitly.</summary>
    public event Action<string>? ClipboardRequested;

    /// <summary>Raised for OSC 8 (hyperlink) targets. The link is never applied to <see cref="Style.Link"/>
    /// automatically - a consumer may act on it explicitly.</summary>
    public event Action<string>? HyperlinkRequested;

    private Cell[] ActiveCells { get => _altActive ? _altCells : _mainCells; set { if (_altActive) _altCells = value; else _mainCells = value; } }
    private CellBuffer Active => new(ActiveCells, Width, Height, Style.Default);

    /// <summary>Feeds a chunk of the child's raw VT output through the incremental parser. State persists
    /// across calls, so any split of a logical escape/control sequence across chunks is handled correctly.</summary>
    public void Feed(ReadOnlySpan<byte> bytes)
    {
        lock (_sync)
        {
            foreach (var b in bytes)
            {
                switch (_state)
                {
                    case State.Ground: ProcessGroundByte(b); break;
                    case State.Escape: HandleEscapeIntroducer(b); break;
                    case State.Charset: ProcessCharsetByte(b); break;
                    default: ProcessBufferedByte(b); break;
                }
            }
        }
    }

    private void ProcessGroundByte(byte b)
    {
        if (b == 0x1b) { _state = State.Escape; _sequence.Clear(); return; }
        if (b < 0x20 || b == 0x7f) { HandleControl(b); return; }
        PrintByte(b);
    }

    private void HandleControl(byte b)
    {
        switch (b)
        {
            case 0x07: BellRequested?.Invoke("\a"); break;
            case 0x08: _x = Math.Max(0, _x - 1); _wrapPending = false; break;
            case 0x09: Tab(); break;
            // LNM (ANSI mode 20, CSI 20 h): LF/VT/FF also return the carriage, as a tty's onlcr would.
            case 0x0a or 0x0b or 0x0c: if (_ansiModes.TryGetValue(20, out var newLineMode) && newLineMode) _x = 0; LineFeed(); break;
            case 0x0d: _x = 0; _wrapPending = false; break;
            default: break;
        }
    }

    private void HandleEscapeIntroducer(byte b)
    {
        switch (b)
        {
            case (byte)'[': _state = State.Csi; _sequence.Clear(); break;
            case (byte)']': _state = State.Osc; _sequence.Clear(); break;
            case (byte)'P': _state = State.Dcs; _sequence.Clear(); break;
            case (byte)'_': _state = State.Apc; _sequence.Clear(); break;
            case (byte)'^': _state = State.Pm; _sequence.Clear(); break;
            case (byte)'(': _state = State.Charset; _charsetTargetG1 = false; break;
            case (byte)')': _state = State.Charset; _charsetTargetG1 = true; break;
            case (byte)'7': SaveCursor(); _state = State.Ground; break;
            case (byte)'8': RestoreCursor(); _state = State.Ground; break;
            case (byte)'D': LineFeed(); _state = State.Ground; break; // IND
            case (byte)'M': ReverseIndex(); _state = State.Ground; break; // RI
            case (byte)'E': _x = 0; LineFeed(); _state = State.Ground; break; // NEL
            case (byte)'H': if (_x < Width) _tabStops[_x] = true; _state = State.Ground; break; // HTS
            case (byte)'c': Reset(); _state = State.Ground; break; // RIS
            case 0x1b: _state = State.Escape; _sequence.Clear(); break; // restart
            default: _state = State.Ground; break; // unknown single-char escape, discarded
        }
    }

    private void ProcessCharsetByte(byte b)
    {
        if (!_charsetTargetG1) _g0Special = b == (byte)'0';
        _state = State.Ground;
    }

    private void ProcessBufferedByte(byte b)
    {
        var current = _state;
        _sequence.Add(b);
        if (_sequence.Count > TerminalLimits.MaxControlSequenceBytes) { ResetToGround(); return; }
        var terminated = current switch
        {
            State.Csi => IsCsiFinal(b),
            State.Osc => b == 0x07 || (b == 0x5c && _sequence.Count >= 2 && _sequence[^2] == 0x1b),
            State.Dcs or State.Apc or State.Pm => b == 0x5c && _sequence.Count >= 2 && _sequence[^2] == 0x1b,
            _ => false,
        };
        if (!terminated) return;
        var body = _sequence.ToArray();
        _sequence.Clear();
        _state = State.Ground;
        DispatchSequence(current, body);
    }

    private void ResetToGround() { _state = State.Ground; _sequence.Clear(); }

    private static bool IsCsiFinal(byte b) => b >= 0x40 && b <= 0x7e;

    private void DispatchSequence(State finished, byte[] body)
    {
        switch (finished)
        {
            case State.Csi: HandleCsi(Encoding.ASCII.GetString(body)); break;
            case State.Osc:
                {
                    var len = body.Length > 0 && body[^1] == 0x07 ? body.Length - 1 : Math.Max(0, body.Length - 2);
                    HandleOsc(Encoding.UTF8.GetString(body, 0, len));
                    break;
                }
            case State.Dcs or State.Apc or State.Pm: break; // parsed only for the terminator; never forwarded
        }
    }

    // ---- printable text --------------------------------------------------

    private void PrintByte(byte b)
    {
        Span<char> chars = stackalloc char[2];
        var n = _textDecoder.GetChars([b], chars, flush: false);
        var i = 0;
        while (i < n)
        {
            var status = Rune.DecodeFromUtf16(chars[i..n], out var rune, out var consumed);
            if (status != OperationStatus.Done) { rune = Rune.ReplacementChar; consumed = Math.Max(1, consumed); }
            PrintRune(rune);
            i += consumed;
        }
    }

    private void PrintRune(Rune rune)
    {
        var mapped = MapCharset(rune);
        var w = _widthProvider.GetWidth(mapped);
        if (w == 0) { MergeCombining(mapped); return; }
        if (_wrapPending)
        {
            _wrapPending = false;
            if (_autoWrap) { _x = 0; LineFeed(); } else _x = Math.Max(0, Width - 1);
        }
        if (_x + w > Width)
        {
            if (_autoWrap) { _x = 0; LineFeed(); } else _x = Math.Max(0, Width - w);
        }
        Active.SetCell(_x, _y, new Cell(mapped, w, _style));
        _x += w;
        if (_x >= Width)
        {
            if (_autoWrap) _wrapPending = true; else _x = Width - 1;
        }
    }

    private string MapCharset(Rune rune)
    {
        if (_g0Special && rune.Value is >= 0x60 and <= 0x7e) return DecGraphicsTarget[rune.Value - 0x60].ToString();
        return rune.ToString();
    }

    private void MergeCombining(string text)
    {
        var mergeX = _x - 1;
        if (mergeX < 0 || mergeX >= Width) return;
        var prior = Active[mergeX, _y];
        if (prior.IsContinuation && mergeX > 0) { mergeX--; prior = Active[mergeX, _y]; }
        Active.SetCell(mergeX, _y, prior with { Glyph = prior.Glyph + text });
    }

    // ---- cursor / tabs -----------------------------------------------------

    private static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));

    private void MoveCursor(int dx, int dy)
    {
        _x = Clamp(_x + dx, 0, Math.Max(0, Width - 1));
        _y = Clamp(_y + dy, 0, Math.Max(0, Height - 1));
        _wrapPending = false;
    }

    private void InitTabStops()
    {
        _tabStops = new bool[Width];
        for (var x = 0; x < Width; x += 8) _tabStops[x] = true;
    }

    private void Tab()
    {
        var x = _x + 1;
        while (x < Width && !_tabStops[x]) x++;
        _x = Math.Min(x, Math.Max(0, Width - 1));
        _wrapPending = false;
    }

    private void TabClear(int mode)
    {
        if (mode == 3) Array.Clear(_tabStops);
        else if (mode == 0 && _x >= 0 && _x < Width) _tabStops[_x] = false;
    }

    private readonly record struct SavedCursorState(int X, int Y, Style Style, bool WrapPending, bool G0Special);

    private void SaveCursor() => _savedCursor = new SavedCursorState(_x, _y, _style, _wrapPending, _g0Special);

    private void RestoreCursor()
    {
        if (_savedCursor is not { } s) return;
        _x = Clamp(s.X, 0, Width); _y = Clamp(s.Y, 0, Math.Max(0, Height - 1));
        _style = s.Style; _wrapPending = s.WrapPending; _g0Special = s.G0Special;
    }

    // ---- line feed / scrolling ----------------------------------------------

    private void LineFeed()
    {
        _wrapPending = false;
        if (_y == _scrollBottom) ApplyScroll(_scrollTop, _scrollBottom, 1, !_altActive && _scrollTop == 0);
        else if (_y < Height - 1) _y++;
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (_y == _scrollTop) ApplyScroll(_scrollTop, _scrollBottom, -1, false);
        else if (_y > 0) _y--;
    }

    /// <summary>Shifts rows [top,bottom] of the active buffer by <paramref name="amount"/> (positive =
    /// content moves toward row 0, i.e. a "scroll up"; negative = content moves toward higher rows, a
    /// "scroll down"), replacing vacated rows with blanks. Only a scroll-up of the whole-screen region
    /// (top == 0) on the main buffer ever feeds <see cref="_scrollback"/> - restricted regions, the
    /// alternate buffer, and scroll-down never do, matching real terminal scrollback semantics.</summary>
    private void ApplyScroll(int top, int bottom, int amount, bool captureScrollback)
    {
        if (amount == 0 || top > bottom || top < 0 || bottom >= Height) return;
        var width = Width;
        var src = Active.CopyCells();
        var dst = (Cell[])src.Clone();
        if (amount > 0)
        {
            var evictCount = Math.Min(amount, bottom - top + 1);
            if (captureScrollback)
            {
                for (var i = 0; i < evictCount; i++)
                {
                    var row = new Cell[width];
                    Array.Copy(src, (top + i) * width, row, 0, width);
                    AppendScrollback(row);
                }
            }
            for (var y = top; y <= bottom; y++)
            {
                var srcY = y + amount;
                for (var x = 0; x < width; x++)
                    dst[y * width + x] = srcY <= bottom ? src[srcY * width + x] : Cell.Empty(_style);
            }
        }
        else
        {
            var mag = -amount;
            for (var y = bottom; y >= top; y--)
            {
                var srcY = y - mag;
                for (var x = 0; x < width; x++)
                    dst[y * width + x] = srcY >= top ? src[srcY * width + x] : Cell.Empty(_style);
            }
        }
        ActiveCells = dst;
    }

    private void AppendScrollback(Cell[] row)
    {
        _scrollback.Enqueue(row);
        _scrollbackBytes += EstimateBytes(row);
        while ((_scrollback.Count > _options.ScrollbackLines || _scrollbackBytes > _options.ScrollbackBytes) && _scrollback.Count > 0)
            _scrollbackBytes -= EstimateBytes(_scrollback.Dequeue());
    }

    private static long EstimateBytes(Cell[] row)
    {
        long total = 0;
        foreach (var c in row) total += Encoding.UTF8.GetByteCount(c.Glyph) + 1;
        return total;
    }

    // ---- CSI dispatch --------------------------------------------------------

    private void HandleCsi(string raw)
    {
        if (raw.Length == 0) return;
        var final = raw[^1];
        var body = raw[..^1];
        var isPrivate = body.StartsWith('?');
        var isSecondary = body.StartsWith('>');
        var paramBody = isPrivate || isSecondary || body.StartsWith('=') ? body[1..] : body;
        var groups = paramBody.Length == 0 ? [] : paramBody.Split(';');
        int Param(int index, int def) => index < groups.Length && groups[index].Length > 0 && int.TryParse(groups[index].Split(':')[0], out var v) ? v : def;

        switch (final)
        {
            case 'A': MoveCursor(0, -Math.Max(1, Param(0, 1))); break;
            case 'B': MoveCursor(0, Math.Max(1, Param(0, 1))); break;
            case 'C': MoveCursor(Math.Max(1, Param(0, 1)), 0); break;
            case 'D': MoveCursor(-Math.Max(1, Param(0, 1)), 0); break;
            case 'E': _x = 0; MoveCursor(0, Math.Max(1, Param(0, 1))); break;
            case 'F': _x = 0; MoveCursor(0, -Math.Max(1, Param(0, 1))); break;
            case 'G': _x = Clamp(Param(0, 1) - 1, 0, Math.Max(0, Width - 1)); _wrapPending = false; break;
            case '`': _x = Clamp(Param(0, 1) - 1, 0, Math.Max(0, Width - 1)); _wrapPending = false; break;
            case 'H' or 'f': _y = Clamp(Param(0, 1) - 1, 0, Math.Max(0, Height - 1)); _x = Clamp(Param(1, 1) - 1, 0, Math.Max(0, Width - 1)); _wrapPending = false; break;
            case 'd': _y = Clamp(Param(0, 1) - 1, 0, Math.Max(0, Height - 1)); break;
            case 'J': EraseInDisplay(Param(0, 0)); break;
            case 'K': EraseInLine(Param(0, 0)); break;
            case 'L': InsertLines(Math.Max(1, Param(0, 1))); break;
            case 'M': DeleteLines(Math.Max(1, Param(0, 1))); break;
            case 'P': DeleteChars(Math.Max(1, Param(0, 1))); break;
            case '@': InsertChars(Math.Max(1, Param(0, 1))); break;
            case 'X': EraseChars(Math.Max(1, Param(0, 1))); break;
            case 'S': ScrollUp(Math.Max(1, Param(0, 1))); break;
            case 'T': ScrollDown(Math.Max(1, Param(0, 1))); break;
            case 'r': SetScrollRegion(Param(0, 1) - 1, (groups.Length > 1 ? Param(1, Height) : Height) - 1); break;
            case 'g': TabClear(Param(0, 0)); break;
            case 'm': ApplySgr(body); break;
            case 'h': SetMode(groups, isPrivate, true); break;
            case 'l': SetMode(groups, isPrivate, false); break;
            case 'n': HandleDsr(Param(0, 0)); break;
            case 'c': HandleDa(isSecondary); break;
            default: break; // unknown final byte: silently ignored, never corrupts subsequent parsing
        }
    }

    private void EraseInDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                Active.Fill(new Rect(_x, _y, Math.Max(0, Width - _x), 1), Cell.Empty(_style));
                if (_y + 1 < Height) Active.Fill(new Rect(0, _y + 1, Width, Height - _y - 1), Cell.Empty(_style));
                break;
            case 1:
                Active.Fill(new Rect(0, _y, Math.Min(Width, _x + 1), 1), Cell.Empty(_style));
                if (_y > 0) Active.Fill(new Rect(0, 0, Width, _y), Cell.Empty(_style));
                break;
            case 2 or 3:
                Active.Fill(new Rect(0, 0, Width, Height), Cell.Empty(_style));
                if (mode == 3) { _scrollback.Clear(); _scrollbackBytes = 0; }
                break;
            default: break;
        }
    }

    private void EraseInLine(int mode)
    {
        switch (mode)
        {
            case 0: Active.Fill(new Rect(_x, _y, Math.Max(0, Width - _x), 1), Cell.Empty(_style)); break;
            case 1: Active.Fill(new Rect(0, _y, Math.Min(Width, _x + 1), 1), Cell.Empty(_style)); break;
            case 2: Active.Fill(new Rect(0, _y, Width, 1), Cell.Empty(_style)); break;
            default: break;
        }
    }

    private void InsertLines(int n) { if (_y >= _scrollTop && _y <= _scrollBottom) ApplyScroll(_y, _scrollBottom, -n, false); }
    private void DeleteLines(int n) { if (_y >= _scrollTop && _y <= _scrollBottom) ApplyScroll(_y, _scrollBottom, n, false); }
    private void ScrollUp(int n) => ApplyScroll(_scrollTop, _scrollBottom, n, !_altActive && _scrollTop == 0);
    private void ScrollDown(int n) => ApplyScroll(_scrollTop, _scrollBottom, -n, false);

    private void InsertChars(int n)
    {
        var width = Width;
        var src = Active.CopyCells();
        var dst = (Cell[])src.Clone();
        var rowStart = _y * width;
        for (var x = width - 1; x >= _x; x--)
        {
            var srcX = x - n;
            dst[rowStart + x] = srcX >= _x ? src[rowStart + srcX] : Cell.Empty(_style);
        }
        ActiveCells = dst;
    }

    private void DeleteChars(int n)
    {
        var width = Width;
        var src = Active.CopyCells();
        var dst = (Cell[])src.Clone();
        var rowStart = _y * width;
        for (var x = _x; x < width; x++)
        {
            var srcX = x + n;
            dst[rowStart + x] = srcX < width ? src[rowStart + srcX] : Cell.Empty(_style);
        }
        ActiveCells = dst;
    }

    private void EraseChars(int n)
    {
        var end = Math.Min(Width, _x + n);
        if (end > _x) Active.Fill(new Rect(_x, _y, end - _x, 1), Cell.Empty(_style));
    }

    private void SetScrollRegion(int top, int bottom)
    {
        top = Clamp(top, 0, Math.Max(0, Height - 1));
        bottom = Clamp(bottom, 0, Math.Max(0, Height - 1));
        if (top >= bottom) { top = 0; bottom = Math.Max(0, Height - 1); }
        _scrollTop = top; _scrollBottom = bottom;
        _x = 0; _y = 0; _wrapPending = false;
    }

    private void SetAltScreen(bool enable)
    {
        if (enable == _altActive) return;
        if (enable)
        {
            SaveCursor();
            _altCells = new CellBuffer(Size, Style.Default).RawCells;
            _altActive = true;
            _x = 0; _y = 0; _wrapPending = false;
        }
        else
        {
            _altActive = false;
            RestoreCursor();
        }
    }

    private void SetMode(string[] groups, bool isPrivate, bool enable)
    {
        foreach (var g in groups)
        {
            if (!int.TryParse(g, out var code)) continue;
            if (isPrivate)
            {
                switch (code)
                {
                    case 25: _cursorVisible = enable; break;
                    case 7: _autoWrap = enable; break;
                    case 47 or 1047 or 1049: SetAltScreen(enable); break;
                    default: break;
                }
                _modes[code] = enable;
            }
            else _ansiModes[code] = enable;
        }
    }

    private void HandleDsr(int code)
    {
        if (code == 6) SendResponse($"\x1b[{_y + 1};{Math.Min(_x, Math.Max(0, Width - 1)) + 1}R");
        else if (code == 5) SendResponse("\x1b[0n");
    }

    private void HandleDa(bool isSecondary) => SendResponse(isSecondary ? "\x1b[>0;10;0c" : "\x1b[?1;2c");

    private void SendResponse(string s) => OnResponse?.Invoke(Encoding.ASCII.GetBytes(s));

    // ---- SGR -------------------------------------------------------------

    private void ApplySgr(string body)
    {
        if (body.Length == 0) { _style = Style.Default; return; }
        var groups = body.Split(';');
        for (var i = 0; i < groups.Length; i++)
        {
            var sub = groups[i].Split(':');
            if (!int.TryParse(sub[0], out var code)) continue;
            switch (code)
            {
                case 0: _style = Style.Default; break;
                case 1: _style = _style with { Decorations = _style.Decorations | TextDecorations.Bold }; break;
                case 2: _style = _style with { Decorations = _style.Decorations | TextDecorations.Dim }; break;
                case 3: _style = _style with { Decorations = _style.Decorations | TextDecorations.Italic }; break;
                case 4:
                    {
                        var underlineCode = sub.Length > 1 && int.TryParse(sub[1], out var uc) ? uc : 1;
                        if (underlineCode == 0) { _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Underline }; break; }
                        var underlineStyle = underlineCode switch { 2 => UnderlineStyle.Double, 3 => UnderlineStyle.Curly, 4 => UnderlineStyle.Dotted, 5 => UnderlineStyle.Dashed, _ => UnderlineStyle.Single };
                        _style = _style with { Decorations = _style.Decorations | TextDecorations.Underline, Underline = underlineStyle };
                        break;
                    }
                case 7: _style = _style with { Decorations = _style.Decorations | TextDecorations.Reverse }; break;
                case 8: _style = _style with { Decorations = _style.Decorations | TextDecorations.Hidden }; break;
                case 9: _style = _style with { Decorations = _style.Decorations | TextDecorations.Strike }; break;
                case 21: _style = _style with { Decorations = _style.Decorations | TextDecorations.Underline, Underline = UnderlineStyle.Double }; break;
                case 22: _style = _style with { Decorations = _style.Decorations & ~(TextDecorations.Bold | TextDecorations.Dim) }; break;
                case 23: _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Italic }; break;
                case 24: _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Underline }; break;
                case 27: _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Reverse }; break;
                case 28: _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Hidden }; break;
                case 29: _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Strike }; break;
                case 53: _style = _style with { Decorations = _style.Decorations | TextDecorations.Overline }; break;
                case 55: _style = _style with { Decorations = _style.Decorations & ~TextDecorations.Overline }; break;
                case >= 30 and <= 37: _style = _style.WithForeground(Color.Indexed((byte)(code - 30))); break;
                case 38: { var (color, consumed) = ParseExtendedColor(groups, i, sub); _style = _style.WithForeground(color); i += consumed; break; }
                case 39: _style = _style.WithForeground(Color.Default); break;
                case >= 40 and <= 47: _style = _style.WithBackground(Color.Indexed((byte)(code - 40))); break;
                case 48: { var (color, consumed) = ParseExtendedColor(groups, i, sub); _style = _style.WithBackground(color); i += consumed; break; }
                case 49: _style = _style.WithBackground(Color.Default); break;
                case >= 90 and <= 97: _style = _style.WithForeground(Color.Indexed((byte)(8 + code - 90))); break;
                case >= 100 and <= 107: _style = _style.WithBackground(Color.Indexed((byte)(8 + code - 100))); break;
                default: break;
            }
        }
    }

    private static (Color color, int consumed) ParseExtendedColor(string[] groups, int i, string[] sub)
    {
        if (sub.Length >= 2)
        {
            if (sub[1] == "5" && sub.Length >= 3 && byte.TryParse(sub[2], out var idx)) return (Color.Indexed(idx), 0);
            if (sub[1] == "2")
            {
                var nums = sub.Skip(2).Where(s => s.Length > 0).ToArray();
                if (nums.Length >= 3 && byte.TryParse(nums[^3], out var r) && byte.TryParse(nums[^2], out var g) && byte.TryParse(nums[^1], out var b)) return (Color.Rgb(r, g, b), 0);
            }
            return (Color.Default, 0);
        }
        if (i + 1 >= groups.Length || !int.TryParse(groups[i + 1], out var mode)) return (Color.Default, 0);
        if (mode == 5 && i + 2 < groups.Length && byte.TryParse(groups[i + 2], out var idx2)) return (Color.Indexed(idx2), 2);
        if (mode == 2 && i + 4 < groups.Length && byte.TryParse(groups[i + 2], out var r2) && byte.TryParse(groups[i + 3], out var g2) && byte.TryParse(groups[i + 4], out var b2)) return (Color.Rgb(r2, g2, b2), 4);
        return (Color.Default, i + 1 < groups.Length ? 1 : 0);
    }

    // ---- OSC ---------------------------------------------------------------

    private void HandleOsc(string body)
    {
        var semi = body.IndexOf(';');
        var codeStr = semi >= 0 ? body[..semi] : body;
        if (!int.TryParse(codeStr, out var code)) return;
        var rest = semi >= 0 ? body[(semi + 1)..] : string.Empty;
        switch (code)
        {
            case 0 or 1 or 2: Title = rest; break;
            case 8:
                {
                    var parts = rest.Split(';', 2);
                    HyperlinkRequested?.Invoke(parts.Length > 1 ? parts[1] : string.Empty);
                    break;
                }
            case 52: ClipboardRequested?.Invoke(rest); break;
            default: break; // unknown OSC, discarded
        }
    }

    // ---- reset / resize / capture ------------------------------------------

    private void Reset()
    {
        _mainCells = new CellBuffer(Size, Style.Default).RawCells;
        _altCells = new CellBuffer(Size, Style.Default).RawCells;
        _altActive = false;
        _x = 0; _y = 0; _wrapPending = false; _style = Style.Default;
        _scrollTop = 0; _scrollBottom = Math.Max(0, Height - 1);
        _g0Special = false; _savedCursor = null; _cursorVisible = true; _autoWrap = true;
        _modes.Clear(); _ansiModes.Clear();
        InitTabStops();
        _scrollback.Clear(); _scrollbackBytes = 0;
    }

    /// <summary>Resizes both cell buffers to <paramref name="size"/>, preserving as much of the existing
    /// content as fits and re-clamping the cursor and scroll region.</summary>
    public void Resize(Size size)
    {
        lock (_sync)
        {
            _mainCells = ResizeBuffer(new CellBuffer(_mainCells, _width, _height, Style.Default), size).RawCells;
            _altCells = ResizeBuffer(new CellBuffer(_altCells, _width, _height, Style.Default), size).RawCells;
            _width = size.Width; _height = size.Height;
            _x = Clamp(_x, 0, Math.Max(0, size.Width - 1));
            _y = Clamp(_y, 0, Math.Max(0, size.Height - 1));
            _scrollTop = 0; _scrollBottom = Math.Max(0, size.Height - 1);
            _wrapPending = false;
            InitTabStops();
        }
    }

    private static CellBuffer ResizeBuffer(CellBuffer old, Size size)
    {
        var replacement = new CellBuffer(size);
        var copyW = Math.Min(old.Width, size.Width);
        var copyH = Math.Min(old.Height, size.Height);
        for (var y = 0; y < copyH; y++)
            for (var x = 0; x < copyW; x++)
                replacement.SetCell(x, y, old[x, y]);
        return replacement;
    }

    /// <summary>Snapshots the active screen buffer's cells (main or alternate, whichever is current).</summary>
    public IReadOnlyList<Cell> Capture() { lock (_sync) return Active.CopyCells(); }

    /// <summary>Marks the screen disconnected (see <see cref="IsDisconnected"/>); the last captured screen
    /// remains readable. Thread-safe: takes the same <c>_sync</c> lock as every other state-touching
    /// member of this class.</summary>
    public void Disconnect()
    {
        lock (_sync)
        {
            IsDisconnected = true;
        }
    }
}

/// <summary>Control that renders a <see cref="TerminalScreen"/>'s current content into a frame, clipped to
/// whichever of the frame's or the screen's bounds is smaller. Constructed over a plain screen it only
/// displays; constructed over an <see cref="EmbeddedProcess"/> it is also focusable and interactive: it
/// resizes the child to its own bounds, shows the child's cursor, and forwards keys, text, pastes and
/// mouse events to the child as the bytes <see cref="VtInputEncoder"/> produces for the child's current modes.
/// A focused interactive view consumes every key, including Tab and Escape, because the child owns them;
/// intercept an escape chord with <c>OnPreviewKey</c> on an ancestor, which runs before the view sees the key.</summary>
public sealed class TerminalView : Control
{
    private readonly EmbeddedProcess? _process;
    private Size _lastChildSize;

    /// <summary>The screen this view renders.</summary>
    public TerminalScreen Screen { get; }
    /// <summary>Creates a display-only view over <paramref name="screen"/>.</summary>
    public TerminalView(TerminalScreen screen) => Screen = screen;
    /// <summary>Creates an interactive view over a running <paramref name="process"/>. The view does not own the process; dispose it separately.</summary>
    /// <param name="process">The embedded process whose screen is shown and which receives input.</param>
    public TerminalView(EmbeddedProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        _process = process;
        Screen = process.Screen;
        Focusable = true;
    }

    /// <summary>Repaints whenever the child produces output.</summary>
    protected override void OnMounted()
    {
        if (_process is not null) _process.OutputReceived += OnProcessOutput;
    }

    /// <summary>Stops listening for child output.</summary>
    protected override void OnUnmounted()
    {
        if (_process is not null) _process.OutputReceived -= OnProcessOutput;
    }

    // Runs on the output pump thread; Invalidate only raises a volatile flag the frame loop checks.
    private void OnProcessOutput() => Invalidate();

    /// <summary>Resizes the child's terminal and screen to the new bounds so the child redraws for the space it has.</summary>
    /// <param name="bounds">The rectangle this view occupies.</param>
    protected override void ArrangeCore(Rect bounds)
    {
        base.ArrangeCore(bounds);
        if (_process is null || bounds.Width <= 0 || bounds.Height <= 0) return;
        var size = new Size(Math.Min(bounds.Width, ushort.MaxValue), Math.Min(bounds.Height, ushort.MaxValue));
        if (size == _lastChildSize) return;
        _lastChildSize = size;
        _process.Resize(size);
    }

    /// <summary>Copies the screen's captured cells into this control's bounds and, when focused, places the cursor where the child has it.</summary>
    protected override void RenderCore(Frame frame)
    {
        var cells = Screen.Capture();
        var screenSize = Screen.Size;
        for (var y = 0; y < Math.Min(Bounds.Height, screenSize.Height); y++)
            for (var x = 0; x < Math.Min(Bounds.Width, screenSize.Width); x++)
                frame.Buffer.SetCell(Bounds.X + x, Bounds.Y + y, cells[y * screenSize.Width + x]);
        if (_process is not null && IsAttached && ReferenceEquals(Application.FocusedControl, this) && Screen.CursorVisible)
        {
            var cursor = Screen.Cursor;
            if (cursor.X < Bounds.Width && cursor.Y < Bounds.Height) frame.SetCursor(new Point(Bounds.X + cursor.X, Bounds.Y + cursor.Y));
        }
    }

    /// <summary>Sends the key to the child. Every key is consumed, including those with no terminal encoding, so none leaks into the host application.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True when this view is interactive.</returns>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (_process is null) return false;
        if (VtInputEncoder.EncodeKey(e, Screen) is { } bytes) _process.QueueInput(bytes);
        return true;
    }

    /// <summary>Sends pasted text to the child, bracketed when the child enabled mode 2004.</summary>
    /// <param name="text">The pasted text.</param>
    /// <returns>True when this view is interactive.</returns>
    protected internal override bool OnPaste(string text)
    {
        if (_process is null) return false;
        _process.QueueInput(VtInputEncoder.EncodePaste(text, Screen));
        return true;
    }

    /// <summary>Focuses the view on a press and forwards the event to the child when the child asked for mouse reports; otherwise the event is left to the host application.</summary>
    /// <param name="e">The mouse event.</param>
    /// <returns>True when the event was forwarded.</returns>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (_process is null) return false;
        if (e.Action == MouseAction.Press) Application.SetFocus(this);
        if (VtInputEncoder.EncodeMouse(e, Bounds, Screen) is not { } bytes) return false;
        _process.QueueInput(bytes);
        return true;
    }
}

/// <summary>Connects a <see cref="TerminalScreen"/> to a live child-process stream: reads pump
/// <see cref="TerminalScreen.Feed"/>, and the screen's DSR/DA responses are written back to the same
/// stream via <see cref="TerminalScreen.OnResponse"/> - never to the outer/real terminal.</summary>
public sealed class TerminalStreamConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly TerminalScreen _screen;
    private readonly bool _leaveOpen;
    private readonly byte[] _readBuffer = new byte[4096];

    /// <summary>The screen this connection feeds and receives responses for.</summary>
    public TerminalScreen Screen => _screen;

    /// <summary>Wires <paramref name="screen"/> to <paramref name="stream"/>, routing the screen's
    /// responses back to the stream.</summary>
    public TerminalStreamConnection(Stream stream, TerminalScreen screen, bool leaveOpen = false)
    {
        _stream = stream; _screen = screen; _leaveOpen = leaveOpen;
        _screen.OnResponse = WriteResponseSync;
    }

    /// <summary>Reads one chunk from the stream and feeds it to the screen, or marks the screen
    /// disconnected on EOF.</summary>
    /// <returns>The number of bytes read (0 on disconnect).</returns>
    public async ValueTask<int> ReadAsync(CancellationToken token = default)
    {
        var n = await _stream.ReadAsync(_readBuffer, token);
        if (n == 0) _screen.Disconnect(); else _screen.Feed(_readBuffer.AsSpan(0, n));
        return n;
    }

    private void WriteResponseSync(ReadOnlyMemory<byte> bytes)
    {
        try { _stream.Write(bytes.Span); }
        catch { /* best-effort: the child stream may already be closed */ }
    }

    /// <summary>Detaches the response callback and, unless <c>leaveOpen</c> was requested, disposes the stream.</summary>
    public async ValueTask DisposeAsync()
    {
        _screen.OnResponse = null;
        if (!_leaveOpen) await _stream.DisposeAsync();
    }
}
