// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui;

public sealed partial class Application
{
    private const int DevToolsPanelWidth = 40;
    private const int FrameHistory = 60;

    private bool _devToolsVisible;
    private bool _devToolsOutlines;
    private readonly long[] _frameStamps = new long[FrameHistory];
    private int _frameStampCount;
    private int _frameStampNext;

    /// <summary>True while the DevTools inspector panel is shown (F12, when <see cref="ApplicationOptions.DevTools"/> is on).</summary>
    public bool IsDevToolsVisible => _devToolsVisible;

    /// <summary>True while every control's bounds are outlined (F11, when <see cref="ApplicationOptions.DevTools"/> is on).</summary>
    public bool AreDevToolsOutlinesVisible => _devToolsOutlines;

    /// <summary>Handles F12 (panel) and F11 (outlines) when DevTools is enabled; they never reach a control. Returns true when the key was one of them.</summary>
    private bool HandleDevToolsKey(KeyEvent key)
    {
        if (!_options.DevTools || key.Key is not (Key.F12 or Key.F11)) return false;
        if (key.Action == KeyAction.Press)
        {
            if (key.Key == Key.F12) _devToolsVisible = !_devToolsVisible;
            else _devToolsOutlines = !_devToolsOutlines;
            Invalidate();
        }
        return true;
    }

    private static string TypeName(Type type)
    {
        if (!type.IsGenericType) return type.Name;
        var name = type.Name[..type.Name.IndexOf('`')];
        return $"{name}<{string.Join(',', type.GetGenericArguments().Select(TypeName))}>";
    }

    private static string DescribeColor(Color color) => color.Kind switch
    {
        ColorKind.Default => "default",
        ColorKind.Indexed => $"#{color.Index}",
        _ => $"#{color.R:x2}{color.G:x2}{color.B:x2}",
    };

    private static string DescribePatch(StylePatch patch)
    {
        var parts = new List<string>();
        if (patch.Foreground is { } fg) parts.Add($"fg {DescribeColor(fg)}");
        if (patch.Background is { } bg) parts.Add($"bg {DescribeColor(bg)}");
        if (patch.Decorations is { } deco && deco != TextDecorations.None) parts.Add(deco.ToString().ToLowerInvariant().Replace(", ", "+"));
        if (patch.Underline is { } underline) parts.Add($"underline {underline.ToString().ToLowerInvariant()}");
        return parts.Count == 0 ? "none" : string.Join(' ', parts);
    }

    private double FramesPerSecond()
    {
        if (_frameStampCount < 2) return 0;
        var newest = _frameStamps[(_frameStampNext - 1 + FrameHistory) % FrameHistory];
        var oldest = _frameStamps[(_frameStampNext - _frameStampCount + FrameHistory) % FrameHistory];
        var seconds = _options.TimeProvider.GetElapsedTime(oldest, newest).TotalSeconds;
        return seconds > 0 ? (_frameStampCount - 1) / seconds : 0;
    }

    private void RenderDevTools(Frame frame, Control root)
    {
        if (!_options.DevTools || !(_devToolsVisible || _devToolsOutlines)) return;
        var screen = new Size(frame.Area.Width, frame.Area.Height);
        if (_devToolsOutlines) foreach (var control in AllControls(root)) Outline(frame, control, ThemeStyleOf(ThemeToken.Border), bold: false);
        if (!_devToolsVisible) return;
        if (_hovered is { } hovered && IsAttachedControl(hovered)) Outline(frame, hovered, ThemeStyleOf(ThemeToken.Border), bold: true);

        _frameStamps[_frameStampNext] = _options.TimeProvider.GetTimestamp();
        _frameStampNext = (_frameStampNext + 1) % FrameHistory;
        _frameStampCount = Math.Min(FrameHistory, _frameStampCount + 1);

        var width = screen.Width < 80 ? screen.Width : DevToolsPanelWidth;
        var panel = new Rect(screen.Width - width, 0, width, screen.Height);
        var text = Theme.Resolve(ThemeToken.Text);
        frame.Buffer.Fill(panel, Cell.Empty(text));
        var lines = BuildDevToolsLines(root, screen.Height);
        for (var i = 0; i < lines.Count && i < panel.Height; i++)
        {
            var (line, token) = lines[i];
            frame.Buffer.PutTextLine(new Rect(panel.X, panel.Y + i, panel.Width, 1), (" " + line).AsSpan(), Theme.Resolve(token));
        }
        for (var y = 0; y < panel.Height; y++) frame.Buffer.SetCell(panel.X, y, new Cell("\u2502", 1, Theme.Resolve(ThemeToken.Border)));
    }

    private Style ThemeStyleOf(ThemeToken token) => Theme.Resolve(token);

    private List<(string Text, ThemeToken Token)> BuildDevToolsLines(Control root, int height)
    {
        var lines = new List<(string, ThemeToken)>
        {
            ("DevTools   F12 close  F11 outlines", ThemeToken.Title),
        };
        var stats = _session?.LastFrameStatistics ?? default;
        lines.Add(($"Frame #{stats.FrameNumber}   {FramesPerSecond():0.0} fps", ThemeToken.Text));
        lines.Add(($"render {stats.RenderTime.TotalMilliseconds:0.00} ms  encode {stats.EncodeTime.TotalMilliseconds:0.00} ms", ThemeToken.TextMuted));
        lines.Add(($"{stats.BytesWritten} bytes  {stats.ChangedCells} cells changed", ThemeToken.TextMuted));
        lines.Add(("", ThemeToken.Text));
        lines.Add(("Hovered", ThemeToken.Title));
        if (_hovered is { } hovered && IsAttachedControl(hovered))
        {
            var b = hovered.Bounds;
            lines.Add((TypeName(hovered.GetType()), ThemeToken.Accent));
            lines.Add(($"bounds {b.X},{b.Y} {b.Width}x{b.Height}", ThemeToken.Text));
            lines.Add(($"focused {(ReferenceEquals(_focused, hovered) ? "yes" : "no")}  focusable {(hovered.Focusable ? "yes" : "no")}", ThemeToken.Text));
            lines.Add(($"style {DescribePatch(hovered.StylePatch)}", ThemeToken.Text));
            var role = hovered.Accessibility is { } a ? $"{a.Role ?? "-"} \"{a.AccessibleName ?? string.Empty}\"" : "none";
            lines.Add(($"a11y {role}", ThemeToken.Text));
        }
        else lines.Add(("(nothing under the pointer)", ThemeToken.TextMuted));
        lines.Add(("", ThemeToken.Text));
        lines.Add(("Focus path", ThemeToken.Title));
        var path = new List<string>();
        for (var c = _focused; c is not null; c = c.Parent) path.Add(TypeName(c.GetType()));
        path.Reverse();
        lines.Add((path.Count == 0 ? "(none)" : string.Join(" > ", path), ThemeToken.Text));
        lines.Add(("", ThemeToken.Text));
        lines.Add(("Tree", ThemeToken.Title));
        var budget = Math.Max(0, height - lines.Count);
        void Walk(Control control, int depth, string prefix)
        {
            if (budget <= 0) return;
            budget--;
            var marker = ReferenceEquals(control, _hovered) ? ">" : ReferenceEquals(control, _focused) ? "*" : " ";
            var hidden = control.IsVisible ? string.Empty : " (hidden)";
            lines.Add(($"{marker}{new string(' ', depth * 2)}{prefix}{TypeName(control.GetType())}{hidden}", ReferenceEquals(control, _hovered) ? ThemeToken.Accent : ThemeToken.Text));
            foreach (var child in control.Children) Walk(child, depth + 1, string.Empty);
        }
        Walk(root, 0, string.Empty);
        foreach (var entry in _overlays) Walk(entry.Content, 0, "overlay ");
        return lines;
    }

    private IEnumerable<Control> AllControls(Control root)
    {
        var stack = new Stack<Control>();
        for (var i = _overlays.Count - 1; i >= 0; i--) stack.Push(_overlays[i].Content);
        stack.Push(root);
        while (stack.Count > 0)
        {
            var control = stack.Pop();
            if (!control.IsVisible) continue;
            yield return control;
            for (var i = control.Children.Count - 1; i >= 0; i--) stack.Push(control.Children[i]);
        }
    }

    private bool IsAttachedControl(Control control) => control.IsAttachedTo(this);

    private static void Outline(Frame frame, Control control, Style style, bool bold)
    {
        var bounds = control.Bounds;
        if (bounds.IsEmpty) return;
        var drawn = bold ? style with { Decorations = style.Decorations | TextDecorations.Bold } : style;
        if (bounds.Width >= 2 && bounds.Height >= 2)
        {
            frame.Render(new Block(drawn) { Border = BorderStyle.Plain }, bounds);
            return;
        }
        // Too small for a box: mark the cells themselves, keeping their glyphs.
        for (var y = bounds.Y; y < bounds.Bottom; y++)
        {
            for (var x = bounds.X; x < bounds.Right; x++)
            {
                if (x < 0 || y < 0 || x >= frame.Buffer.Width || y >= frame.Buffer.Height) continue;
                var cell = frame.Buffer[x, y];
                if (cell.IsContinuation) continue;
                frame.Buffer.SetCell(x, y, cell with { Style = cell.Style with { Foreground = drawn.Foreground, Decorations = cell.Style.Decorations | TextDecorations.Underline | (bold ? TextDecorations.Bold : TextDecorations.None) } });
            }
        }
    }
}
