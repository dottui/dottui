// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Capability/terminal diagnostics gallery page: shows the live negotiated
/// <see cref="TerminalCapabilities"/> for the actual open session, truthfully, including Unknown/
/// Unsupported states - never a static screenshot of an assumed-best-case terminal.</summary>
public sealed class CapabilityDiagnosticsPage : Component
{
    protected override Control CreateContent()
    {
        // Wrapped in a Column so the card sizes to the list instead of filling the page.
        return new Column([
            new Card("Terminal capabilities", new CapabilityDiagnosticsControl
            {
                LayoutStyle = new LayoutStyle { Height = 12 },
            }),
        ]);
    }
}

internal sealed class CapabilityDiagnosticsControl : GalleryControl
{
    private readonly System.Diagnostics.Stopwatch _sinceMount = System.Diagnostics.Stopwatch.StartNew();

    protected override void RenderCore(Frame frame)
    {
        var caps = Application.Capabilities;
        if (caps is null)
        {
            RunPainter.Paint(frame, ToneStyle, Bounds.X, Bounds.Y, Bounds.Width,
                new RoleText("No terminal session is open (capabilities unknown).", Theme.Caption));
        }
        else
        {
            var entries = new (string Key, CapabilityState? State, int? Number)[]
            {
                ("TrueColor", caps.TrueColor, null),
                ("KittyKeyboard", caps.KittyKeyboard, null),
                ("KittyGraphics", caps.KittyGraphics, null),
                ("Sixel", caps.Sixel, null),
                ("Iterm2Images", caps.Iterm2Images, null),
                ("Mouse", caps.Mouse, null),
                ("BracketedPaste", caps.BracketedPaste, null),
                ("Focus", caps.Focus, null),
                ("CellPixelWidth", null, caps.CellPixelWidth),
                ("CellPixelHeight", null, caps.CellPixelHeight),
            };
            const int keyWidth = 18;
            for (var i = 0; i < entries.Length && i < Bounds.Height; i++)
            {
                var (key, state, number) = entries[i];
                RunPainter.Paint(frame, ToneStyle, Bounds.X, Bounds.Y + i, Math.Min(keyWidth, Bounds.Width),
                    new RoleText(key, Theme.Caption));
                if (Bounds.Width <= keyWidth) continue;
                var value = state is { } capability
                    ? new RoleText(capability.ToString(), Theme.Fg(capability switch
                    {
                        CapabilityState.Supported => Theme.Success,
                        CapabilityState.Unsupported => Theme.Danger,
                        _ => Theme.Warning,
                    }))
                    : new RoleText(number!.Value.ToString(), Theme.Fg(Theme.Accent));
                RunPainter.Paint(frame, ToneStyle, Bounds.X + keyWidth, Bounds.Y + i, Bounds.Width - keyWidth, value);
            }
        }

        // Capability negotiation resolves asynchronously shortly after the session opens (DA1/DA2/DECRQM/
        // Kitty-keyboard/pixel-geometry replies arrive over the wire); keep redrawing for a short window
        // after mount so this page reflects the real negotiated result instead of a stale Unknown snapshot.
        if (_sinceMount.Elapsed < TimeSpan.FromSeconds(10)) Invalidate();
    }
}
