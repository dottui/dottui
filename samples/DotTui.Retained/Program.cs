// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Widgets;

// DotTui.Retained: a minimal form built with the fluent builder (AddChildren, Bind, BindTwoWay) over
// Application, Column, Label, TextInput, Button, State<T> and Command.

await using var app = new Application();

var name = new State<string>(string.Empty);
var greeting = new State<string>("Enter your name and press Submit.");

var submitCommand = new Command(
    "submit",
    async token =>
    {
        var trimmed = name.Value.Trim();
        await Task.Delay(150, token); // an async round-trip - e.g. a real save/validate call
        greeting.Value = trimmed.Length == 0
            ? "Please enter a name first."
            : $"Hello, {trimmed}! Submitted at {DateTime.Now:T}.";
    },
    displayName: "Submit");

var quitCommand = new Command(
    "quit",
    token => { app.RequestExit(); return ValueTask.CompletedTask; },
    displayName: "Quit");

var nameInput = new TextInput().BindTwoWay(TextInput.TextProperty, name);

var root = new Column().AddChildren(
    new Label("DotTui.Retained sample \u2014 minimal form"),
    new Label("Name:"),
    nameInput,
    new Label().Bind(Label.TextProperty, name, value => $"Characters typed: {value.Length}"),
    new Button("Submit", submitCommand),
    new Button("Quit", quitCommand),
    new Label("(Tab/Shift+Tab moves focus; Enter/Space activates a button.)"),
    new Label().Bind(Label.TextProperty, greeting));

// SetFocus runs on the dispatcher thread, which exists once the Application constructor returns;
// bindings need no such wrapper because they activate when the tree mounts.
await app.Dispatcher.InvokeAsync(() =>
{
    app.SetFocus(nameInput);
    return ValueTask.CompletedTask;
});

return await app.RunAsync(root);
