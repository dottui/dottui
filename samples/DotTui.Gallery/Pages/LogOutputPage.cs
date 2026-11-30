// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Inline log output gallery page: a real <see cref="LogView"/> (bounded ring buffer) fed by a
/// button press plus a genuine background heartbeat task registered via
/// <see cref="Application.RunBackground"/>, proving live-updating inline log output rather than a static
/// pre-filled list.</summary>
public sealed class LogOutputPage : Component
{
    private readonly LogView _log = new() { Capacity = 200 };
    private readonly CancellationTokenSource _cts = new();

    protected override Control CreateContent()
    {
        var host = new LogHostControl(_log);
        var addNow = new Command("log.add", _ =>
        {
            _log.Add($"[{DateTime.Now:T}] manual entry");
            Invalidate();
            return ValueTask.CompletedTask;
        }, "Log now");

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Button("Log now", addNow));
        column.Add(new Card("Output", host) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } });
        return column;
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _ = Application.RunBackground(async token =>
        {
            var i = 0;
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                _log.Add($"[{DateTime.Now:T}] heartbeat #{++i}");
                await Application.Dispatcher.InvokeAsync(() => { Invalidate(); return ValueTask.CompletedTask; }, token).ConfigureAwait(false);
            }
        }, _cts.Token);
    }

    protected override void OnUnmounted()
    {
        _cts.Cancel();
        base.OnUnmounted();
    }
}

internal sealed class LogHostControl : Control
{
    private readonly LogView _log;
    public LogHostControl(LogView log) { _log = log; LayoutStyle = new LayoutStyle { FlexGrow = 1 }; }
    protected override void RenderCore(Frame frame) => frame.Render(_log, Bounds);
}
