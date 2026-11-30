// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using DotTui.Graphics.ThreeD;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Animated sparkline-style chart, a phase-driven vector canvas plot, and a synthesized raster
/// image submitted as a raw pixel layer - exercising the cell-grid widgets and the pixel-layer image
/// path (Catalog.cs's Chart/Canvas and Graphics.cs's PixelSurface/PixelLease) side by side.</summary>
public sealed class ImageCanvasChartsPage : Component
{
    protected override Control CreateContent() => new AnimatedPanel
    {
        Focusable = true,
        LayoutStyle = new LayoutStyle { FlexGrow = 1 },
    };

    /// <summary>Renders a Chart, a Canvas, and a synthesized image layer, all driven by one wall-clock
    /// phase so the three widget families visibly animate together. Each region gets its own titled
    /// frame with the gallery's card padding; the pixel layer's title names the presenter actually
    /// negotiated (the full capability list lives on the Diagnostics page).</summary>
    private sealed class AnimatedPanel : GalleryControl
    {
        private static readonly Insets FramePadding = new(1, 2, 1, 2);
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private bool _paused;

        protected override bool OnKey(KeyEvent e)
        {
            if (e.Key != Key.Space || e.Action != KeyAction.Press) return false;
            _paused = !_paused;
            if (_paused) _stopwatch.Stop(); else _stopwatch.Start();
            Invalidate();
            return true;
        }

        protected override void RenderCore(Frame frame)
        {
            if (Bounds.Width <= 0 || Bounds.Height <= 0)
            {
                Invalidate();
                return;
            }
            var phase = _stopwatch.Elapsed.TotalSeconds * 2.0;

            // Image path: negotiate honestly and report exactly what is active, rather than assuming a
            // specific protocol - ImageProtocolNegotiator.Negotiate never throws for ImageProtocol.Auto,
            // it always resolves to at least the cell-block fallback presenter.
            var caps = Application.Capabilities;
            var presenterId = ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, caps);
            var imageTitle = caps is null ? $"Pixel layer · {presenterId} (negotiating)" : $"Pixel layer · {presenterId}";

            // Framed regions separated by one blank row/column, the gallery's section spacing. Stacked, each
            // region needs about 7 rows to show a readable chart; on a shorter panel (e.g. an 80x24
            // terminal) the chart and canvas sit side by side above the pixel layer instead.
            const int gap = 1;
            Rect chartFrame, canvasFrame, imageFrame;
            if (Bounds.Height < 3 * 7 + 2 * gap && Bounds.Width >= 60)
            {
                var topHeight = Math.Max(5, (Bounds.Height - gap) / 2);
                var leftWidth = (Bounds.Width - gap) / 2;
                chartFrame = new Rect(Bounds.X, Bounds.Y, leftWidth, topHeight);
                canvasFrame = new Rect(chartFrame.Right + gap, Bounds.Y, Bounds.Width - leftWidth - gap, topHeight);
                imageFrame = new Rect(Bounds.X, chartFrame.Bottom + gap, Bounds.Width, Math.Max(0, Bounds.Bottom - chartFrame.Bottom - gap));
            }
            else
            {
                var chartHeight = Math.Max(5, (Bounds.Height - 2 * gap) / 3);
                var canvasHeight = Math.Max(5, (Bounds.Height - 2 * gap) / 3);
                chartFrame = new Rect(Bounds.X, Bounds.Y, Bounds.Width, chartHeight);
                canvasFrame = new Rect(Bounds.X, chartFrame.Bottom + gap, Bounds.Width, canvasHeight);
                imageFrame = new Rect(Bounds.X, canvasFrame.Bottom + gap, Bounds.Width, Math.Max(0, Bounds.Bottom - canvasFrame.Bottom - gap));
            }
            var chartRect = DrawFrame(frame, chartFrame, "Chart");
            var canvasRect = DrawFrame(frame, canvasFrame, "Canvas");
            var imageRect = DrawFrame(frame, imageFrame, imageTitle);

            const int sampleCount = 48;
            var samples = new double[sampleCount];
            for (var i = 0; i < sampleCount; i++) samples[i] = Math.Sin(phase + i * 0.22);
            var chart = new Chart { Series = [new ChartSeries("sin(phase + t)", samples, ToneStyle(Theme.Accent))] };
            frame.Render(chart, chartRect);

            var cx = Math.Sin(phase) * 0.6;
            var cy = Math.Cos(phase * 0.7) * 0.6;
            var radius = 0.15 + 0.1 * Math.Abs(Math.Sin(phase * 1.3));
            var canvas = new Canvas
            {
                MinX = -1,
                MaxX = 1,
                MinY = -1,
                MaxY = 1,
                Shapes =
                [
                    new CanvasLine(-1, 0, 1, 0, ToneStyle(Theme.Subtle)),
                    new CanvasLine(0, -1, 0, 1, ToneStyle(Theme.Subtle)),
                    new CanvasCircle(cx, cy, radius, false, ToneStyle(Theme.Second)),
                ],
            };
            frame.Render(canvas, canvasRect);

            if (imageRect.Width > 0 && imageRect.Height > 0)
            {
                var cellPixelWidth = caps is { CellPixelWidth: > 0 } ? caps.CellPixelWidth : 8;
                var cellPixelHeight = caps is { CellPixelHeight: > 0 } ? caps.CellPixelHeight : 16;
                var pixelWidth = imageRect.Width * cellPixelWidth;
                var pixelHeight = imageRect.Height * cellPixelHeight;
                using var surface = new PixelSurface(pixelWidth, pixelHeight);
                var raster = new RasterCanvas(surface);
                for (var y = 0; y < pixelHeight; y++)
                {
                    var t = pixelHeight <= 1 ? 0.0 : (double)y / (pixelHeight - 1);
                    var (r, g, b) = HsvToRgb((phase * 30 + t * 360) % 360, 0.75, 1.0);
                    raster.Fill(new Rect(0, y, pixelWidth, 1), new Vector4(r, g, b, 1f));
                }
                var barX = (int)((Math.Sin(phase) * 0.5 + 0.5) * Math.Max(0, pixelWidth - 1));
                raster.Line(new Point(barX, 0), new Point(barX, pixelHeight - 1), new Vector4(0, 0, 0, 1f));
                var key = $"gallery-animated-panel:{GetHashCode():x8}";
                frame.SubmitLayer(new PixelLease(key, imageRect, surface, presenterId));
            }

            // Always-invalidate is deliberate for a continuously-animating demo page, unlike ordinary
            // event-driven controls that redraw only in response to input or external state changes.
            // Pausing freezes the phase (via Stopwatch.Stop()) rather than skipping this call, so the
            // panel keeps repainting an unchanging frame while paused.
            Invalidate();
        }

        /// <summary>Draws a titled rounded frame (accent while this panel has focus, as a
        /// <see cref="Card"/> would) and returns the padded inner rectangle to render into.</summary>
        private Rect DrawFrame(Frame frame, Rect area, string title)
        {
            var focused = Application.FocusedControl == this;
            frame.Render(new Block
            {
                Border = BorderStyle.Rounded,
                Style = ToneStyle(focused ? Theme.FocusBorder : Theme.Border),
                Title = new StyledText($" {title} ", ToneStyle(focused ? Theme.Title : Theme.Strong)),
            }, area);
            return area.Deflate(FramePadding);
        }

        private static (float R, float G, float B) HsvToRgb(double h, double s, double v)
        {
            var c = v * s;
            var x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
            var m = v - c;
            var (r, g, b) = h switch
            {
                < 60 => (c, x, 0.0),
                < 120 => (x, c, 0.0),
                < 180 => (0.0, c, x),
                < 240 => (0.0, x, c),
                < 300 => (x, 0.0, c),
                _ => (c, 0.0, x),
            };
            return ((float)(r + m), (float)(g + m), (float)(b + m));
        }
    }
}

/// <summary>OBJ text parsed by the library loader and rendered as an animated 3D scene; Space pauses,
/// Left/Right change rotation speed, and M cycles the embedded meshes.</summary>
public sealed class ObjScenePage : Component
{
    private static readonly string[] ObjMeshes =
    [
        """
        o cube
        v -0.7 -0.7 -0.7
        v  0.7 -0.7 -0.7
        v  0.7  0.7 -0.7
        v -0.7  0.7 -0.7
        v -0.7 -0.7  0.7
        v  0.7 -0.7  0.7
        v  0.7  0.7  0.7
        v -0.7  0.7  0.7
        vt 0 0
        vt 1 0
        vt 1 1
        vt 0 1
        vn 0 0 -1
        vn 0 0 1
        vn 1 0 0
        vn -1 0 0
        vn 0 1 0
        vn 0 -1 0
        f 1/1/1 4/4/1 3/3/1 2/2/1
        f 5/1/2 6/2/2 7/3/2 8/4/2
        f 1/1/4 5/2/4 8/3/4 4/4/4
        f 2/1/3 3/2/3 7/3/3 6/4/3
        f 4/1/5 8/2/5 7/3/5 3/4/5
        f 1/1/6 2/2/6 6/3/6 5/4/6
        """,
        """
        o pyramid
        v 0 0.9 0
        v -0.8 -0.6 -0.7
        v 0.8 -0.6 -0.7
        v 0.8 -0.6 0.7
        v -0.8 -0.6 0.7
        vt 0.5 1
        vt 0 0
        vt 1 0
        vn 0 0 -1
        vn 1 0 0
        vn 0 0 1
        vn -1 0 0
        vn 0 -1 0
        f 1/1/1 3/3/1 2/2/1
        f 1/1/2 4/3/2 3/2/2
        f 1/1/3 5/3/3 4/2/3
        f 1/1/4 2/3/4 5/2/4
        f 2/1/5 3/3/5 4/2/5 5/2/5
        """,
    ];

    protected override Control CreateContent()
    {
        var scene = new Scene();
        scene.DirectionalLights.Add(new DirectionalLight(new Vector3(-0.4f, -1f, -0.5f), Vector3.One, 0.85f));
        scene.AmbientIntensity = 0.25f;
        var material = new Material { Texture = new Texture(CreateCheckerTexture()) };
        var node = new SceneNode { Mesh = LoadMesh(0), Material = material };
        scene.Add(node);

        var camera = new Camera();
        var sceneView = new SceneView { Scene = scene, Camera = camera };
        var host = new RotatingSceneControl(node, camera, sceneView)
        {
            Focusable = true,
            LayoutStyle = new LayoutStyle { Height = 24 },
        };
        return new Column([new Card("3D scene", host) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } }]);
    }

    private static Mesh LoadMesh(int index)
    {
        using var reader = new StringReader(ObjMeshes[index]);
        return new ObjLoader().Load(reader, new ObjLoadOptions { AssetRoot = ".", OpenAsset = _ => null });
    }

    private static PixelSurface CreateCheckerTexture()
    {
        const int size = 16;
        var surface = new PixelSurface(size, size);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var light = (x / 4 + y / 4) % 2 == 0;
                var row = surface.GetRow(y).Slice(x * 4, 4);
                row[0] = light ? (byte)232 : (byte)40;
                row[1] = light ? (byte)232 : (byte)90;
                row[2] = light ? (byte)232 : (byte)200;
                row[3] = 255;
            }
        }
        return surface;
    }

    /// <summary>Rotates the loaded OBJ mesh and updates the camera projection for the negotiated cell
    /// pixel dimensions.</summary>
    private sealed class RotatingSceneControl : Control
    {
        private readonly SceneNode _node;
        private readonly Camera _camera;
        private long _lastTimestamp = Stopwatch.GetTimestamp();
        private double _angle;
        private float _speed = 1f;
        private int _meshIndex;

        public RotatingSceneControl(SceneNode node, Camera camera, SceneView sceneView)
        {
            _node = node;
            _camera = camera;
            Add(sceneView);
        }

        protected override bool OnKey(KeyEvent e)
        {
            if (e.Action != KeyAction.Press) return false;
            if (e.Key == Key.Space)
            {
                _speed = _speed == 0f ? 1f : 0f;
            }
            else if (e.Key == Key.Left)
            {
                _speed = Math.Clamp(_speed - 0.25f, 0f, 4f);
            }
            else if (e.Key == Key.Right)
            {
                _speed = Math.Clamp(_speed + 0.25f, 0f, 4f);
            }
            else if (e.Key == Key.Character && e.Text?.Equals("m", StringComparison.OrdinalIgnoreCase) == true)
            {
                _meshIndex = (_meshIndex + 1) % ObjMeshes.Length;
                _node.Mesh = LoadMesh(_meshIndex);
            }
            else
            {
                return false;
            }
            Invalidate();
            return true;
        }

        protected override void RenderCore(Frame frame)
        {
            var now = Stopwatch.GetTimestamp();
            var dt = (now - _lastTimestamp) / (double)Stopwatch.Frequency;
            _lastTimestamp = now;
            _angle += dt * _speed;
            var t = (float)_angle;
            _node.LocalTransform = Matrix4x4.CreateRotationY(t) * Matrix4x4.CreateRotationX(t * 0.6f);

            var caps = Application.Capabilities;
            var cellPixelWidth = caps is { CellPixelWidth: > 0 } ? caps.CellPixelWidth : 8;
            var cellPixelHeight = caps is { CellPixelHeight: > 0 } ? caps.CellPixelHeight : 16;
            var pixelWidth = Math.Max(1, Bounds.Width * cellPixelWidth);
            var pixelHeight = Math.Max(1, Bounds.Height * cellPixelHeight);
            _camera.View = Matrix4x4.CreateLookAt(new Vector3(0, 1.2f, 3.2f), Vector3.Zero, Vector3.UnitY);
            _camera.Projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)pixelWidth / pixelHeight, 0.1f, 100f);
            Invalidate();
        }
    }
}

/// <summary>Decodes either the image named by DOTTUI_GALLERY_IMAGE or a generated PNG; F cycles fit
/// modes while both retained ImageView and immediate DrawImage renderings show the decoded source.</summary>
public sealed class ImageFilePage : Component
{
    /// <summary>Creates the image showcase with a real library-decoded source.</summary>
    protected override Control CreateContent() => new ImageFileHost(LoadImage());

    private static (ImageSource? Source, string Format, string? Error) LoadImage()
    {
        var path = Environment.GetEnvironmentVariable("DOTTUI_GALLERY_IMAGE");
        var format = "Unknown";
        try
        {
            using var decoder = new ImageDecoder();
            var png = new PngDecoder();
            var jpeg = new JpegDecoder();
            var gif = new GifDecoder();
            decoder.Register(png);
            decoder.Register(jpeg);
            decoder.Register(gif);
            using Stream stream = !string.IsNullOrWhiteSpace(path) && File.Exists(path)
                ? File.OpenRead(path)
                : new MemoryStream(CreateProceduralPng());
            Span<byte> header = stackalloc byte[16];
            stream.ReadExactly(header);
            stream.Position = 0;
            format = png.CanDecode(header) ? "PNG" : jpeg.CanDecode(header) ? "JPEG" : gif.CanDecode(header) ? "GIF" : "Unknown";
            var image = decoder.DecodeAsync(stream, new ImageDecodeOptions()).AsTask().GetAwaiter().GetResult();
            return (image, format, null);
        }
        catch (Exception ex)
        {
            return (null, format, ex.Message);
        }
    }

    private static byte[] CreateProceduralPng()
    {
        const int width = 96;
        const int height = 64;
        var raw = new byte[height * (1 + width * 4)];
        for (var y = 0; y < height; y++)
        {
            var row = y * (1 + width * 4);
            raw[row] = 0;
            for (var x = 0; x < width; x++)
            {
                var offset = row + 1 + x * 4;
                var sun = (x - 70) * (x - 70) + (y - 16) * (y - 16) < 100;
                var ridge = 42 + (int)(12 * Math.Sin(x * 0.15));
                var mountain = y > ridge + Math.Abs(x - 47) / 3;
                raw[offset] = sun ? (byte)255 : mountain ? (byte)42 : (byte)(20 + y);
                raw[offset + 1] = sun ? (byte)190 : mountain ? (byte)92 : (byte)(90 + y);
                raw[offset + 2] = sun ? (byte)72 : mountain ? (byte)150 : (byte)170;
                raw[offset + 3] = 255;
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw);
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        Span<byte> name = stackalloc byte[4];
        System.Text.Encoding.ASCII.GetBytes(type, name);
        output.Write(name);
        output.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var value in name) crc = UpdateCrc(crc, value);
        foreach (var value in data) crc = UpdateCrc(crc, value);
        BinaryPrimitives.WriteUInt32BigEndian(length, ~crc);
        output.Write(length);
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        return crc;
    }

    /// <summary>Hosts the paired image renderers, fit-key handling, and decode result.</summary>
    private sealed class ImageFileHost : Control
    {
        private static readonly ImageFit[] Fits = [ImageFit.Contain, ImageFit.Cover, ImageFit.Fill, ImageFit.None];
        private readonly ImageSource? _source;
        private readonly Control _imageCard;
        private readonly DrawImageHost _drawHost;
        private readonly RichLabel _status;
        private ImageView _imageView = null!;
        private int _fitIndex;

        public ImageFileHost((ImageSource? Source, string Format, string? Error) result)
        {
            _source = result.Source;
            Focusable = true;
            _drawHost = new DrawImageHost(_source);
            _imageView = new ImageView { Source = _source, Fit = Fits[_fitIndex], LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
            _imageCard = new Card("ImageView", _imageView) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
            var row = new Row([_imageCard, new Card("DrawImage", _drawHost) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } }])
            {
                LayoutStyle = new LayoutStyle { FlexGrow = 1, Gap = 1 },
            };
            _status = result.Source is null
                ? new RichLabel($"Decode failed: {result.Error}", Theme.Fg(Theme.Danger))
                : new RichLabel($"{result.Source.Width} × {result.Source.Height} px · {result.Format} · {Fits[_fitIndex]} · F changes fit", Theme.Caption);
            Add(new Column([_status, row]) { LayoutStyle = new LayoutStyle { FlexGrow = 1, Gap = 1 } });
        }

        protected override bool OnKey(KeyEvent e)
        {
            if (_source is null || e.Action != KeyAction.Press || e.Key != Key.Character ||
                e.Text?.Equals("f", StringComparison.OrdinalIgnoreCase) != true) return false;
            _fitIndex = (_fitIndex + 1) % Fits.Length;
            _imageCard.Remove(_imageView);
            _imageView = new ImageView { Source = _source, Fit = Fits[_fitIndex], LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
            _imageCard.Add(_imageView);
            _status.Text = new RoleText($"{_source?.Width} × {_source?.Height} px · {Fits[_fitIndex]} · F changes fit", Theme.Caption);
            _drawHost.Fit = Fits[_fitIndex];
            Invalidate();
            return true;
        }
    }

    /// <summary>Draws an image through the frame extension using the same negotiated cell-pixel sizing
    /// and fit as the retained ImageView.</summary>
    private sealed class DrawImageHost : Control
    {
        private readonly ImageSource? _source;
        public ImageFit Fit { get; set; }

        public DrawImageHost(ImageSource? source) => _source = source;

        protected override void RenderCore(Frame frame)
        {
            if (_source is not null && Bounds.Width > 0 && Bounds.Height > 0)
                frame.DrawImage(_source, Bounds, new ImageOptions { Fit = Fit, Protocol = ImageProtocol.Auto, Capabilities = Application.Capabilities });
        }
    }
}

