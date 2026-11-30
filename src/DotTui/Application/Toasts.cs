// SPDX-License-Identifier: MIT

using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui;

/// <summary>The severity of a toast, which picks its colour and glyph.</summary>
public enum ToastKind
{
    /// <summary>Neutral information.</summary>
    Info,
    /// <summary>Something worked.</summary>
    Success,
    /// <summary>Something needs attention.</summary>
    Warning,
    /// <summary>Something failed.</summary>
    Error,
}

public sealed partial class Application
{
    private const int MaxVisibleToasts = 5;

    /// <summary>The default time a toast stays on screen.</summary>
    public static TimeSpan DefaultToastDuration { get; } = TimeSpan.FromSeconds(4);

    private ToastHost? _toastHost;
    private OverlayHandle? _toastOverlay;

    /// <summary>Shows a short, transient message in the bottom-right corner of the screen. Toasts stack with the newest at the bottom, at most five at a time (showing a sixth dismisses the
    /// oldest), each at most 40 columns wide with the message wrapped. They never take focus or block input, vanish after <paramref name="duration"/> (timed on the application's
    /// <see cref="TimeProvider"/>) and are dismissed early by a click. May be called from any thread.</summary>
    /// <param name="message">The message; line breaks are kept.</param>
    /// <param name="kind">The severity.</param>
    /// <param name="duration">How long the toast stays; null means <see cref="DefaultToastDuration"/> (4 seconds) and <see cref="Timeout.InfiniteTimeSpan"/> keeps it until clicked.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is zero or negative (other than <see cref="Timeout.InfiniteTimeSpan"/>).</exception>
    public void ShowToast(string message, ToastKind kind = ToastKind.Info, TimeSpan? duration = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var lifetime = duration ?? DefaultToastDuration;
        if (lifetime <= TimeSpan.Zero && lifetime != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(duration), "A toast must stay for a positive duration.");
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.PostAsync(() => ShowToastCore(message, kind, lifetime));
            return;
        }
        ShowToastCore(message, kind, lifetime);
    }

    private void ShowToastCore(string message, ToastKind kind, TimeSpan lifetime)
    {
        if (_toastHost is not { IsOpen: true })
        {
            _toastHost = new ToastHost();
            _toastOverlay = ShowOverlay(_toastHost, OverlayPlacement.Corner(ScreenCorner.BottomRight, margin: 1), new OverlayOptions { Modal = false, CloseOnEscape = false, CloseOnOutsideClick = false });
        }
        var host = _toastHost;
        var toast = new ToastView(host, message, kind);
        host.Add(toast);
        while (host.Children.Count > MaxVisibleToasts) host.Dismiss((ToastView)host.Children[0]);
        toast.StartTimer(TimeProvider, Dispatcher, lifetime);
        Invalidate();
    }

    private void ToastsEmptied()
    {
        var overlay = _toastOverlay;
        _toastOverlay = null;
        _toastHost = null;
        overlay?.Close();
    }

    /// <summary>The single overlay content that stacks every live toast: one overlay (rather than one per toast) means the stack is laid out together, newest at the bottom, with nothing to keep in step.</summary>
    private sealed class ToastHost : Control
    {
        public ToastHost()
        {
            Accessibility = new AccessibilityInfo { Role = "region", AccessibleName = "Notifications" };
        }

        public bool IsOpen { get; private set; } = true;

        public void Dismiss(ToastView toast)
        {
            if (!Children.Contains(toast)) return;
            toast.StopTimer();
            Remove(toast);
            Invalidate();
            if (Children.Count == 0 && IsAttached) Application.ToastsEmptied();
        }

        protected override DesiredSize MeasureCore(MeasureConstraint available)
        {
            var width = 0;
            var height = 0;
            foreach (var child in Children)
            {
                var size = child.Measure(available);
                width = Math.Max(width, (int)Math.Ceiling(size.Width));
                height += (int)Math.Ceiling(size.Height);
            }
            return new DesiredSize(width, height);
        }

        protected override void ArrangeCore(Rect bounds)
        {
            var y = bounds.Bottom;
            for (var i = Children.Count - 1; i >= 0; i--)
            {
                var child = Children[i];
                var height = (int)Math.Ceiling(child.Measure(new MeasureConstraint(bounds.Width, null)).Height);
                y -= height;
                child.Arrange(y >= bounds.Y ? new Rect(bounds.X, y, bounds.Width, height) : new Rect(bounds.X, bounds.Y, 0, 0));
            }
        }

        protected override void OnUnmounted()
        {
            IsOpen = false;
            foreach (var child in Children) ((ToastView)child).StopTimer();
        }
    }

    /// <summary>One toast: a bordered, wrapped message that is never focusable and dismisses itself on a click or when its timer fires.</summary>
    private sealed class ToastView : Control
    {
        private const int MaxWidth = 40;
        private const int ChromeWidth = 2 + 2 + 2; // border, padding, glyph column
        private readonly ToastHost _host;
        private readonly ToastKind _kind;
        private readonly IReadOnlyList<string> _lines;
        private readonly int _width;
        private ITimer? _timer;
        private bool _pressed;

        public ToastView(ToastHost host, string message, ToastKind kind)
        {
            _host = host;
            _kind = kind;
            var lines = new List<string>();
            foreach (var raw in message.ReplaceLineEndings("\n").Split('\n'))
            {
                var wrapped = new TextLayout(raw).Wrap(MaxWidth - ChromeWidth, TextWrap.Word);
                if (wrapped.Count == 0) lines.Add(string.Empty); else lines.AddRange(wrapped);
            }
            _lines = lines;
            _width = Math.Min(MaxWidth, lines.Max(l => new TextLayout(l).DisplayWidth) + ChromeWidth);
            Focusable = false;
            Accessibility = new AccessibilityInfo { Role = kind is ToastKind.Warning or ToastKind.Error ? "alert" : "status", AccessibleName = message };
        }

        public void StartTimer(TimeProvider time, Dispatcher dispatcher, TimeSpan lifetime)
        {
            if (lifetime == Timeout.InfiniteTimeSpan) return;
            _timer = time.CreateTimer(_ => { _ = dispatcher.PostAsync(() => _host.Dismiss(this)); }, null, lifetime, Timeout.InfiniteTimeSpan);
        }

        public void StopTimer()
        {
            _timer?.Dispose();
            _timer = null;
        }

        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(_width, _lines.Count + 2);

        private ThemeToken Token => _kind switch
        {
            ToastKind.Success => ThemeToken.Success,
            ToastKind.Warning => ThemeToken.Warning,
            ToastKind.Error => ThemeToken.Error,
            _ => ThemeToken.Info,
        };

        private string Glyph => _kind switch
        {
            ToastKind.Success => "\u2713",
            ToastKind.Warning => "!",
            ToastKind.Error => "\u2717",
            _ => "i",
        };

        protected override void RenderCore(Frame frame)
        {
            var accent = ThemeStyle(Token);
            frame.Render(new Block(accent) { Border = BorderStyle.Plain }, Bounds);
            var text = ThemeStyle(ThemeToken.Text);
            var innerWidth = Math.Max(0, Bounds.Width - 4);
            for (var i = 0; i < _lines.Count; i++)
            {
                var y = Bounds.Y + 1 + i;
                if (y >= Bounds.Bottom - 1) break;
                frame.Render(new Text(i == 0 ? Glyph : " ", accent), new Rect(Bounds.X + 2, y, Math.Min(1, innerWidth), 1));
                frame.Render(new Text(_lines[i], text), new Rect(Bounds.X + 4, y, Math.Max(0, innerWidth - 2), 1));
            }
        }

        protected internal override bool OnMouse(MouseEvent e)
        {
            // A click: capture on press so the release is delivered here rather than activating whatever is underneath once the toast is gone.
            if (e.Action == MouseAction.Press) { CapturePointer(); _pressed = true; return true; }
            if (e.Action != MouseAction.Release || !_pressed) return false;
            _pressed = false;
            _host.Dismiss(this);
            return true;
        }

        protected override void OnUnmounted() => StopTimer();
    }
}
