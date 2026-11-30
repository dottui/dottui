// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Styling;
using DotTui.Widgets;

// DotTui.Immediate: a minimal counter and dashboard that uses only the immediate-mode API:
// Application, TerminalSession, TerminalOptions, Frame, FrameRenderer, Rect, Style, Color,
// TextDecorations, Text/Paragraph, CellBuffer, Cell and the input events an explicit read loop
// needs, driven by an explicit read/redraw loop - no retained Control tree, no Component.

await using var session = await TerminalSession.OpenAsync(new TerminalOptions());

var count = 0;
var running = true;
// Resolve colours from theme tokens, never hard-coded palette indices.
var theme = session.Capabilities.Scheme == ColorScheme.Light ? Theme.Light : Theme.Dark;
var accent = theme.Resolve(ThemeToken.Accent);
var dim = theme.Resolve(ThemeToken.TextMuted);

Draw();
while (running)
{
    var evt = await session.ReadEventAsync();
    switch (evt)
    {
        // A real terminal delivers printed characters (letters, digits, symbols) as a TextInputEvent,
        // not a KeyEvent - only non-printable/control bytes (Escape, Enter, Tab, Backspace, ...)
        // produce a KeyEvent directly. Handle both explicitly since this loop bypasses Application's
        // synthetic TextInputEvent -> KeyEvent(Key.Character) resynthesis entirely.
        case KeyEvent { Action: KeyAction.Press, Key: Key.Escape }:
            running = false;
            break;
        case TextInputEvent text:
            foreach (var ch in text.Text)
            {
                if (!running) break;
                switch (ch)
                {
                    case 'q': running = false; break;
                    case '+': count++; Draw(); break;
                    case 'r': count = 0; Draw(); break;
                }
            }
            break;
        case ResizeEvent:
            Draw();
            break;
        case TerminalClosedEvent:
            running = false;
            break;
    }
}

void Draw()
{
    session.Draw(frame =>
    {
        var area = frame.Area;
        if (area.IsEmpty) return;
        var header = new Rect(area.X, area.Y, area.Width, 1);
        var footerHeight = area.Height > 1 ? 1 : 0;
        var body = new Rect(area.X, Math.Min(area.Bottom, area.Y + 1), area.Width, Math.Max(0, area.Height - 1 - footerHeight));
        var footer = new Rect(area.X, area.Bottom - footerHeight, area.Width, footerHeight);

        frame.Render(new Paragraph($"DotTui.Immediate dashboard \u2014 count: {count}", accent), header);

        if (!body.IsEmpty)
        {
            var buffer = frame.Buffer;
            var barWidth = body.Width == 0 ? 0 : Math.Clamp(count % (body.Width + 1), 0, body.Width);
            for (var x = 0; x < barWidth; x++) buffer.SetCell(body.X + x, body.Y, new Cell("\u2588", 1, accent));
            for (var x = barWidth; x < body.Width; x++) buffer.SetCell(body.X + x, body.Y, new Cell("\u2591", 1, dim));
        }

        if (footer.Height > 0)
            frame.Render(new Text("Press '+' to increment, 'r' to reset, 'q'/Esc to quit.", dim), footer);
    });
}
