// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Numerics;

namespace DotTui.Graphics;

using DotTui;

/// <summary>Bounds for decoding a single image: a decoder must reject input that would exceed
/// either limit before allocating. Options may only lower these built-in limits; raising them
/// requires an explicit application policy and still cannot bypass checked dimensions or
/// cancellation.</summary>
public readonly record struct ImageDecodeOptions
{
    /// <summary>Maximum decoded pixel count (width &#215; height) for a single frame.</summary>
    public int MaxDecodedPixels { get; init; } = 16_777_216;
    /// <summary>Maximum total decoded byte budget live at once across all frames of an animated source.</summary>
    public long MaxLiveBytes { get; init; } = 134_217_728;
    /// <summary>Creates the options with their defaults. <c>default(ImageDecodeOptions)</c> does not run this and has every member zero.</summary>
    public ImageDecodeOptions() { }

}

/// <summary>A pooled RGBA8 (straight alpha, 4 bytes/pixel) raster buffer rented from
/// <see cref="ArrayPool{T}"/>. Must be disposed to return its backing array to the pool.</summary>
public sealed class PixelSurface : IDisposable
{
    private byte[]? _pixels;
    /// <summary>The width in pixels.</summary>
    public int Width { get; }
    /// <summary>The height in pixels.</summary>
    public int Height { get; }
    /// <summary>The number of bytes per row (<see cref="Width"/> &#215; 4).</summary>
    public int Stride { get; }
    /// <summary>The raw RGBA8 pixel bytes: exactly <see cref="Stride"/> &#215; <see cref="Height"/> bytes, never the
    /// larger pooled rental behind them.</summary>
    /// <exception cref="ObjectDisposedException">The surface has been disposed.</exception>
    public ReadOnlyMemory<byte> Pixels => (_pixels ?? throw new ObjectDisposedException(nameof(PixelSurface))).AsMemory(0, Stride * Height);
    /// <summary>Rents a zero-initialized backing buffer sized for <paramref name="width"/> &#215; <paramref name="height"/> RGBA8 pixels.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is negative, or their product exceeds the internal pixel-count ceiling.</exception>
    public PixelSurface(int width, int height) { if (width < 0 || height < 0 || (long)width * height > 16_777_216) throw new ArgumentOutOfRangeException(); Width = width; Height = height; Stride = checked(width * 4); var length = checked(Stride * height); _pixels = ArrayPool<byte>.Shared.Rent(Math.Max(1, length)); _pixels.AsSpan(0, length).Clear(); }
    /// <summary>Returns the RGBA8 bytes of row <paramref name="y"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is outside <see cref="Height"/>.</exception>
    /// <exception cref="ObjectDisposedException">The surface has been disposed.</exception>
    public Span<byte> GetRow(int y) { if ((uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(y)); return (_pixels ?? throw new ObjectDisposedException(nameof(PixelSurface))).AsSpan(y * Stride, Stride); }
    /// <summary>Fills every pixel with the given RGBA8 color.</summary>
    /// <exception cref="ObjectDisposedException">The surface has been disposed.</exception>
    public void Clear(byte r, byte g, byte b, byte a = 255) { var p = _pixels ?? throw new ObjectDisposedException(nameof(PixelSurface)); for (var i = 0; i < Width * Height; i++) { p[i * 4] = r; p[i * 4 + 1] = g; p[i * 4 + 2] = b; p[i * 4 + 3] = a; } }
    /// <summary>Returns the backing array to the shared <see cref="ArrayPool{T}"/>. Safe to call more than once.</summary>
    public void Dispose() { var p = Interlocked.Exchange(ref _pixels, null); if (p is not null) ArrayPool<byte>.Shared.Return(p); }
}

/// <summary>Software rasterizer that draws directly into a <see cref="PixelSurface"/> using
/// normalized (0-1) RGBA <see cref="Vector4"/> colors.</summary>
public sealed class RasterCanvas
{
    /// <summary>The backing pixel surface this canvas draws into.</summary>
    public PixelSurface Surface { get; }
    /// <summary>Creates a canvas that draws into <paramref name="surface"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> is <see langword="null"/>.</exception>
    public RasterCanvas(PixelSurface surface) => Surface = surface ?? throw new ArgumentNullException(nameof(surface));
    /// <summary>Fills <paramref name="area"/> (clipped to <see cref="Surface"/>'s bounds) with <paramref name="color"/>.</summary>
    public void Fill(Rect area, Vector4 color) { var c = ToBytes(color); var clipped = area.Intersect(new Rect(0, 0, Surface.Width, Surface.Height)); for (var y = clipped.Y; y < clipped.Bottom; y++) for (var x = clipped.X; x < clipped.Right; x++) { var p = Surface.GetRow(y).Slice(x * 4, 4); c.CopyTo(p); } }
    /// <summary>Sets a single pixel to <paramref name="color"/>; out-of-bounds coordinates are silently ignored.</summary>
    public void SetPixel(int x, int y, Vector4 color) { if ((uint)x >= (uint)Surface.Width || (uint)y >= (uint)Surface.Height) return; ToBytes(color).CopyTo(Surface.GetRow(y).Slice(x * 4, 4)); }
    /// <summary>Draws a Bresenham line from <paramref name="a"/> to <paramref name="b"/> in <paramref name="color"/>.</summary>
    public void Line(Point a, Point b, Vector4 color) { var dx = Math.Abs(b.X - a.X); var sx = a.X < b.X ? 1 : -1; var dy = -Math.Abs(b.Y - a.Y); var sy = a.Y < b.Y ? 1 : -1; var err = dx + dy; var x = a.X; var y = a.Y; while (true) { SetPixel(x, y, color); if (x == b.X && y == b.Y) break; var e2 = 2 * err; if (e2 >= dy) { err += dy; x += sx; } if (e2 <= dx) { err += dx; y += sy; } } }
    private static byte[] ToBytes(Vector4 c) => [(byte)Math.Clamp(c.X * 255, 0, 255), (byte)Math.Clamp(c.Y * 255, 0, 255), (byte)Math.Clamp(c.Z * 255, 0, 255), (byte)Math.Clamp(c.W * 255, 0, 255)];


    /// <summary>Computes CSS object-fit-style source/destination pixel sub-rectangles for scaling a
    /// <paramref name="sourceWidth"/>x<paramref name="sourceHeight"/> raster into a
    /// <paramref name="destWidth"/>x<paramref name="destHeight"/> canvas under <paramref name="fit"/>.
    /// <see cref="ImageFit.Contain"/>/<see cref="ImageFit.None"/> letterbox (destination pixels outside
    /// the returned dest rect are left untouched - callers should pre-clear to transparent);
    /// <see cref="ImageFit.Cover"/> crops the source; <see cref="ImageFit.Fill"/> stretches without
    /// preserving aspect ratio.</summary>
    public static (Rect Source, Rect Dest) ComputeFit(int sourceWidth, int sourceHeight, int destWidth, int destHeight, ImageFit fit)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || destWidth <= 0 || destHeight <= 0) return (new Rect(0, 0, 0, 0), new Rect(0, 0, 0, 0));
        switch (fit)
        {
            case ImageFit.Fill:
                return (new Rect(0, 0, sourceWidth, sourceHeight), new Rect(0, 0, destWidth, destHeight));
            case ImageFit.Cover:
                {
                    var scale = Math.Max((double)destWidth / sourceWidth, (double)destHeight / sourceHeight);
                    var cropW = Math.Clamp((int)Math.Round(destWidth / scale), 1, sourceWidth);
                    var cropH = Math.Clamp((int)Math.Round(destHeight / scale), 1, sourceHeight);
                    return (new Rect((sourceWidth - cropW) / 2, (sourceHeight - cropH) / 2, cropW, cropH), new Rect(0, 0, destWidth, destHeight));
                }
            case ImageFit.None:
                {
                    var w = Math.Min(sourceWidth, destWidth); var h = Math.Min(sourceHeight, destHeight);
                    return (new Rect((sourceWidth - w) / 2, (sourceHeight - h) / 2, w, h), new Rect((destWidth - w) / 2, (destHeight - h) / 2, w, h));
                }
            default: // Contain
                {
                    var scale = Math.Min((double)destWidth / sourceWidth, (double)destHeight / sourceHeight);
                    var w = Math.Max(1, (int)Math.Round(sourceWidth * scale));
                    var h = Math.Max(1, (int)Math.Round(sourceHeight * scale));
                    return (new Rect(0, 0, sourceWidth, sourceHeight), new Rect((destWidth - w) / 2, (destHeight - h) / 2, w, h));
                }
        }
    }

    /// <summary>Resamples the <paramref name="srcRect"/> sub-region of a flat straight-alpha RGBA8
    /// <paramref name="source"/> raster (<paramref name="sourceStrideWidth"/> pixels wide) into the
    /// <paramref name="dstRect"/> sub-region of <paramref name="dest"/>, scaling as needed.</summary>
    public static void Resample(ReadOnlySpan<byte> source, int sourceStrideWidth, Rect srcRect, PixelSurface dest, Rect dstRect, ResampleFilter filter)
    {
        if (dstRect.Width <= 0 || dstRect.Height <= 0 || srcRect.Width <= 0 || srcRect.Height <= 0) return;
        if (filter == ResampleFilter.Lanczos3)
        {
            Lanczos.Resample(source, sourceStrideWidth, srcRect, dest, dstRect);
            return;
        }
        var srcStrideBytes = sourceStrideWidth * 4;
        for (var dy = 0; dy < dstRect.Height; dy++)
        {
            var destRow = dest.GetRow(dstRect.Y + dy).Slice(dstRect.X * 4, dstRect.Width * 4);
            for (var dx = 0; dx < dstRect.Width; dx++)
            {
                var sx = (dx + 0.5) * srcRect.Width / dstRect.Width - 0.5 + srcRect.X;
                var sy = (dy + 0.5) * srcRect.Height / dstRect.Height - 0.5 + srcRect.Y;
                if (filter == ResampleFilter.Nearest)
                {
                    var ix = Math.Clamp((int)Math.Round(sx), srcRect.X, srcRect.Right - 1);
                    var iy = Math.Clamp((int)Math.Round(sy), srcRect.Y, srcRect.Bottom - 1);
                    source.Slice(iy * srcStrideBytes + ix * 4, 4).CopyTo(destRow.Slice(dx * 4, 4));
                }
                else
                {
                    var x0 = (int)Math.Floor(sx); var y0 = (int)Math.Floor(sy);
                    var fx = sx - x0; var fy = sy - y0;
                    var x0C = Math.Clamp(x0, srcRect.X, srcRect.Right - 1); var x1C = Math.Clamp(x0 + 1, srcRect.X, srcRect.Right - 1);
                    var y0C = Math.Clamp(y0, srcRect.Y, srcRect.Bottom - 1); var y1C = Math.Clamp(y0 + 1, srcRect.Y, srcRect.Bottom - 1);
                    for (var c = 0; c < 4; c++)
                    {
                        var p00 = source[y0C * srcStrideBytes + x0C * 4 + c];
                        var p10 = source[y0C * srcStrideBytes + x1C * 4 + c];
                        var p01 = source[y1C * srcStrideBytes + x0C * 4 + c];
                        var p11 = source[y1C * srcStrideBytes + x1C * 4 + c];
                        var top = p00 + (p10 - p00) * fx;
                        var bot = p01 + (p11 - p01) * fx;
                        destRow[dx * 4 + c] = (byte)Math.Clamp(Math.Round(top + (bot - top) * fy), 0, 255);
                    }
                }
            }
        }
    }
}
/// <summary>A single decoded RGBA8 image frame owning its pixel buffer.</summary>
public sealed class ImageFrame : IDisposable
{
    private PixelSurface? _surface;
    /// <summary>The frame width in pixels, or 0 if disposed.</summary>
    public int Width => _surface?.Width ?? 0;
    /// <summary>The frame height in pixels, or 0 if disposed.</summary>
    public int Height => _surface?.Height ?? 0;
    /// <summary>The raw RGBA8 pixel bytes.</summary>
    /// <exception cref="ObjectDisposedException">The frame has been disposed.</exception>
    public ReadOnlyMemory<byte> Pixels => _surface?.Pixels ?? throw new ObjectDisposedException(nameof(ImageFrame));
    internal ImageFrame(PixelSurface surface) => _surface = surface;
    /// <summary>Hands the surface to the caller, leaving this frame empty so disposing it releases nothing.</summary>
    internal PixelSurface Detach() => Interlocked.Exchange(ref _surface, null) ?? throw new ObjectDisposedException(nameof(ImageFrame));
    /// <summary>Disposes the underlying pixel surface. Safe to call more than once.</summary>
    public void Dispose() { _surface?.Dispose(); _surface = null; }
}
/// <summary>An immutable, fully decoded still or multi-frame (animated) image, holding every frame's pixels in memory.</summary>
public sealed class ImageSource : IDisposable
{
    private readonly ImageFrame[] _frames;
    /// <summary>The width in pixels of every frame.</summary>
    public int Width { get; }
    /// <summary>The height in pixels of every frame.</summary>
    public int Height { get; }
    /// <summary>The number of frames; 1 for a still image.</summary>
    public int FrameCount => _frames.Length;
    internal ImageSource(ImageFrame[] frames) { _frames = frames; Width = frames.Length == 0 ? 0 : frames[0].Width; Height = frames.Length == 0 ? 0 : frames[0].Height; }
    /// <summary>Returns a fresh copy of the frame at <paramref name="index"/>; the caller owns and must dispose the returned <see cref="ImageFrame"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside <see cref="FrameCount"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public ValueTask<ImageFrame> GetFrameAsync(int index, CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); if ((uint)index >= (uint)_frames.Length) throw new ArgumentOutOfRangeException(nameof(index)); var p = new PixelSurface(Width, Height); var src = _frames[index].Pixels.Span; for (var y = 0; y < Height; y++) src.Slice(y * p.Stride, p.Stride).CopyTo(p.GetRow(y)); return ValueTask.FromResult(new ImageFrame(p)); }
    /// <summary>Disposes every owned frame.</summary>
    public void Dispose() { foreach (var f in _frames) f.Dispose(); }
}
/// <summary>A codec that recognizes and decodes one image container format.</summary>
public interface IImageDecoder
{
    /// <summary>A stable identifier for this decoder (e.g. "png").</summary>
    string Id { get; }
    /// <summary>Returns <see langword="true"/> if <paramref name="header"/> (the input's leading bytes) matches this format's signature.</summary>
    bool CanDecode(ReadOnlySpan<byte> header);
    /// <summary>Decodes <paramref name="input"/> (positioned at the start of the file) into an <see cref="ImageSource"/>, honoring <paramref name="options"/>'s limits.</summary>
    ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default);
}
/// <summary>A registry of <see cref="IImageDecoder"/>s that dispatches decoding to whichever registered decoder recognizes the input's header.</summary>
public sealed class ImageDecoder : IDisposable
{
    private readonly Dictionary<string, IImageDecoder> _decoders = [];
    /// <summary>Registers a decoder under its <see cref="IImageDecoder.Id"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="decoder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A decoder with the same <see cref="IImageDecoder.Id"/> is already registered.</exception>
    public void Register(IImageDecoder decoder) { ArgumentNullException.ThrowIfNull(decoder); if (!_decoders.TryAdd(decoder.Id, decoder)) throw new InvalidOperationException("Duplicate image decoder id."); }
    /// <summary>Removes the decoder registered under <paramref name="id"/>, if any.</summary>
    /// <returns><see langword="true"/> if a decoder was removed.</returns>
    public bool Unregister(string id) => _decoders.Remove(id);
    /// <summary>Peeks at <paramref name="input"/>'s header and dispatches to the first registered decoder that recognizes it, rewinding the stream first.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedImageFormatException">No registered decoder recognizes the input.</exception>
    public async ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default) { ArgumentNullException.ThrowIfNull(input); var header = new byte[16]; var n = await input.ReadAsync(header, cancellationToken); input.Position = 0; foreach (var d in _decoders.Values.ToArray()) if (d.CanDecode(header.AsSpan(0, n))) return await d.DecodeAsync(input, options, cancellationToken); throw new UnsupportedImageFormatException("No registered decoder accepts the input."); }
    /// <summary>Disposes every registered decoder that implements <see cref="IDisposable"/> and clears the registry.</summary>
    public void Dispose() { foreach (var d in _decoders.Values) if (d is IDisposable disposable) disposable.Dispose(); _decoders.Clear(); }
}
/// <summary>How an image is scaled to fit its target area.</summary>
public enum ImageFit
{
    /// <summary>Scale to fit entirely within the target, preserving aspect ratio, letterboxing any leftover space.</summary>
    Contain,
    /// <summary>Scale to fill the target entirely, preserving aspect ratio, cropping any overflow.</summary>
    Cover,
    /// <summary>Stretch to exactly fill the target, ignoring aspect ratio.</summary>
    Fill,
    /// <summary>Draw at native size, centered, cropping or letterboxing as needed.</summary>
    None
}
/// <summary>The terminal image protocol used to present a decoded image.</summary>
public enum ImageProtocol
{
    /// <summary>Negotiate the best available protocol from the terminal's reported capabilities.</summary>
    Auto,
    /// <summary>Cell-based color block fallback; always supported.</summary>
    Blocks,
    /// <summary>The Kitty terminal graphics protocol.</summary>
    Kitty,
    /// <summary>The Sixel bitmap graphics protocol.</summary>
    Sixel,
    /// <summary>The iTerm2 inline-image protocol.</summary>
    ITerm2
}
/// <summary>A retained-mode control that draws an <see cref="ImageSource"/> into its bounds.</summary>
public sealed class ImageView : Control
{
    /// <summary>The image to draw; nothing is drawn while <see langword="null"/>.</summary>
    public ImageSource? Source { get; init; }
    /// <summary>How the image is scaled into <see cref="Control.Bounds"/>.</summary>
    public ImageFit Fit { get; init; } = ImageFit.Contain;
    /// <summary>The terminal image protocol to negotiate.</summary>
    public ImageProtocol Protocol { get; init; } = ImageProtocol.Auto;
    /// <summary>Draws <see cref="Source"/> into <see cref="Control.Bounds"/> via <see cref="ImageFrameExtensions.DrawImage"/>.</summary>
    protected override void RenderCore(Frame frame)
    {
        if (Source is null) return;
        frame.DrawImage(Source, Bounds, new ImageOptions { Fit = Fit, Protocol = Protocol, Capabilities = Application.Capabilities });
    }
}
/// <summary>An owned <see cref="IFrameLayer"/> carrying decoded RGBA8 pixels bound for one presenter, valid until the owning frame transaction disposes it.
/// The raster's pixel dimensions travel with it, so presenters never have to infer them from a cell size that might not match the one the producer used.</summary>
public sealed class PixelLease : IFrameLayer
{
    private byte[]? _pixels;
    /// <summary>The presenter ID this layer targets (e.g. Kitty, Sixel, iTerm2, cell blocks).</summary>
    public string PresenterId { get; }
    /// <summary>A stable key identifying this layer's logical image/placement across frames.</summary>
    public string Key { get; }
    /// <summary>The cell-space area this layer occupies.</summary>
    public Rect Area { get; }
    /// <summary>The raster's width in pixels.</summary>
    public int PixelWidth { get; }
    /// <summary>The raster's height in pixels.</summary>
    public int PixelHeight { get; }
    /// <summary>The RGBA8 pixel bytes for <see cref="Area"/>: <see cref="PixelWidth"/> &#215; <see cref="PixelHeight"/> &#215; 4 bytes, row-major.</summary>
    /// <exception cref="ObjectDisposedException">The lease has been disposed.</exception>
    public ReadOnlyMemory<byte> Pixels => _pixels ?? throw new ObjectDisposedException(nameof(PixelLease));
    /// <summary>Creates a lease over a copy of <paramref name="pixels"/>, a <paramref name="pixelWidth"/> &#215; <paramref name="pixelHeight"/> RGBA8 raster shown in <paramref name="area"/>, targeting <paramref name="presenterId"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pixelWidth"/> or <paramref name="pixelHeight"/> is not positive.</exception>
    /// <exception cref="ArgumentException"><paramref name="pixels"/> is not exactly <paramref name="pixelWidth"/> &#215; <paramref name="pixelHeight"/> &#215; 4 bytes.</exception>
    public PixelLease(string key, Rect area, ReadOnlyMemory<byte> pixels, int pixelWidth, int pixelHeight, string presenterId = "dot-tui.images.blocks")
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        if ((long)pixelWidth * pixelHeight * 4 != pixels.Length)
            throw new ArgumentException($"PixelLease '{key}' pixel buffer is {pixels.Length} bytes, not the {pixelWidth}x{pixelHeight} RGBA8 raster ({(long)pixelWidth * pixelHeight * 4} bytes) it claims to be.", nameof(pixels));
        Key = key; Area = area; PixelWidth = pixelWidth; PixelHeight = pixelHeight; _pixels = pixels.ToArray(); PresenterId = presenterId;
    }
    /// <summary>Creates a lease over a copy of <paramref name="surface"/>'s pixels, taking the raster dimensions from the surface itself.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="surface"/> has a zero width or height.</exception>
    public PixelLease(string key, Rect area, PixelSurface surface, string presenterId = "dot-tui.images.blocks")
        : this(key, area, (surface ?? throw new ArgumentNullException(nameof(surface))).Pixels, surface.Width, surface.Height, presenterId) { }
    /// <summary>Releases the owned pixel buffer. Safe to call more than once.</summary>
    public void Dispose() { _pixels = null; }
}
