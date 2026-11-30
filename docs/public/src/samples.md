# Sample walkthroughs

The repository ships three runnable console applications under `samples/`. The first two are walked through line-by-line in [Getting Started](getting-started/immediate-mode.md); the third, `DotTui.Gallery`, is a single navigable application exercising every area covered by the rest of this guide.

| Sample | Run it | Covers |
|---|---|---|
| `samples/DotTui.Immediate` | `dotnet run --project samples/DotTui.Immediate` | A counter dashboard built entirely from immediate-mode APIs - see [Immediate mode: a counter dashboard](getting-started/immediate-mode.md) |
| `samples/DotTui.Retained` | `dotnet run --project samples/DotTui.Retained` | A declarative name-entry form built from retained-mode controls, state and commands - see [Retained mode: a declarative form](getting-started/retained-mode.md) |
| `samples/DotTui.Gallery` | `dotnet run --project samples/DotTui.Gallery` | Every widget/control family, text/document feature, animation, image/3D/audio and terminal-emulation feature, each on a real, interactive page |

## `DotTui.Gallery`

`GalleryRoot` (the sample's root `Component`, in `Program.cs`) lays out a title bar with a breadcrumb, a grouped **Pages** sidebar listing all twenty-seven pages, grouped by area (Basics, Inputs, Layout, Navigation, Data, Documents, Interaction, Media, System), the active page under its title and subtitle, and a key-hint footer, all inside an `Overlay` that also hosts the keys dialog (`?`, or F1). It registers all four image presenters (`BlocksPresenter`, `KittyPresenter`, `SixelPresenter`, `ITerm2Presenter`) on mount: `Frame.SubmitLayer` silently drops a pixel layer whose presenter was never registered, so without this every image/canvas/3D page would render nothing at all in a real terminal. Every page is backed by real production widgets and APIs; none is a static screenshot or a placeholder.

Focus starts on the sidebar: Up/Down or Left/Right (or Home/End, or a mouse click) chooses a page, Tab moves into it, and Escape returns to the sidebar from anywhere a control has not already claimed Escape (the command palette closes itself first). Only the active page is visible, so Tab never lands on a control on a page you cannot see.

Two switches change how the Gallery runs. `--serve` hosts one Gallery per browser connection through `DotTui.Web` instead of using the process's own terminal (see [Serving to a browser](media/web-serving.md)), and `--devtools` turns on the inspector, with F12 for the panel and F11 for control outlines (see [DevTools](concepts/devtools.md)).

The shell is responsive. `ShellLayout` (in `Program.cs`) arranges it for whatever size the terminal reports, re-evaluated on every resize, with two independent breakpoints:

- **Narrow** (under about 100 columns): the sidebar collapses into a one-row page switcher on the right of the title bar, `‹ Group · Page n/N ›`. It is the same focusable control with the same keys, and its arrows are clickable.
- **Short** (under 30 rows): the blank spacer, the footer rule and the page subtitle are dropped, so an 80×24 terminal still has 19 rows for page content.

Pages follow the same rule where it matters. The Image / Canvas / Charts page puts the chart and canvas side by side when the panel is too short to stack all three regions readably, and the keys dialog wraps descriptions instead of clipping them. Pages do not scroll: every page is laid out to fit 80×24.

`Chrome.cs` holds the gallery's visual system, shared by the shell and every page: `Theme` (one small palette: accent, muted, subtle, success, warning, danger, warm; foreground colour and weight only, so the gallery respects the terminal's own background and light themes), `Card` (a titled rounded panel whose border turns accent while focus is inside it), `Caption` (muted, word-wrapped text), `RichLabel` (one row of styled runs), and the `Sidebar`/`PageHost` navigation controls. These are sample code built on the public `Block`, `Text`, `StyledText` and `Style` APIs, not library types.

The files under `samples/DotTui.Gallery/Pages/` map onto the guide as follows:

| File | Page(s) it defines | Demonstrates |
|---|---|---|
| `CounterDashboardPage.cs` | `CounterDashboardPage` | The same counter, built once the immediate way (writing cells directly in `RenderCore`/`OnKey`) and once the retained way (`State<int>` + `Binding` + `Command`), switchable side by side - [Immediate mode](getting-started/immediate-mode.md), [Retained mode](getting-started/retained-mode.md) |
| `EditableFormPage.cs` | `EditableFormPage`, `StackedForm` | `Field`/`Form` with synchronous validators - [Retained-mode controls](widgets/retained-controls.md) |
| `TableTreePage.cs` | `TableTreePage`, `SyntheticRowSource`, `TableHost`, `SyntheticChildSource`, `TreeHost` | A `Table<T>` virtualizing 100,000 rows through `IItemSource<T>` with no backing array, and a `Tree<T>` lazily loading children through `IAsyncChildSource<T>` - [Retained-mode controls](widgets/retained-controls.md) |
| `DocumentsPages.cs` | `CodeEditorPage`, `CodeEditorControl`, `MarkdownDiffPage`, `MarkdownPane`, `DiffPane` | A multiline code editor over `TextDocument`/`EditorState` rendered with `CodeView` + `CSharpHighlighter`, and streaming Markdown alongside a `TextDiff.Compare` diff view - [Text editing](text/text-editing.md), [Documents and syntax highlighting](text/documents-and-syntax.md) |
| `InputsPage.cs` | `InputsPage` | `Slider`, `RadioGroup<T>`, `ToggleSwitch`, `Select<T>`, `MultiSelect<T>` and `Calendar`, each with live value feedback - [Retained-mode controls](widgets/retained-controls.md) |
| `LayoutPage.cs` | `LayoutPage` | `Grid`, `Dock`, `Splitter`, `ScrollView` + `Scrollbar`, and the immediate `Separator`, `Padding`, `Fill` and `Clear` widgets, in four switchable panes - [Retained-mode controls](widgets/retained-controls.md) |
| `NavigationPage.cs` | `NavigationPage` | `MenuBar` commands, `Breadcrumb`, a live `StatusBar`, a focus-driven `Tooltip` and an anchored `Popover` that Escape closes - [Retained-mode controls](widgets/retained-controls.md) |
| `DataPage.cs` | `DataPage` | `BarChart`, `Sparkline`, `LineGauge`, `ProgressBar`, `Spinner`, a `ListWidget<T>` and a sortable, editable `DataGrid<T>` - [Immediate-mode widgets](widgets/immediate-widgets.md) |
| `TextWidgetsPage.cs` | `TextWidgetsPage` | `Paragraph`, the static `MarkdownView`, `TextEditor`, `TextArea` and `ButtonWidget` - [Text editing](text/text-editing.md), [Documents and syntax highlighting](text/documents-and-syntax.md) |
| `CommandPaletteModalPage.cs` | `CommandPaletteModalPage`, `PaletteDialog` | A `CommandPalette` hosted in a genuinely attached/detached modal `Dialog`, so its focus-scope push/pop runs for real on each open/close - [Retained-mode controls](widgets/retained-controls.md) |
| `ClipboardPage.cs` | `ClipboardPage` | A round trip through `Application.Clipboard`, a local copy mirrored to the host clipboard with OSC 52 where the terminal supports it - [Terminal sessions](concepts/terminal-sessions.md) |
| `LogOutputPage.cs` | `LogOutputPage`, `LogHostControl` | A `LogView` ring buffer fed both by a button press and by a genuine background heartbeat task registered via `Application.RunBackground` - [Immediate-mode widgets](widgets/immediate-widgets.md) |
| `GraphicsPages.cs` | `ImageCanvasChartsPage`, `ImageFilePage`, `ObjScenePage` | An animated `Chart`, `Canvas` plot and a synthesized raster image submitted as a pixel layer; a generated PNG (or the file named by `DOTTUI_GALLERY_IMAGE`) decoded by `ImageDecoder` and shown through `ImageView` and `DrawImage` with every `ImageFit`; meshes parsed by `ObjLoader` and drawn through the real `SoftwareRenderer3D` pipeline - [Images](media/images.md), [3D rendering](media/3d-rendering.md) |
| `AudioTerminalPages.cs` | `AudioControlsPage`, `TerminalDemoPage` | Sine, square and saw tones, a generated WAV (`WavDecoder`) and an FFmpeg-decoded source played through `AudioEngine` with volume and frequency `Slider`s, reporting honestly when no device or FFmpeg exists; a live, interactive shell (`$SHELL`, `/bin/sh`, or `cmd.exe` on Windows) on a pseudo-terminal, run through `EmbeddedProcess` and shown in a `TerminalView` (Ctrl+] returns to the page list) - [Audio](media/audio.md), [Embedded terminals](media/embedded-terminal.md) |
| `CapabilityDiagnosticsPage.cs` | `CapabilityDiagnosticsPage` | The live, actually negotiated `TerminalCapabilities` for the open session (truthfully, including `Unknown`/unsupported states) - [Terminal sessions](concepts/terminal-sessions.md) |
| `FilesPage.cs` | `FilesPage` | A `DirectoryTree` over `/etc` (the current directory where that does not exist) with live `DirectoryChanged`/`FileActivated` feedback and a hidden-entries toggle, where unreadable folders show `(access denied)`; buttons that open `FileDialog.ShowOpenAsync` (one file and several), `ShowSaveAsync` and `ShowFolderAsync` there and report the result - [File tree and file dialogs](widgets/file-dialogs.md) |
| `DialogsPage.cs` | `DialogsPage` | `MessageBox.ShowAsync` with each button set, showing the answer each returns; Escape dismisses with the safe answer - [Retained-mode controls](widgets/retained-controls.md#messagebox) |
| `PickersPage.cs` | `PickersPage` | Two `ComboBox<string>`s over a list of languages, one with free text and one without, each reporting its pick - [Retained-mode controls](widgets/retained-controls.md#comboboxt) |
| `ContainersPage.cs` | `ContainersPage` | `Application.ShowToast` notifications, a `Wizard` whose Next button stays disabled until its step is valid and an `Accordion` - [Toasts, wizards and accordions](widgets/containers.md) |
| `InputWidgetsPage.cs` | `InputWidgetsPage`, `BigTextEditor`, `BigTextDemo`, `WidgetWithResult`, `ShowcaseLayout` | A `DatePicker` with a range, a `MaskedInput` with a phone mask, a `ColorPicker` and a `BigTextView` driven by a text field, each reporting its value - [Input widgets](widgets/input-widgets.md) |
| `ThemesPage.cs` | `ThemesPage`, `ThemePicker`, `TokenSwatches` | Switching the whole application between Auto (follow the terminal), `Theme.Dark`, `Theme.Light`, `Theme.HighContrast` and a theme loaded from `themes/solarized-dark.json`, with one swatch per theme token - [Themes](concepts/themes.md) |
| `TextMatePage.cs` | `TextMatePage` | A `TextEditor` per bundled TextMate grammar (C#, JSON, Python, JavaScript, Rust, Go, shell, YAML, SQL), highlighted live by `TextMateHighlighter` and switched with a `Tabs` strip - [TextMate grammars](text/textmate-grammars.md) |
| `ChatTranscriptPage.cs` | `ChatTranscriptPage` | A chat transcript: a virtualised, follow-end `ScrollView` (vertical, scrollbar, primary view) of `MarkdownContent` messages; a canned reply revealed by an `Animation` on the frame clock with `MarkdownContent.Append`, so headings, lists, a table and highlighted C# and Kotlin code (`TextMateHighlighterProvider`) arrive as they would from a model; a `LoadingIndicator` row while it streams; and a soft-wrapping `TextEditor` with a `CompletionController` that completes `/` commands. Enter sends (a page-level `OnPreviewKey`, yielding to the completion popup), Shift+Enter or Alt+Enter adds a line, Ctrl+K and Ctrl+Y cut and yank - [Transcripts](widgets/transcripts.md), [Lists and completion](widgets/lists-and-completion.md), [Text editing](text/text-editing.md) |
| `KeyboardHelpPage.cs` | `KeyboardHelpPage` | A static reference of the Gallery's real key bindings; its `Shortcuts` table backs the keys dialog described below rather than appearing as its own page |

## The keys dialog

`GalleryRoot` overrides `OnPreviewKey`, which every `Control` runs on the *preview* pass before a key reaches whichever child actually has focus. `?` is the primary help key and F1 is an alias; `Ctrl+Q` always quits, and plain `q` quits too. The plain `?` and `q` keys are shell shortcuts only while the focused control is not taking typed text (a `TextInput`, `TextEditor`, `MaskedInput`, `FindReplaceBar` or `TerminalView`), so typing a question mark into a field still types it:

```csharp
protected override bool OnPreviewKey(KeyEvent e)
{
    if (e.Action != KeyAction.Press) return false;
    if (e.Key == Key.F1) { ToggleHelp(); return true; }
    if (e.Key != Key.Character) return false;
    if (e.Text == "q" && e.Modifiers.HasFlag(KeyModifiers.Control)) { Application.RequestExit(); return true; }
    if (e.Modifiers.HasFlag(KeyModifiers.Control) || e.Modifiers.HasFlag(KeyModifiers.Alt) || IsTextEntry(Application.FocusedControl)) return false;
    if (e.Text == "?") { ToggleHelp(); return true; }
    if (e.Text == "q") { Application.RequestExit(); return true; }
    return false;
}
```

`ToggleHelp()` adds or removes a `HelpDialog` control from the root `Overlay`. `Overlay` stacks every visible child across its full bounds, so the dialog fills only its own centred box with the `Overlay` token and draws a rounded, accent-bordered `Block` titled "Keys" listing `KeyboardHelpPage.Shortcuts` as key/description pairs, keys in bold `Accent`. That one table is the single source of truth for both the reference page and the dialog. The footer's key hints name `?` on every page; `?` or Escape closes the dialog (the close hint reads `? / Esc close`).

The shell content sits in a `Column` whose `LayoutStyle.Padding` supplies the side margins.

Escape uses the opposite pass. `GalleryRoot` also overrides `OnKey`, which runs on the *bubble* pass after the focused control and its ancestors have had their turn, so a page control that handles Escape itself (the command palette dialog) always wins, and only an otherwise unhandled Escape returns focus to the sidebar.
