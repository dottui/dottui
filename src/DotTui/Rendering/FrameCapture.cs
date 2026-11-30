// SPDX-License-Identifier: MIT

namespace DotTui.Terminal;

/// <summary>An owned copy of what the terminal is displaying: the front buffer of a <see cref="TerminalSession"/>, i.e. exactly what its most recent <see cref="TerminalSession.Draw"/> wrote. It never aliases the session's pooled buffers, so it stays valid after later frames.</summary>
/// <param name="Cells">The cells in row-major order; its length is <c>Size.Width * Size.Height</c>.</param>
/// <param name="Size">The dimensions of the captured frame.</param>
/// <param name="Cursor">The cursor position at capture time, or null when the cursor was hidden.</param>
public sealed record FrameCapture(Cell[] Cells, Size Size, Point? Cursor);
