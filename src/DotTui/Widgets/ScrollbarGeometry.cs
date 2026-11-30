// SPDX-License-Identifier: MIT

namespace DotTui.Widgets;

/// <summary>The thumb maths and the press-then-drag rule shared by <see cref="Scrollbar"/> and the scrollbar a <see cref="ScrollView"/> draws, so the two behave identically.
/// All positions are cells along the track, counted from its start.</summary>
internal readonly record struct ScrollbarGeometry(int TrackLength, int ThumbStart, int ThumbLength, int MaxOffset)
{
    /// <summary>The thumb for a viewport of <paramref name="viewport"/> cells over <paramref name="content"/> cells scrolled to <paramref name="offset"/>, on a track of <paramref name="trackLength"/> (at least 1) cells:
    /// as long as the visible share of the content (at least one cell), placed in proportion to the offset.</summary>
    public static ScrollbarGeometry Compute(int trackLength, int viewport, int content, int offset)
    {
        var maxOffset = Math.Max(0, content - viewport);
        var thumbLength = content > 0 ? Math.Clamp((int)Math.Round((double)viewport / content * trackLength), 1, trackLength) : trackLength;
        var travel = trackLength - thumbLength;
        var thumbStart = maxOffset > 0 && travel > 0 ? (int)Math.Round((double)Math.Clamp(offset, 0, maxOffset) / maxOffset * travel) : 0;
        return new ScrollbarGeometry(trackLength, thumbStart, thumbLength, maxOffset);
    }

    /// <summary>Whether <paramref name="position"/> is on the thumb.</summary>
    public bool IsOnThumb(int position) => position >= ThumbStart && position < ThumbStart + ThumbLength;

    /// <summary>Where on the thumb a press at <paramref name="position"/> holds it: the cell pressed when on the thumb (which does not move), the thumb's middle when on the track (which jumps there).</summary>
    public int GrabFor(int position) => IsOnThumb(position) ? position - ThumbStart : ThumbLength / 2;

    /// <summary>The scroll offset that puts the grabbed cell of the thumb under the pointer at <paramref name="position"/>, clamped to the track.</summary>
    public int OffsetFor(int position, int grab)
    {
        var travel = TrackLength - ThumbLength;
        if (travel <= 0 || MaxOffset <= 0) return 0;
        var start = Math.Clamp(position - grab, 0, travel);
        return (int)Math.Round((double)start / travel * MaxOffset);
    }
}
