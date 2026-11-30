// SPDX-License-Identifier: MIT

using System.Text;
using DotTui;
using DotTui.Gallery;
using DotTui.Terminal;
using DotTui.Testing;

// DotTui.Screenshots: draws pages of the Gallery sample in an in-memory terminal and writes each as an SVG file.
// These are the screenshots in the README and the guide, so they show what the code draws and can be made again
// after any change: `mise run docs:screenshots`.
//
// Usage: DotTui.Screenshots <output directory>
if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: DotTui.Screenshots <output directory>");
    return 2;
}

var output = Directory.CreateDirectory(args[0]).FullName;
var size = new Size(120, 34);

// Each shot names the file, a phrase from the page's subtitle that is on screen only while that page is the
// active one, and how long to let the page's own animation or streaming run before the picture is taken.
(string File, string Subtitle, TimeSpan Settle)[] shots =
[
    ("gallery-counter", "The same counter written two ways", TimeSpan.Zero),
    ("gallery-table-tree", "A virtualised 100,000-row table", TimeSpan.FromSeconds(1)),
    ("gallery-charts", "BarChart, Sparkline, LineGauge", TimeSpan.FromSeconds(3)),
    ("gallery-textmate", "A TextEditor per bundled TextMate", TimeSpan.Zero),
    ("gallery-markdown", "StreamingMarkdownView rendering", TimeSpan.FromSeconds(20)),
];

const int MaxPages = 64;
foreach (var shot in shots)
{
    await using var app = new TestApplication(new GalleryRoot(), size);
    await app.PumpUntilIdleAsync();
    var steps = 0;
    while (!Text(app.CaptureFrame()).Contains(shot.Subtitle, StringComparison.Ordinal))
    {
        if (++steps > MaxPages)
        {
            Console.Error.WriteLine($"{shot.File}: no Gallery page shows \"{shot.Subtitle}\" within {MaxPages} steps down the page list.");
            return 1;
        }
        app.Press("Down");
        await app.PumpUntilIdleAsync();
        // The redraw is scheduled for the next frame, and the test clock only moves when it is told to.
        app.Advance(TimeSpan.FromMilliseconds(50));
        await app.PumpUntilIdleAsync();
    }
    // Time is the test clock's, so the same moment of an animation is drawn on every run.
    for (var elapsed = TimeSpan.Zero; elapsed < shot.Settle; elapsed += TimeSpan.FromMilliseconds(100))
    {
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }
    var path = Path.Combine(output, shot.File + ".svg");
    await File.WriteAllTextAsync(path, app.CaptureFrame().ToSvg(new SvgExportOptions { Title = "dotTUI Gallery" }) + "\n");
    Console.WriteLine($"{path}: page reached after {steps} step(s)");
}
Console.WriteLine($"{shots.Length} screenshot(s) written to {output}");
return 0;

// The frame as text, one row per line, so a phrase is found whichever row it is on.
static string Text(FrameSnapshot frame)
{
    var text = new StringBuilder();
    for (var y = 0; y < frame.Size.Height; y++)
    {
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        text.Append('\n');
    }
    return text.ToString();
}
