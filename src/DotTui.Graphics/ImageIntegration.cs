// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Graphics.Presenters;

namespace DotTui.Graphics;

/// <summary>Resampling filter used when scaling a source raster into a destination-sized buffer.</summary>
public enum ResampleFilter
{
    /// <summary>Sample the single nearest source pixel.</summary>
    Nearest,
    /// <summary>Blend the four nearest source pixels for smoother scaling.</summary>
    Bilinear,
    /// <summary>Separable Lanczos (a = 3) windowed-sinc filter: the sharpest downscale. The kernel widens with the
    /// downscale factor, colour is filtered premultiplied by alpha, and channels are clamped to 0-255.</summary>
    Lanczos3
}

/// <summary>Chooses the presenter ID a submitted <see cref="PixelLease"/> should target, given a
/// caller-requested <see cref="ImageProtocol"/> and the terminal's negotiated capabilities. The
/// auto preference is Kitty, then positively identified iTerm2, then
/// positively identified Sixel with known pixel geometry, else cell Blocks. An explicit unsupported
/// protocol fails clearly (<see cref="NotSupportedException"/>) rather than silently substituting
/// another protocol.</summary>
public static class ImageProtocolNegotiator
{
    /// <summary>Resolves <paramref name="requested"/> to a concrete presenter ID given <paramref name="capabilities"/> (or defaults, if <see langword="null"/>).</summary>
    /// <exception cref="NotSupportedException">A specific protocol was requested but is not supported by <paramref name="capabilities"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="requested"/> is not a recognized <see cref="ImageProtocol"/> value.</exception>
    public static string Negotiate(ImageProtocol requested, TerminalCapabilities? capabilities)
    {
        var caps = capabilities ?? new TerminalCapabilities();
        return requested switch
        {
            ImageProtocol.Auto => NegotiateAuto(caps),
            ImageProtocol.Kitty => caps.KittyGraphics == CapabilityState.Supported
                ? KittyPresenter.PresenterId
                : throw new NotSupportedException("Kitty graphics protocol was requested explicitly but is not supported by the negotiated terminal capabilities."),
            ImageProtocol.ITerm2 => caps.Iterm2Images == CapabilityState.Supported
                ? ITerm2Presenter.PresenterId
                : throw new NotSupportedException("iTerm2 inline-image protocol was requested explicitly but is not supported by the negotiated terminal capabilities."),
            ImageProtocol.Sixel => caps.Sixel == CapabilityState.Supported && caps.CellPixelWidth > 0 && caps.CellPixelHeight > 0
                ? SixelPresenter.PresenterId
                : throw new NotSupportedException("Sixel protocol was requested explicitly but is not supported, or the terminal's cell pixel geometry is unknown, by the negotiated terminal capabilities."),
            ImageProtocol.Blocks => BlocksPresenter.PresenterId,
            _ => throw new ArgumentOutOfRangeException(nameof(requested)),
        };
    }

    private static string NegotiateAuto(TerminalCapabilities caps)
    {
        if (caps.KittyGraphics == CapabilityState.Supported) return KittyPresenter.PresenterId;
        if (caps.Iterm2Images == CapabilityState.Supported) return ITerm2Presenter.PresenterId;
        if (caps.Sixel == CapabilityState.Supported && caps.CellPixelWidth > 0 && caps.CellPixelHeight > 0) return SixelPresenter.PresenterId;
        return BlocksPresenter.PresenterId;
    }
}

/// <summary>Options controlling how <see cref="ImageFrameExtensions.DrawImage"/> fits and negotiates an
/// <see cref="ImageSource"/> into a target cell area.</summary>
public readonly record struct ImageOptions
{
    /// <summary>Fit.</summary>
    public ImageFit Fit { get; init; } = ImageFit.Contain;
    /// <summary>Protocol.</summary>
    public ImageProtocol Protocol { get; init; } = ImageProtocol.Auto;
    /// <summary>Capabilities.</summary>
    public TerminalCapabilities? Capabilities { get; init; } = null;
    /// <summary>DefaultCellPixelWidth.</summary>
    public int DefaultCellPixelWidth { get; init; } = 8;
    /// <summary>DefaultCellPixelHeight.</summary>
    public int DefaultCellPixelHeight { get; init; } = 16;
    /// <summary>Creates the options with their defaults. <c>default(ImageOptions)</c> does not run this and has every member zero.</summary>
    public ImageOptions() { }
}

/// <summary>Extension methods for compositing decoded images onto a <see cref="Frame"/>.</summary>
public static class ImageFrameExtensions
{
    /// <summary>Composites <paramref name="image"/>'s first frame into <paramref name="area"/> (cell
    /// space) by acquiring a <see cref="PixelLease"/> and submitting it via <see cref="Frame.SubmitLayer"/>
    /// - the sole path by which <c>DotTui.Graphics</c> reaches the terminal; nothing here writes to the
    /// transport directly. Multi-frame (animated) sources always render their first frame: <see cref="ImageFrame"/>
    /// carries no per-frame delay/disposal metadata to drive playback timing, so animation is out of scope
    /// for this extension until that model gains one.</summary>
    public static void DrawImage(this Frame frame, ImageSource image, Rect area, ImageOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (area.Width <= 0 || area.Height <= 0) return;
        var presenterId = ImageProtocolNegotiator.Negotiate(options.Protocol, options.Capabilities);
        var caps = options.Capabilities;
        var cellPixelWidth = caps is { CellPixelWidth: > 0 } ? caps.CellPixelWidth : options.DefaultCellPixelWidth;
        var cellPixelHeight = caps is { CellPixelHeight: > 0 } ? caps.CellPixelHeight : options.DefaultCellPixelHeight;
        var destWidth = checked(area.Width * cellPixelWidth);
        var destHeight = checked(area.Height * cellPixelHeight);

        // ImageSource.GetFrameAsync never actually suspends (every frame is already decoded into memory
        // at construction) so synchronously unwrapping it here cannot deadlock or block on real I/O.
        var sourceFrame = image.GetFrameAsync(0).GetAwaiter().GetResult();
        try
        {
            using var dest = new PixelSurface(destWidth, destHeight);
            dest.Clear(0, 0, 0, 0);
            var (srcRect, dstRect) = RasterCanvas.ComputeFit(sourceFrame.Width, sourceFrame.Height, destWidth, destHeight, options.Fit);
            if (srcRect.Width > 0 && srcRect.Height > 0 && dstRect.Width > 0 && dstRect.Height > 0)
                RasterCanvas.Resample(sourceFrame.Pixels.Span, sourceFrame.Width, srcRect, dest, dstRect, ResampleFilter.Bilinear);
            var key = $"image:{image.GetHashCode():x8}:{area.X},{area.Y},{area.Width}x{area.Height}";
            frame.SubmitLayer(new PixelLease(key, area, dest, presenterId));
        }
        finally { sourceFrame.Dispose(); }
    }
}
