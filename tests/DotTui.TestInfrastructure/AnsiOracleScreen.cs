// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.TestInfrastructure;

/// <summary>Raised when the oracle encounters a control byte or escape/CSI sequence outside the subset
/// it deliberately supports (the independent oracle errors on unexpected
/// controls).</summary>
public sealed class AnsiOracleException(string message) : Exception(message);

public readonly record struct OracleCell(char Glyph, int Foreground, int Background, bool Bold, bool Underline, bool Reverse);

/// <summary>A small, from-scratch ANSI/VT screen interpreter written independently of
/// <c>DotTui.Terminal.Emulation.TerminalScreen</c> and <c>DotTui.Terminal.InputParser</c> - it shares
/// no code or bugs with the production encoder/decoder pair it cross-checks. Deliberately covers only the
/// subset DotTui's own renderer emits: cursor motion (CUP/CUU/CUD/CUF/CUB), SGR color/attributes, erase
/// in line/display, and basic line-feed scrolling. Anything else (unrecognized escape/CSI, unsupported C0
/// control, unknown SGR/final byte) is a hard error rather than a silent pass-through, so a divergence in
/// what the real encoder emits is caught instead of quietly tolerated.</summary>
public sealed class AnsiOracleScreen
{
    private readonly OracleCell[,] _cells;
    private readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();

    private enum State { Ground, Escape, Csi }
    private State _state = State.Ground;
    private readonly List<int> _params = [];
    private int _currentParam = -1;

    private int _fg = -1, _bg = -1;
    private bool _bold, _underline, _reverse;

    public int Rows { get; }
    public int Cols { get; }
    public int CursorRow { get; private set; }
    public int CursorCol { get; private set; }

    public AnsiOracleScreen(int rows, int cols)
    {
        if (rows <= 0 || cols <= 0) throw new ArgumentOutOfRangeException(rows <= 0 ? nameof(rows) : nameof(cols));
        Rows = rows;
        Cols = cols;
        _cells = new OracleCell[rows, cols];
        ClearAll();
    }

    public OracleCell this[int row, int col] => _cells[row, col];

    public string RowText(int row)
    {
        var sb = new StringBuilder(Cols);
        for (var c = 0; c < Cols; c++) sb.Append(_cells[row, c].Glyph);
        return sb.ToString();
    }

    private void ClearAll()
    {
        for (var r = 0; r < Rows; r++)
            for (var c = 0; c < Cols; c++)
                _cells[r, c] = new OracleCell(' ', -1, -1, false, false, false);
    }

    /// <summary>Feeds raw output bytes (as arrived from a single kind-16 PTY output event, or any other
    /// chunking) through the decoder and interpreter. Multi-byte UTF-8 sequences split across calls are
    /// handled correctly via the retained <see cref="Decoder"/> state.</summary>
    public void Feed(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        var maxChars = _utf8.GetCharCount(bytes, flush: false) + 1;
        Span<char> chars = maxChars <= 256 ? stackalloc char[maxChars] : new char[maxChars];
        var written = _utf8.GetChars(bytes, chars, flush: false);
        for (var i = 0; i < written; i++) ProcessChar(chars[i]);
    }

    private void ProcessChar(char c)
    {
        switch (_state)
        {
            case State.Ground: ProcessGround(c); break;
            case State.Escape: ProcessEscape(c); break;
            case State.Csi: ProcessCsi(c); break;
        }
    }

    private void ProcessGround(char c)
    {
        switch (c)
        {
            case '\x1b': _state = State.Escape; return;
            case '\r': CursorCol = 0; return;
            case '\n': LineFeed(); return;
            case '\b': if (CursorCol > 0) CursorCol--; return;
            case '\t': CursorCol = Math.Min(Cols - 1, (CursorCol / 8 + 1) * 8); return;
            case '\a': return; // BEL: harmless outside an OSC/DCS terminator, which this oracle does not model.
        }
        if (c < 0x20 || c == 0x7f)
            throw new AnsiOracleException($"unexpected C0 control byte 0x{(int)c:X2} in ground state");
        PutChar(c);
        CursorCol++;
        if (CursorCol >= Cols) { CursorCol = 0; LineFeed(); }
    }

    private void ProcessEscape(char c)
    {
        if (c == '[') { _state = State.Csi; _params.Clear(); _currentParam = -1; return; }
        throw new AnsiOracleException($"unsupported escape introducer '{c}' (0x{(int)c:X2}); this oracle only models CSI sequences");
    }

    private void ProcessCsi(char c)
    {
        if (c is >= '0' and <= '9') { _currentParam = (_currentParam < 0 ? 0 : _currentParam) * 10 + (c - '0'); return; }
        if (c == ';') { _params.Add(_currentParam < 0 ? 0 : _currentParam); _currentParam = -1; return; }
        if (c is < (char)0x40 or > (char)0x7e)
            throw new AnsiOracleException($"invalid CSI byte 0x{(int)c:X2} (expected parameter, ';' or a final byte)");

        _params.Add(_currentParam < 0 ? 0 : _currentParam);
        ExecuteCsi(c, _params);
        _state = State.Ground;
        _params.Clear();
        _currentParam = -1;
    }

    private void ExecuteCsi(char final, List<int> p)
    {
        int Arg(int index, int fallback) => index < p.Count && p[index] != 0 ? p[index] : fallback;
        switch (final)
        {
            case 'H':
            case 'f':
                CursorRow = Math.Clamp(Arg(0, 1) - 1, 0, Rows - 1);
                CursorCol = Math.Clamp(Arg(1, 1) - 1, 0, Cols - 1);
                break;
            case 'A': CursorRow = Math.Max(0, CursorRow - Math.Max(1, p.Count > 0 ? p[0] : 1)); break;
            case 'B': CursorRow = Math.Min(Rows - 1, CursorRow + Math.Max(1, p.Count > 0 ? p[0] : 1)); break;
            case 'C': CursorCol = Math.Min(Cols - 1, CursorCol + Math.Max(1, p.Count > 0 ? p[0] : 1)); break;
            case 'D': CursorCol = Math.Max(0, CursorCol - Math.Max(1, p.Count > 0 ? p[0] : 1)); break;
            case 'm': ApplySgr(p); break;
            case 'K': EraseLine(p.Count > 0 ? p[0] : 0); break;
            case 'J': EraseDisplay(p.Count > 0 ? p[0] : 0); break;
            default: throw new AnsiOracleException($"unrecognized CSI final byte '{final}' (params: {string.Join(',', p)})");
        }
    }

    private void ApplySgr(List<int> p)
    {
        if (p.Count == 0) p = [0];
        for (var i = 0; i < p.Count; i++)
        {
            var code = p[i];
            switch (code)
            {
                case 0: _fg = -1; _bg = -1; _bold = _underline = _reverse = false; break;
                case 1: _bold = true; break;
                case 4: _underline = true; break;
                case 7: _reverse = true; break;
                case 22: _bold = false; break;
                case 24: _underline = false; break;
                case 27: _reverse = false; break;
                case 39: _fg = -1; break;
                case 49: _bg = -1; break;
                case >= 30 and <= 37: _fg = code - 30; break;
                case >= 90 and <= 97: _fg = code - 90 + 8; break;
                case >= 40 and <= 47: _bg = code - 40; break;
                case >= 100 and <= 107: _bg = code - 100 + 8; break;
                case 38 or 48:
                    var isFg = code == 38;
                    if (i + 1 >= p.Count) throw new AnsiOracleException("truncated extended SGR color (missing mode selector)");
                    var mode = p[++i];
                    if (mode == 5)
                    {
                        if (i + 1 >= p.Count) throw new AnsiOracleException("truncated indexed SGR color");
                        var index = p[++i];
                        if (isFg) _fg = index; else _bg = index;
                    }
                    else if (mode == 2)
                    {
                        if (i + 3 >= p.Count) throw new AnsiOracleException("truncated truecolor SGR color");
                        var r = p[++i]; var g = p[++i]; var b = p[++i];
                        var packed = 0x1000000 | (r << 16) | (g << 8) | b; // tag bit distinguishes truecolor from a palette index
                        if (isFg) _fg = packed; else _bg = packed;
                    }
                    else throw new AnsiOracleException($"unsupported extended SGR color mode {mode} (expected 5 or 2)");
                    break;
                default: throw new AnsiOracleException($"unrecognized SGR code {code}");
            }
        }
    }

    private void EraseLine(int mode)
    {
        switch (mode)
        {
            case 0: for (var c = CursorCol; c < Cols; c++) ClearCell(CursorRow, c); break;
            case 1: for (var c = 0; c <= CursorCol; c++) ClearCell(CursorRow, c); break;
            case 2: for (var c = 0; c < Cols; c++) ClearCell(CursorRow, c); break;
            default: throw new AnsiOracleException($"unrecognized erase-in-line mode {mode}");
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var r = CursorRow + 1; r < Rows; r++) for (var c = 0; c < Cols; c++) ClearCell(r, c);
                break;
            case 1:
                EraseLine(1);
                for (var r = 0; r < CursorRow; r++) for (var c = 0; c < Cols; c++) ClearCell(r, c);
                break;
            case 2: case 3: ClearAll(); break;
            default: throw new AnsiOracleException($"unrecognized erase-in-display mode {mode}");
        }
    }

    private void ClearCell(int row, int col) => _cells[row, col] = new OracleCell(' ', -1, -1, false, false, false);

    private void PutChar(char c) => _cells[CursorRow, CursorCol] = new OracleCell(c, _fg, _bg, _bold, _underline, _reverse);

    private void LineFeed()
    {
        CursorRow++;
        if (CursorRow >= Rows) { ScrollUp(); CursorRow = Rows - 1; }
    }

    private void ScrollUp()
    {
        for (var r = 0; r < Rows - 1; r++)
            for (var c = 0; c < Cols; c++)
                _cells[r, c] = _cells[r + 1, c];
        for (var c = 0; c < Cols; c++) ClearCell(Rows - 1, c);
    }
}
