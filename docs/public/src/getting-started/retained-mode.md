# Retained mode: a declarative form

This walkthrough builds a minimal name-entry form using retained-mode APIs: `Application`, a `Column` of controls built with the fluent builder, typed observable state with one-way and two-way bindings, and commands. The complete source lives at `samples/DotTui.Retained/Program.cs` - run it with:

```sh
dotnet run --project samples/DotTui.Retained
```

## Creating the application

```csharp
await using var app = new Application();
```

`Application` owns the terminal session, the dispatcher thread, and the render/input loop. Its constructor starts the dispatcher thread immediately - before `RunAsync` is called and before any control tree is attached to it, which matters for the focus setup below.

## Building the control tree

```csharp
var nameInput = new TextInput().BindTwoWay(TextInput.TextProperty, name);

var root = new Column().AddChildren(
    new Label("DotTui.Retained sample — minimal form"),
    new Label("Name:"),
    nameInput,
    new Label().Bind(Label.TextProperty, name, value => $"Characters typed: {value.Length}"),
    new Button("Submit", submitCommand),
    new Button("Quit", quitCommand),
    new Label("(Tab/Shift+Tab moves focus; Enter/Space activates a button.)"),
    new Label().Bind(Label.TextProperty, greeting));
```

`Column`, `Label`, `TextInput` and `Button` are `Control`s - retained, stateful, composable, unlike immediate-mode `IWidget`s which are re-created and rendered fresh every frame. `AddChildren`, `Bind` and `BindTwoWay` are extension methods on `Control` that each return the control they were called on, so a tree reads as nested calls. `Column` lays its children out vertically; `Tab`/`Shift+Tab` moves focus between focusable controls, `Enter`/`Space` activates a focused button. Init-only properties stay in object initialisers; `WithLayout`, `AddAt` (for `Grid`) and `AddDocked` (for `Dock`) cover layout and placement.

## Observable state and bindings

```csharp
var name = new State<string>(string.Empty);
var greeting = new State<string>("Enter your name and press Submit.");
```

`State<T>` is a typed observable cell. A bindable property is a typed descriptor exposed as a static field named after the property, for example `Label.TextProperty` or `TextInput.TextProperty`; there are no property-name strings and no reflection, so bindings are AOT-safe.

- `Bind(descriptor, state)` (optionally with a map function) pushes state into the control: every `greeting.Value = ...` assignment updates the label and requests a repaint - no manual re-render call.
- `BindTwoWay(descriptor, state)` also writes the control's value back into the state. Here the text field and `name` stay in step as the user types; the "Characters typed" label is a one-way binding on the same state. When a control coerces a value (for example a date picker clamping to its maximum), the coerced value is written back to the state.

Bindings are tied to the control's mount lifetime. They are applied when the control is mounted (and again on every remount, so the control re-reads the current state), and they are disposed when it is unmounted. For a two-way binding the state wins on mount. Because they activate on the dispatcher thread when the tree mounts, no `Dispatcher.InvokeAsync` wrapper is needed to set them up. The one thing the sample still hops onto the dispatcher for is `app.SetFocus(nameInput)`, because the tree is not mounted yet but the dispatcher thread already exists. See [Declarative bindings](../concepts/application-model.md#declarative-bindings) and [the application model](../concepts/application-model.md#dispatcher-thread-affinity) for the full thread-affinity rule.

## Commands

```csharp
var submitCommand = new Command(
    "submit",
    async token =>
    {
        var trimmed = name.Value.Trim();
        await Task.Delay(150, token);
        greeting.Value = trimmed.Length == 0
            ? "Please enter a name first."
            : $"Hello, {trimmed}! Submitted at {DateTime.Now:T}.";
    },
    displayName: "Submit");
```

`Command` wraps an async action behind a stable name and display name; a `Button` bound to a `Command` invokes it on activation. Because the action runs on the dispatcher, awaiting inside it (here, simulating an async validate/save round-trip) doesn't block input handling for the rest of the app, and assigning back to `greeting.Value` at the end safely triggers the binding above. The command reads the typed text from the `name` state, which the two-way binding keeps current.

```csharp
var quitCommand = new Command(
    "quit",
    token => { app.RequestExit(); return ValueTask.CompletedTask; },
    displayName: "Quit");
```

`app.RequestExit()` is thread-safe and idempotent - it can be called from any command, from any thread, and unblocks `RunAsync`.

## Running the app

```csharp
return await app.RunAsync(root);
```

`RunAsync` attaches `root` as the control tree, drives the render/input loop until `RequestExit` (or a fatal unhandled exception) fires, and returns the process exit code.

```sh
dotnet run --project samples/DotTui.Retained
```

Type a name, press `Submit`, and watch the label update; press `Quit` to exit.

## Where next

- [The application model](../concepts/application-model.md) explains the dispatcher, `Control`, `State<T>` and `Command` contracts this form relies on, and the `ApplicationOptions` you can pass to `new Application(...)`.
- [Layout](../concepts/layout.md) covers `Row`, `Grid`, `Dock` and `ScrollView` beyond the `Column` used here.
- [Keyboard and keybindings](../concepts/keyboard-and-keybindings.md) shows how to bind a `Command` to a key with `app.Keymap`.
- [Themes](../concepts/themes.md) restyles the whole form with one call to `app.SetTheme`.
- [Retained-mode controls](../widgets/retained-controls.md) is the catalogue of controls to put in the tree, and [Testing your app](../testing.md) drives a form like this one without a terminal.
