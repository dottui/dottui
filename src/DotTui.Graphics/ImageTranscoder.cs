// SPDX-License-Identifier: MIT

using DotTui.Graphics.Codecs;

namespace DotTui.Graphics;

/// <summary>
/// Decode, orient and resize helpers for preparing an image for encoding with <see cref="PngEncoder"/> or
/// <see cref="JpegEncoder"/>: decode with the built-in decoders, undo EXIF orientation, then shrink with a
/// high-quality filter.
/// </summary>
public static class ImageTranscoder
{
    /// <summary>Decodes the first frame of <paramref name="input"/> with the built-in decoders (PNG, JPEG, GIF, BMP and
    /// QOI) and, for JPEG, applies the EXIF orientation so the pixels are upright.</summary>
    /// <param name="input">The image bytes, read from the stream's current position to its end. The stream need not be seekable.</param>
    /// <param name="options">The decode limits; see <see cref="ImageDecodeOptions"/>.</param>
    /// <param name="cancellationToken">Cancels buffering and decoding.</param>
    /// <returns>A surface the caller owns and must dispose.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedImageFormatException">No built-in decoder recognises the input.</exception>
    /// <exception cref="ImageDecodeException">The input is malformed or exceeds <paramref name="options"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async ValueTask<PixelSurface> DecodeOrientedAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;

        using var decoders = new ImageDecoder();
        var jpeg = new JpegDecoder();
        decoders.Register(new PngDecoder());
        decoders.Register(jpeg);
        decoders.Register(new GifDecoder());
        decoders.Register(new BmpDecoder());
        decoders.Register(new QoiDecoder());

        using var source = await decoders.DecodeAsync(buffer, options, cancellationToken).ConfigureAwait(false);
        var surface = (await source.GetFrameAsync(0, cancellationToken).ConfigureAwait(false)).Detach();

        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (!jpeg.CanDecode(bytes)) return surface;
        var orientation = ExifOrientation.Read(bytes);
        if (orientation == 1) return surface;
        try { return ExifOrientation.Apply(surface, orientation); }
        finally { surface.Dispose(); }
    }

    /// <summary>Returns a new <paramref name="width"/> x <paramref name="height"/> surface holding <paramref name="source"/>
    /// scaled to fit. The source is left untouched and stays owned by the caller.</summary>
    /// <param name="source">The pixels to scale.</param>
    /// <param name="width">The target width in pixels (at least 1).</param>
    /// <param name="height">The target height in pixels (at least 1).</param>
    /// <param name="filter">The resampling filter; Lanczos3 is sharpest for large downscales.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="source"/> has no pixels.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive, or the target exceeds the surface pixel limit.</exception>
    public static PixelSurface Resize(PixelSurface source, int width, int height, ResampleFilter filter = ResampleFilter.Lanczos3)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (source.Width == 0 || source.Height == 0) throw new ArgumentException("The source surface has no pixels.", nameof(source));

        var result = new PixelSurface(width, height);
        RasterCanvas.Resample(source.Pixels.Span, source.Width, new Rect(0, 0, source.Width, source.Height), result, new Rect(0, 0, width, height), filter);
        return result;
    }
}
