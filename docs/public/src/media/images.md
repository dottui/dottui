# Images

`DotTui.Graphics` decodes common raster formats into managed pixel buffers, then presents them to the terminal through whichever image protocol the connected terminal actually supports - falling back to plain styled cells when it supports none.

## Decoders

Every decoder implements `IImageDecoder`:

```csharp
public interface IImageDecoder
{
    string Id { get; }
    bool CanDecode(ReadOnlySpan<byte> header);
    ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default);
}
```

`ImageDecodeOptions` bounds decoding (`MaxDecodedPixels`, `MaxLiveBytes`) so a hostile or malformed file fails fast rather than exhausting memory. `new ImageDecodeOptions()` applies the defaults (16,777,216 pixels, 128 MiB live); only `default(ImageDecodeOptions)` is all zeros, which rejects every image. `ImageDecoder` is the registry: `Register`/`Unregister` plus a `DecodeAsync` that snapshots the registry before dispatching, so unregistering a decoder mid-decode can't invalidate one already running.

`src/DotTui.Graphics/Codecs/` ships five decoders, each managed and dependency-free:

| Decoder | Covers |
|---|---|
| `PngDecoder` | PNG colour types 0/2/3/4/6, bit depths 1/2/4/8/16, all five scanline filters, Adam7 interlacing, tRNS transparency, and APNG animation (`acTL`/`fcTL`/`fdAT`) with dispose-op and blend-op compositing. Inflation goes through the BCL's `ZLibStream`; CRC32 validation is hand-written (PNG/zlib polynomial `0xEDB88320`). |
| `JpegDecoder` | Baseline and progressive Huffman JPEG (ITU-T T.81): grayscale/YCbCr/RGB/CMYK. No arithmetic coding, no lossless/differential modes, and EXIF/JFIF orientation metadata is intentionally not applied by the decoder itself - pixels come out in native raster order. `ExifOrientation` and `ImageTranscoder.DecodeOrientedAsync` (see [Encoding and resizing](#encoding-and-resizing)) apply it on request. |
| `GifDecoder` | GIF87a/GIF89a: global/local colour tables, hand-written variable-code-size (2–12 bit) LZW with the standard "early change" quirk, 4-pass interlacing, and multi-frame animation composited per each Graphic Control Extension's disposal method and transparent colour index. |
| `BmpDecoder` | Uncompressed (`BI_RGB`) and bitfield-compressed (`BI_BITFIELDS`) Windows BMP across the `BITMAPINFOHEADER`/`BITMAPV4HEADER`/`BITMAPV5HEADER` DIB header variants. RLE4/RLE8/JPEG/PNG-in-BMP compression is recognised and rejected as unsupported rather than decoded. |
| `QoiDecoder` | The "Quite OK Image" format: a 14-byte header followed by RGB/RGBA/INDEX/DIFF/LUMA/RUN chunks and an 8-byte end marker. |

A decoder that cannot handle a format raises a typed `ImageDecodeException` (with a stable `Code` and byte `Offset`) or `UnsupportedImageFormatException` rather than guessing - malformed input never silently produces wrong pixels.

## Presenting an image

`ImageFrameExtensions.DrawImage` is the single entry point from application code:

```csharp
public static void DrawImage(this Frame frame, ImageSource image, Rect area, ImageOptions options);
```

It fits the image's first frame into `area` (cell space) per `options.Fit` (`Contain`/`Cover`/`Fill`/`None`), resamples it into a raster sized to `area` times the negotiated cell-pixel geometry, and submits the result to `Frame.SubmitLayer` - the only path by which `DotTui.Graphics` reaches the terminal; nothing in the codec or presenter layer writes to the transport directly. Multi-frame (animated) sources always render their first frame: `ImageFrame` carries no per-frame delay/disposal metadata to drive playback timing, so `DrawImage` does not play animations back.

`ImageOptions` is a record struct with `Fit` (default `Contain`), `Protocol` (`Auto`/`Kitty`/`Sixel`/`ITerm2`/`Blocks`, default `Auto`), an optional `Capabilities` snapshot and `DefaultCellPixelWidth`/`DefaultCellPixelHeight` (8 and 16), the cell geometry used when the terminal reports none.

For the retained tree, `ImageView` is a `Control` that does this for you: `new ImageView { Source = image, Fit = ImageFit.Cover, Protocol = ImageProtocol.Auto }` draws the image into its `Bounds` through `DrawImage` with the application's negotiated `Capabilities`. Nothing is drawn while `Source` is null.

## Protocol negotiation

`ImageProtocolNegotiator.Negotiate` decides which presenter ID a submitted layer targets:

```csharp
public static string Negotiate(ImageProtocol requested, TerminalCapabilities? capabilities)
```

For `ImageProtocol.Auto` the preference order is: negotiated **Kitty**, then positively identified **iTerm2**, then positively identified **Sixel** with known cell-pixel geometry, else cell **Blocks**. Requesting a specific protocol explicitly is stricter: if the terminal's negotiated `TerminalCapabilities` don't support it (or, for Sixel, the cell-pixel size is unknown), `Negotiate` throws `NotSupportedException` rather than silently substituting a different protocol.

## Pixel layers carry their own size

Everything a presenter draws arrives as a `PixelLease`: a cell-space `Area`, an RGBA8 buffer, and that buffer's raster size, `PixelWidth` × `PixelHeight`.

```csharp
public PixelLease(string key, Rect area, ReadOnlyMemory<byte> pixels, int pixelWidth, int pixelHeight, string presenterId = BlocksPresenter.PresenterId);
public PixelLease(string key, Rect area, PixelSurface surface, string presenterId = BlocksPresenter.PresenterId);
```

The constructor throws if the buffer is not exactly `pixelWidth × pixelHeight × 4` bytes, so a malformed layer fails where it is made, not mid-frame inside a presenter. Prefer the `PixelSurface` overload, which takes the size from the surface you drew into.

Presenters never infer the raster size from a cell size. Producers such as `DrawImage` and `SceneView` size their rasters from the negotiated cell geometry (`TerminalCapabilities.CellPixelWidth`/`CellPixelHeight`, or 8×16 when unknown). Each presenter then uses the lease's own dimensions:

- Kitty transmits them as `s`/`v` and places the image into `Area`'s cells.
- iTerm2 encodes a PNG at that size and scales it to `Area`.
- Sixel paints it at native size.
- Blocks samples each cell's share of the raster proportionally, so a raster that does not divide evenly into the cell grid still renders.

A producer and a presenter therefore cannot disagree about the geometry, whatever cell size the terminal reports.

## Presenters

Four presenters implement `IFrameLayerPresenter`, one per protocol, each registered under a stable `PresenterId`:

- **`KittyPresenter`** (`dot-tui.images.kitty`) - emits the Kitty graphics protocol directly as raw RGBA (`f=32,t=d`), so it never needs a PNG/zlib encoder. Every command carries `q=2` (quiet), so it never waits on or parses the terminal's asynchronous APC acknowledgement.
- **`SixelPresenter`** (via `SixelColorQuantizer` and `SixelEncoder`) - quantizes to at most a caller-chosen palette size using deterministic median-cut, then encodes a DECSIXEL sequence. Sixel has no retained-placement protocol like Kitty, so the presenter re-emits the full raster only when a layer's content hash changes since the last committed frame, tracked by an FNV-1a hash keyed by `IFrameLayer.Key`.
- **`ITerm2Presenter`** - encodes the source raster with `PngEncoder` (filter type 0, `Optimal` compression; see [Encoding and resizing](#encoding-and-resizing)) and emits `OSC 1337;File=inline=1;width=<cells>;height=<cells>;preserveAspectRatio=0:<base64> ST`. A payload exceeding the single-sequence size budget without multipart support throws `ITerm2PayloadTooLargeException`.
- **`BlocksPresenter`** - the universal fallback: downsamples the RGBA raster directly into styled terminal cells via `FrameLayerContext.PaintFallback`. It never emits raw escape sequences and needs no capability negotiation, so it is always available. `BlocksMode` (`Auto`/`HalfBlock`/`Quadrant`/`Monochrome`) controls the glyph strategy; `Auto` resolves to `Monochrome` whenever the terminal's resolved `ColorMode` is `None`, regardless of the explicitly requested mode.

## Registering presenters

A submitted layer whose `PresenterId` has no registered presenter is silently dropped - by design, so an application that never registers a presenter doesn't crash, it just draws nothing where the image would have gone. `samples/DotTui.Gallery/Program.cs`'s `GalleryRoot.OnMounted` registers all four up front for exactly this reason:

```csharp
protected override void OnMounted()
{
    base.OnMounted();
    Application.RegisterPresenter(new BlocksPresenter());
    Application.RegisterPresenter(new KittyPresenter());
    Application.RegisterPresenter(new SixelPresenter());
    Application.RegisterPresenter(new ITerm2Presenter());
}
```

Without registering at least the cell-fallback `BlocksPresenter`, the Gallery's image/canvas/charts and 3D scene pages would render nothing at all even on a real terminal, because `ImageProtocolNegotiator` may pick any of the four IDs depending on what the connected terminal negotiates. Register every presenter your application might need before drawing a frame that uses one.

## Encoding and resizing

`DotTui.Graphics` can also write images, so an application can shrink a large picture before it hands the bytes to a terminal protocol, a model API or a file.

### PNG

```csharp
public static class PngEncoder
{
    public static byte[] Encode(PixelSurface surface, PngEncodeOptions? options = null);
    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height, PngEncodeOptions? options = null);
}

public sealed record PngEncodeOptions
{
    public bool AdaptiveFilter { get; init; } = true;
    public CompressionLevel Compression { get; init; } = CompressionLevel.SmallestSize;
}
```

`PngEncoder` writes 8-bit RGBA, non-interlaced PNG with one IDAT chunk. With `AdaptiveFilter` (the default) each scanline is filtered with whichever of None, Sub, Up, Average and Paeth gives the smallest sum of absolute filtered byte values, which usually shrinks photographs and gradients noticeably; `AdaptiveFilter: false` writes filter type 0 on every row. `Compression` is the BCL `CompressionLevel` handed to `ZLibStream`. The span overload rejects a buffer whose length is not `width * height * 4` with `ArgumentException`.

`ITerm2Presenter` calls the encoder with `new PngEncodeOptions { AdaptiveFilter = false, Compression = CompressionLevel.Optimal }`, so the bytes it puts in `OSC 1337` are the ones it always produced.

### Resampling

```csharp
public enum ResampleFilter { Nearest, Bilinear, Lanczos3 }

RasterCanvas.Resample(ReadOnlySpan<byte> source, int sourceStrideWidth, Rect srcRect, PixelSurface dest, Rect dstRect, ResampleFilter filter);
```

`Lanczos3` is a separable two-pass windowed-sinc filter (a = 3) and the sharpest choice for large downscales. The kernel widens with the downscale factor so every source pixel contributes, weights are normalised to 1, colour is filtered premultiplied by alpha (transparent texels do not tint their neighbours) and every channel is rounded and clamped to 0-255. Like any sinc-based filter it rings by a few levels beside a hard edge; the clamp keeps that ringing in range. `DrawImage` keeps using `Bilinear`.

### JPEG

```csharp
public static class JpegEncoder
{
    public static byte[] Encode(PixelSurface surface, int quality = 80);
}
```

`JpegEncoder` writes baseline sequential JPEG with a JFIF APP0 header, YCbCr colour with 4:2:0 chroma subsampling, the ITU-T T.81 Annex K standard Huffman tables, and the Annex K quantisation tables scaled with the IJG quality formula (`q < 50 ? 5000 / q : 200 - 2q`). JPEG has no alpha channel, so transparency is composited onto white. `quality` must be 1-100 (`ArgumentOutOfRangeException` otherwise). The output decodes with `JpegDecoder` and with libjpeg; its quantisation, Huffman and frame segments are byte-identical to what libjpeg writes with optimised coding off.

### EXIF orientation

```csharp
public static class ExifOrientation
{
    public static int Read(ReadOnlySpan<byte> jpeg);
    public static PixelSurface Apply(PixelSurface source, int orientation);
}
```

`JpegDecoder` returns pixels in native raster order. `ExifOrientation.Read` scans the JPEG's leading segments for an Exif APP1 segment (TIFF `II` or `MM`) and returns IFD0's orientation tag `0x0112`. It returns 1 when the tag is absent or malformed or its value is outside 1-8, and never throws on bad input. `Apply` returns a new surface for orientations 2-8 and a copy for 1; the caller keeps ownership of `source`. Orientations 5-8 swap width and height:

| Value | Meaning | Source `A B / C D / E F` becomes |
|---|---|---|
| 1 | upright | `AB / CD / EF` |
| 2 | mirror horizontally | `BA / DC / FE` |
| 3 | rotate 180° | `FE / DC / BA` |
| 4 | mirror vertically | `EF / CD / AB` |
| 5 | transpose | `ACE / BDF` |
| 6 | rotate 90° clockwise | `ECA / FDB` |
| 7 | transverse | `FDB / ECA` |
| 8 | rotate 90° counter-clockwise | `BDF / ACE` |

### Transcoding

```csharp
public static class ImageTranscoder
{
    public static ValueTask<PixelSurface> DecodeOrientedAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default);
    public static PixelSurface Resize(PixelSurface source, int width, int height, ResampleFilter filter = ResampleFilter.Lanczos3);
}
```

`DecodeOrientedAsync` buffers the stream (from its current position, so it need not be seekable), decodes the first frame with the built-in PNG, JPEG, GIF, BMP and QOI decoders, and, when the input is a JPEG, applies `ExifOrientation.Read` and `ExifOrientation.Apply`. An unrecognised format raises the registry's `UnsupportedImageFormatException`; `options` bounds the decode as everywhere else. The caller owns and disposes the returned `PixelSurface`. `Resize` returns a new surface of exactly `width` × `height`; the source stays yours.

Shrinking a camera photo to a model-friendly size and re-encoding it:

```csharp
await using var file = File.OpenRead("photo.jpg");
using var upright = await ImageTranscoder.DecodeOrientedAsync(file, new ImageDecodeOptions());

var scale = Math.Min(1.0, 2000.0 / Math.Max(upright.Width, upright.Height));
using var fitted = ImageTranscoder.Resize(
    upright,
    Math.Max(1, (int)Math.Round(upright.Width * scale)),
    Math.Max(1, (int)Math.Round(upright.Height * scale)));

File.WriteAllBytes("photo-small.jpg", JpegEncoder.Encode(fitted, quality: 80));
```

The re-encoded file has no EXIF block, so viewers show it upright without consulting an orientation tag. `PixelSurface` rasters are capped at 16,777,216 pixels, so decode and resize targets share that limit.

## See also

For drawing raw pixels/lines/shapes without a decoded image, see the `Canvas` widget in [Immediate-mode widgets](../widgets/immediate-widgets.md). For rendering a 3D scene into an image layer, see [3D rendering](3d-rendering.md).
