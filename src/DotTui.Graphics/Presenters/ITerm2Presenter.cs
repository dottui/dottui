// SPDX-License-Identifier: MIT

using System.IO.Compression;
using System.Text;
using DotTui.Graphics.Codecs;

namespace DotTui.Graphics.Presenters;

/// <summary>
/// Thrown when an iTerm2 inline-image payload exceeds the single-sequence size budget
/// (<see cref="ITerm2Presenter.MaxSinglePayloadBytes"/>) and the presenter was not told the target
/// terminal supports the iTerm2 3.5+ multipart file protocol (MultipartFile/FilePart/FileEnd).
/// </summary>
public sealed class ITerm2PayloadTooLargeException : InvalidOperationException
{
    /// <summary>The base64 payload size, in bytes, that exceeded <see cref="Limit"/>.</summary>
    public long PayloadBytes { get; }
    /// <summary>The single-sequence payload size limit that was exceeded.</summary>
    public long Limit { get; }
    /// <summary>Creates the exception with its payload size and the limit it exceeded.</summary>
    /// <param name="payloadBytes">The base64 payload size, in bytes.</param>
    /// <param name="limit">The single-sequence payload size limit.</param>
    public ITerm2PayloadTooLargeException(long payloadBytes, long limit)
        : base($"iTerm2 inline-image base64 payload of {payloadBytes} bytes exceeds the {limit}-byte single-sequence limit and the terminal was not configured as iTerm2 3.5+ (multipart-capable).")
    {
        PayloadBytes = payloadBytes;
        Limit = limit;
    }
}

/// <summary>
/// <see cref="IFrameLayerPresenter"/> that renders <see cref="PixelLease"/> layers as iTerm2 inline
/// images via the OSC 1337 File= protocol. Encodes the source RGBA8 raster as a minimal, hand-written
/// PNG (no third-party codec) and emits exactly
/// <c>OSC 1337;File=inline=1;width=&lt;cells&gt;;height=&lt;cells&gt;;preserveAspectRatio=0:&lt;base64&gt; ST</c>.
/// iTerm2's OSC 1337 protocol carries no image/placement ids to track, so unlike <c>KittyPresenter</c>
/// this presenter retains no cross-frame state at all: <see cref="Commit"/>, <see cref="Invalidate"/> and
/// <see cref="Dispose"/> are all no-ops, and every sequence <see cref="Prepare"/> computes is written
/// directly into the shared frame transaction via <see cref="FrameLayerContext.WriteEpilogue"/>.
/// </summary>
public sealed class ITerm2Presenter : IFrameLayerPresenter
{
    /// <summary>Base64 payload size above which a single OSC 1337 File= sequence is rejected/split.</summary>
    public const int MaxSinglePayloadBytes = 1024 * 1024; // 1 MiB
    /// <summary>Size of each FilePart chunk (of the base64 text) in the multipart protocol.</summary>
    public const int MultipartChunkBytes = 64 * 1024; // 64 KiB

    /// <summary>This presenter's registration id: <c>"dot-tui.images.iterm2"</c>.</summary>
    public const string PresenterId = "dot-tui.images.iterm2";
    /// <inheritdoc/>
    public string Id => PresenterId;

    // iTerm2 output bytes are pinned: filter type 0 on every scanline and the Optimal zlib level.
    private static readonly PngEncodeOptions PngOptions = new() { AdaptiveFilter = false, Compression = CompressionLevel.Optimal };

    private readonly bool _supportsMultipart35;

    /// <param name="supportsMultipart35">Whether the target terminal is known to be iTerm2 3.5+, which
    /// supports the MultipartFile/FilePart/FileEnd protocol for payloads over <see cref="MaxSinglePayloadBytes"/>.
    /// When false, an oversized payload throws <see cref="ITerm2PayloadTooLargeException"/> instead of being sent.</param>
    public ITerm2Presenter(bool supportsMultipart35 = false) => _supportsMultipart35 = supportsMultipart35;

    /// <summary>Builds and writes the OSC 1337 escape sequence(s) for every <see cref="PixelLease"/> in
    /// <paramref name="layers"/> directly into <paramref name="context"/>'s epilogue buffer.</summary>
    public void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers)
    {
        foreach (var layer in layers)
        {
            if (layer is not PixelLease lease) continue;
            var area = lease.Area;
            if (area.IsEmpty) continue;

            // The PNG is encoded at the lease's real raster size; the sequence's width/height (in cells)
            // scale it into the target area, whatever cell size the terminal actually has.
            foreach (var sequence in BuildSequences(lease.Key, lease.Pixels.Span, lease.PixelWidth, lease.PixelHeight, area.Width, area.Height))
                context.WriteEpilogue(sequence);
        }
    }

    /// <summary>No-op: iTerm2's OSC 1337 protocol carries no retained state to finalize.</summary>
    public void Commit() { }

    /// <summary>No-op: iTerm2's OSC 1337 protocol carries no retained state to discard.</summary>
    public void Invalidate() { }

    /// <summary>No-op: iTerm2's OSC 1337 protocol carries no retained state to release.</summary>
    public void Dispose() { }

    /// <summary>
    /// Builds the raw OSC 1337 byte sequence(s) that display an RGBA8 straight-alpha raster of
    /// <paramref name="pixelWidth"/>x<paramref name="pixelHeight"/> pixels across
    /// <paramref name="cellWidth"/>x<paramref name="cellHeight"/> terminal cells. Returns a single
    /// sequence for payloads within <see cref="MaxSinglePayloadBytes"/>; returns multiple
    /// MultipartFile/FilePart/FileEnd sequences for larger payloads when this presenter was
    /// constructed with multipart support; otherwise throws <see cref="ITerm2PayloadTooLargeException"/>.
    /// </summary>
    public IReadOnlyList<byte[]> BuildSequences(string key, ReadOnlySpan<byte> rgba, int pixelWidth, int pixelHeight, int cellWidth, int cellHeight)
    {
        ArgumentNullException.ThrowIfNull(key);
        var png = PngEncoder.Encode(rgba, pixelWidth, pixelHeight, PngOptions);
        var base64 = Convert.ToBase64String(png);

        if (base64.Length <= MaxSinglePayloadBytes)
            return [BuildInlineSequence(base64, cellWidth, cellHeight)];

        if (!_supportsMultipart35)
            throw new ITerm2PayloadTooLargeException(base64.Length, MaxSinglePayloadBytes);

        return BuildMultipartSequences(base64, cellWidth, cellHeight);
    }

    private static byte[] BuildInlineSequence(string base64, int cellWidth, int cellHeight)
    {
        var text = $"\u001b]1337;File=inline=1;width={cellWidth};height={cellHeight};preserveAspectRatio=0:{base64}\u001b\\";
        return Encoding.ASCII.GetBytes(text);
    }

    private static List<byte[]> BuildMultipartSequences(string base64, int cellWidth, int cellHeight)
    {
        var result = new List<byte[]>();
        result.Add(Encoding.ASCII.GetBytes($"\u001b]1337;MultipartFile=inline=1;width={cellWidth};height={cellHeight};preserveAspectRatio=0\u001b\\"));
        for (var offset = 0; offset < base64.Length; offset += MultipartChunkBytes)
        {
            var length = Math.Min(MultipartChunkBytes, base64.Length - offset);
            var chunk = base64.Substring(offset, length);
            result.Add(Encoding.ASCII.GetBytes($"\u001b]1337;FilePart={chunk}\u001b\\"));
        }
        result.Add(Encoding.ASCII.GetBytes("\u001b]1337;FileEnd\u001b\\"));
        return result;
    }
}
