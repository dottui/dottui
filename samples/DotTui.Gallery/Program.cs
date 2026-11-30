// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Web;
using DotTui.Gallery;
using DotTui.Graphics.Presenters;
using DotTui.Widgets;
using DotTui.Editing;

// DotTui.Gallery: a navigable, real interactive showcase covering every widget and graphics area,
// each page backed by real production widgets/APIs (no static screenshots, no
// placeholder pages) - see samples/DotTui.Gallery/Pages/*.cs for each page's implementation.
if (args.Contains("--serve"))
{
    // Serves one Gallery per browser connection instead of using this process's terminal; see docs "Serving to a browser".
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    await DotTuiWebServer.RunAsync(
        new DotTuiWebServerOptions { Listening = uri => Console.WriteLine($"dotTUI Gallery: open {uri}"), SessionFaulted = e => Console.Error.WriteLine(e) },
        async (transport, token) =>
        {
            await using var session = new Application(new ApplicationOptions { DevTools = args.Contains("--devtools"), TransportFactory = (_, _) => ValueTask.FromResult(transport) });
            await session.RunAsync(new GalleryRoot(), token);
        },
        stop.Token);
    return 0;
}

// --devtools turns on the inspector: F12 toggles the panel, F11 outlines every control.
await using var app = new Application(new ApplicationOptions { DevTools = args.Contains("--devtools") });
return await app.RunAsync(new GalleryRoot());

namespace DotTui.Gallery
{
    using DotTui.Gallery.Pages;

    /// <summary>Top-level Gallery shell: a title bar, a grouped page sidebar, the active page under its
    /// title and subtitle, a key-hint footer, and an Overlay-hosted keyboard-help dialog toggled by ? (F1 is an alias)
    /// (intercepted in <see cref="OnPreviewKey"/> on the root itself, so it works whichever control has
    /// focus). The visual system lives in <see cref="Theme"/>.</summary>
    public sealed class GalleryRoot : Component
    {
        private readonly GalleryPage[] _pages =
        [
            new("Basics", "Counter / Dashboard", "The same counter written two ways: an immediate-mode control that paints cells directly, and a retained tree of State, Binding and Command. Left/Right switches between them.", new CounterDashboardPage()),
            new("Basics", "Editable Form", "Field and Form with synchronous validation. Tab moves between fields; Enter on Submit validates every field at once.", new EditableFormPage()),
            new("Basics", "Table / Tree", "A virtualised 100,000-row table and a tree whose children load asynchronously. Left/Right switches panes; arrows, PageUp/PageDown and Home/End navigate.", new TableTreePage()),
            new("Inputs", "Inputs", "Slider, RadioGroup, ToggleSwitch, Select, MultiSelect and Calendar, each with live feedback. Arrows change values; Enter or Space toggles.", new InputsPage()),
            new("Layout", "Layout", "Grid, Dock, Splitter, ScrollView, Scrollbar, Separator, Padding, Fill and Clear. Left/Right switches panes; drag or use arrows to resize and scroll.", new LayoutPage()),
            new("Navigation", "Navigation", "MenuBar, Breadcrumb, StatusBar, Tooltip and Popover. Left/Right and Enter drive the menu; Escape closes the popover.", new NavigationPage()),
            new("Data", "Charts / Lists", "BarChart, Sparkline, LineGauge, ProgressBar, Spinner, ListWidget and a sortable DataGrid. Left/Right switches panes; Space pauses.", new DataPage()),
            new("Documents", "Code Editor", "A multiline editor over TextDocument, rendered by CodeView with C# syntax highlighting and a line-number gutter. Type, move with the arrows, Backspace/Delete to edit.", new CodeEditorPage()),
            new("Documents", "TextMate Editor", "A TextEditor per bundled TextMate grammar (C#, JSON, Python, JavaScript, Rust, Go, shell, YAML, SQL). Edit freely: type /* at the start of the C# sample and later lines recolour.", new TextMatePage()),
            new("Documents", "Markdown / Diff", "StreamingMarkdownView rendering text as it arrives, and a computed TextDiff shown in DiffView. Left/Right switches between them.", new MarkdownDiffPage()),
            new("Documents", "Text Widgets", "Paragraph, MarkdownView, TextEditor, TextArea and ButtonWidget. Left/Right switches panes; Tab moves focus.", new TextWidgetsPage()),
            new("Documents", "Chat Transcript", "A follow-end ScrollView of streamed MarkdownContent messages with a loading row and a soft-wrapping TextEditor that completes / commands. Enter sends; scroll up to stop following.", new ChatTranscriptPage()),
            new("Interaction", "Command Palette", "A modal Dialog hosting CommandPalette: type to filter, Up/Down to move, Enter to run, Escape to close.", new CommandPaletteModalPage()),
            new("Interaction", "Clipboard", "Application.Clipboard: edit the text, Copy it (also sent to the host clipboard via OSC 52 where supported), then Paste it back.", new ClipboardPage()),
            new("Interaction", "Log Output", "A LogView ring buffer fed by a background task every two seconds; Log now appends immediately.", new LogOutputPage()),
            new("Media", "Image / Canvas / Charts", "Chart, Canvas and a pixel layer animating together. The image goes through whichever presenter the terminal negotiated. Space pauses.", new ImageCanvasChartsPage()),
            new("Media", "Image File", "A decoded PNG shown through ImageView and DrawImage. F cycles Contain, Cover, Fill and None.", new ImageFilePage()),
            new("Media", "3D Scene", "Meshes loaded by ObjLoader and drawn by the software rasteriser into a pixel layer. M switches mesh; Left/Right changes speed; Space pauses.", new ObjScenePage()),
            new("Media", "Audio", "AudioEngine tones, generated WAV and FFmpeg-decoded audio with volume and frequency sliders.", new AudioControlsPage()),
            new("System", "Terminal Demo", "A live shell on a pseudo-terminal, interactive through DotTui's own VT/ANSI screen emulator. Ctrl+] returns to the page list.", new TerminalDemoPage()),
            new("System", "Diagnostics", "The terminal capabilities negotiated at startup. Values refresh for about ten seconds while replies arrive.", new CapabilityDiagnosticsPage()),
            new("System", "Themes", "Switch between Auto, Dark, Light, High contrast and a theme loaded from a JSON file; the token list shows how each semantic style resolves.", new ThemesPage()),
            new("Interaction", "Dialogs", "MessageBox with each button set. Left/Right moves between buttons, Enter answers, Escape dismisses with the safe answer.", new DialogsPage()),
            new("Inputs", "Pickers", "ComboBox: type to filter with subsequence matching, Down or Alt+Down opens the list, Enter picks, Escape closes.", new PickersPage()),
            new("Interaction", "Containers", "Toasts stack in the bottom-right corner and expire on their own; a Wizard whose Next button stays disabled until the step is valid; an Accordion with Up/Down between headers.", new ContainersPage()),
            new("Inputs", "Input Widgets", "DatePicker (Alt+Down or Enter opens the calendar), MaskedInput (a phone number that fills slot by slot), ColorPicker (swatches, RGB sliders, hex) and BigText lettering driven by a text field.", new InputWidgetsPage()),
            new("Interaction", "Files", "DirectoryTree over /etc (unreadable folders show (access denied)) and the open, save and folder FileDialogs. Arrows move, Right/Left expand and collapse, Enter activates, Space marks files in the multi-file dialog.", new FilesPage()),
        ];

        private Overlay? _overlay;
        private Sidebar? _sidebar;
        private PageHost? _host;
        private RichLabel? _breadcrumb;
        private RichLabel? _pageTitle;
        private Caption? _pageSubtitle;
        private HelpDialog? _help;

        // Frame.SubmitLayer silently drops a layer whose PresenterId has no registered presenter (by
        // design - see FrameLayerContext's doc comment); without registering at least the cell-fallback
        // Blocks presenter here, the Image/Canvas/Charts and 3D Scene pages' pixel content would render
        // nothing at all even in a real terminal. Register every presenter so whichever one
        // ImageProtocolNegotiator picks for the negotiated capabilities actually has a home.
        protected override void OnMounted()
        {
            base.OnMounted();
            // Without an initial focus, keys target only this root and never reach the sidebar.
            if (Application.FocusedControl is null) Application.SetFocus(_sidebar);
            Application.RegisterPresenter(new BlocksPresenter());
            Application.RegisterPresenter(new KittyPresenter());
            Application.RegisterPresenter(new SixelPresenter());
            Application.RegisterPresenter(new ITerm2Presenter());
        }

        protected override Control CreateContent()
        {
            _sidebar = new Sidebar(_pages);
            _host = new PageHost(_pages.Select(p => p.Content));
            _pageTitle = new RichLabel();
            _pageSubtitle = new Caption(string.Empty);
            _breadcrumb = new RichLabel { Alignment = TextAlignment.End };
            _sidebar.ActiveIndexChanged += ShowPage;

            var brand = new RichLabel(new RoleText([new RoleRun("◆ ", Theme.Fg(Theme.Accent)), new RoleRun("dotTUI Gallery", Theme.Strong)]));
            var footer = new RichLabel(Theme.Hints(
                ("Up / Down", "pages"),
                ("Tab", "next control"),
                ("Esc", "back to pages"),
                ("?", "keys"),
                ("q", "quit")));

            ShowPage(0);
            _overlay = new Overlay();
            var shell = new ShellLayout(brand, _breadcrumb, _sidebar, _pageTitle, _pageSubtitle, _host, footer) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
            _overlay.Add(new Column { LayoutStyle = new LayoutStyle { Padding = new Insets(0, 1, 0, 1) } }.AddChildren(shell));
            return _overlay;
        }

        private void ShowPage(int index)
        {
            var page = _pages[index];
            _host!.Show(index);
            _pageTitle!.Text = new RoleText(page.Title, Theme.Title);
            _pageSubtitle!.Text = page.Subtitle;
            _breadcrumb!.Text = new RoleText([new RoleRun(page.Group, Theme.Caption), new RoleRun("  ›  ", Theme.Border), new RoleRun(page.Title, Theme.Caption)]);
            Invalidate();
        }

        protected override bool OnPreviewKey(KeyEvent e)
        {
            if (e.Action != KeyAction.Press) return false;
            if (e.Key == Key.F1) { ToggleHelp(); return true; }
            if (e.Key != Key.Character) return false;
            if (e.Text == "q" && e.Modifiers.HasFlag(KeyModifiers.Control)) { Application.RequestExit(); return true; }
            // The plain keys are shell shortcuts only while the focused control is not taking typed text.
            if (e.Modifiers.HasFlag(KeyModifiers.Control) || e.Modifiers.HasFlag(KeyModifiers.Alt) || IsTextEntry(Application.FocusedControl)) return false;
            if (e.Text == "?") { ToggleHelp(); return true; }
            if (e.Text == "q") { Application.RequestExit(); return true; }
            return false;
        }

        // Bubble pass: only reached when nothing inside the page handled Escape (the command palette
        // dialog closes itself on Escape first), so Escape always means "back to the page list".
        protected override bool OnKey(KeyEvent e)
        {
            if (e.Action != KeyAction.Press || e.Key != Key.Escape) return false;
            if (_help is not null) { ToggleHelp(); return true; }
            Application.SetFocus(_sidebar);
            Invalidate();
            return true;
        }

        private static bool IsTextEntry(Control? control) => control is TextInput or TextEditor or MaskedInput or FindReplaceBar or DotTui.Terminal.Emulation.TerminalView;

        private void ToggleHelp()
        {
            if (_help is not null) { _overlay!.Remove(_help); _help = null; }
            else { _help = new HelpDialog(); _overlay!.Add(_help); }
            Invalidate();
        }
    }

    /// <summary>A one-row horizontal rule in the theme's subtle border colour.</summary>
    internal sealed class Rule : GalleryControl
    {
        public Rule() => LayoutStyle = new LayoutStyle { Height = 1 };
        protected override void RenderCore(Frame frame) => frame.Buffer.Fill(Bounds, new Cell("─", 1, ToneStyle(Theme.Border)));
    }

    /// <summary>Lays the shell out for the size it is given, with two independent breakpoints:
    /// <list type="bullet">
    /// <item>Narrow (under about 100 terminal columns): the sidebar collapses into a one-row page switcher on
    /// the right of the title bar (the same focusable <see cref="Sidebar"/>, drawn compactly), so the
    /// page gets the full width.</item>
    /// <item>Short (under 30 rows): the blank spacer, the footer rule and the page subtitle are dropped,
    /// leaving 19 content rows at 80x24.</item>
    /// </list></summary>
    internal sealed class ShellLayout : Control
    {
        /// <summary>Inner columns (inside the shell's one-column side margins) below which the layout is narrow.</summary>
        private const int NarrowBelowColumns = 98;
        private const int ShortBelowRows = 30;
        private const int SidebarWidth = 28;
        private const int SidebarGap = 2;

        private readonly Control _brand;
        private readonly Control _breadcrumb;
        private readonly Sidebar _sidebar;
        private readonly Control _pageTitle;
        private readonly Caption _subtitle;
        private readonly Control _host;
        private readonly Control _footer;
        private readonly Rule _topRule = new();
        private readonly Rule _footerRule = new();

        public ShellLayout(Control brand, Control breadcrumb, Sidebar sidebar, Control pageTitle, Caption subtitle, Control host, Control footer)
        {
            (_brand, _breadcrumb, _sidebar, _pageTitle, _subtitle, _host, _footer) = (brand, breadcrumb, sidebar, pageTitle, subtitle, host, footer);
            foreach (var child in new[] { brand, breadcrumb, _topRule, sidebar, pageTitle, subtitle, host, _footerRule, footer }) Add(child);
        }

        protected override void ArrangeCore(Rect bounds)
        {
            var narrow = bounds.Width < NarrowBelowColumns;
            var tall = bounds.Height >= ShortBelowRows;
            _breadcrumb.IsVisible = !narrow;
            _subtitle.IsVisible = tall;
            _footerRule.IsVisible = tall;

            // Title bar: brand on the left; breadcrumb (wide) or the compact page switcher (narrow) on the right.
            var brandWidth = (int)_brand.Measure(new MeasureConstraint(bounds.Width, 1)).Width;
            _brand.Arrange(new Rect(bounds.X, bounds.Y, brandWidth, 1));
            var titleRight = new Rect(bounds.X + brandWidth + 2, bounds.Y, Math.Max(0, bounds.Width - brandWidth - 2), 1);
            if (narrow) _sidebar.Arrange(titleRight); else _breadcrumb.Arrange(titleRight);
            _topRule.Arrange(new Rect(bounds.X, bounds.Y + 1, bounds.Width, 1));

            var footerY = Math.Max(bounds.Y, bounds.Bottom - 1);
            _footer.Arrange(new Rect(bounds.X, footerY, bounds.Width, 1));
            if (tall) _footerRule.Arrange(new Rect(bounds.X, footerY - 1, bounds.Width, 1));

            var bodyTop = bounds.Y + (tall ? 3 : 2);
            var bodyBottom = tall ? footerY - 1 : footerY;
            var page = new Rect(bounds.X, bodyTop, bounds.Width, Math.Max(0, bodyBottom - bodyTop));
            if (!narrow)
            {
                _sidebar.Arrange(new Rect(page.X, page.Y, Math.Min(SidebarWidth, page.Width), page.Height));
                page = new Rect(page.X + SidebarWidth + SidebarGap, page.Y, Math.Max(0, page.Width - SidebarWidth - SidebarGap), page.Height);
            }

            // Page header: title, then (when there is room) the wrapped subtitle, then one blank row.
            var y = page.Y;
            _pageTitle.Arrange(new Rect(page.X, y++, page.Width, 1));
            if (tall)
            {
                var subtitleHeight = (int)_subtitle.Measure(new MeasureConstraint(page.Width, null)).Height;
                _subtitle.Arrange(new Rect(page.X, y, page.Width, subtitleHeight));
                y += subtitleHeight;
            }
            y++;
            _host.Arrange(new Rect(page.X, y, page.Width, Math.Max(0, page.Bottom - y)));
        }
    }

    /// <summary>Centred keyboard-shortcut dialog toggled by F1 (Overlay stacks it over the whole shell; it
    /// clears and draws only its own box), listing <see cref="KeyboardHelpPage.Shortcuts"/>. Descriptions
    /// wrap under their own column when the terminal is too narrow for one line each.</summary>
    internal sealed class HelpDialog : GalleryControl
    {
        private static readonly Insets ContentInsets = new(2, 3, 1, 3);

        /// <summary>A tone drawn on the overlay fill: it keeps its own foreground but takes the overlay's background and reverse video.</summary>
        private Style OnOverlay(Tone tone)
        {
            var overlay = ToneStyle(Theme.Overlay);
            var style = ToneStyle(tone);
            if (overlay.Background != Color.Default) style = style with { Background = overlay.Background };
            if (overlay.Decorations.HasFlag(TextDecorations.Reverse)) style = style with { Decorations = style.Decorations | TextDecorations.Reverse };
            return style;
        }

        protected override void RenderCore(Frame frame)
        {
            var shortcuts = KeyboardHelpPage.Shortcuts;
            var keyWidth = shortcuts.Max(s => s.Key.Length) + 3;
            var width = Math.Min(Bounds.Width - 4, keyWidth + shortcuts.Max(s => s.Description.Length) + ContentInsets.Horizontal);
            var descriptionWidth = Math.Max(10, width - ContentInsets.Horizontal - keyWidth);
            var lines = new List<(string Key, string Text)>();
            foreach (var (key, description) in shortcuts)
            {
                var wrapped = Caption.Wrap(description, descriptionWidth);
                for (var i = 0; i < wrapped.Count; i++) lines.Add((i == 0 ? key : string.Empty, wrapped[i]));
            }
            // Inner rows: the content, one blank row, then the close hint.
            var height = Math.Min(Bounds.Height - 2, lines.Count + 2 + ContentInsets.Vertical);
            var box = new Rect(Bounds.X + (Bounds.Width - width) / 2, Bounds.Y + (Bounds.Height - height) / 2, width, height);

            frame.Buffer.Fill(box, new Cell(" ", 1, ToneStyle(Theme.Overlay)));
            frame.Render(new Block { Border = BorderStyle.Rounded, Style = OnOverlay(Theme.FocusBorder), Title = new StyledText(" Keys ", OnOverlay(Theme.Title)) }, box);
            var inner = box.Deflate(ContentInsets);
            for (var i = 0; i < lines.Count && i < inner.Height - 2; i++)
            {
                RunPainter.Paint(frame, OnOverlay, inner.X, inner.Y + i, inner.Width, new RoleText([
                    new RoleRun(lines[i].Key.PadRight(keyWidth), Theme.KeyStrong),
                    new RoleRun(lines[i].Text, Theme.Plain),
                ]));
            }
            RunPainter.Paint(frame, OnOverlay, inner.X, inner.Bottom - 1, inner.Width, Theme.Hints(("?", "/ Esc close")));
        }
    }
}
