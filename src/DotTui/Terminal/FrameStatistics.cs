// SPDX-License-Identifier: MIT

namespace DotTui.Terminal;

/// <summary>Measurements of one <see cref="TerminalSession.Draw"/> call, available as <see cref="TerminalSession.LastFrameStatistics"/>.</summary>
/// <param name="FrameNumber">How many frames this session has drawn successfully, including this one; 0 before the first.</param>
/// <param name="RenderTime">The time spent in the frame renderer and preparing image layers.</param>
/// <param name="EncodeTime">The time spent diffing against the previous frame and encoding the terminal bytes.</param>
/// <param name="BytesWritten">The size of the single write the frame made to the transport.</param>
/// <param name="ChangedCells">How many cells differed from the previous frame (every cell for a full redraw).</param>
public readonly record struct FrameStatistics(long FrameNumber, TimeSpan RenderTime, TimeSpan EncodeTime, int BytesWritten, int ChangedCells);
