using ShortsCreator.Wpf.Scenes;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;

namespace ShortsCreator.Wpf.Views;

public sealed class ClipTimeline : FrameworkElement
{
    private const double Padding = 9;
    private const double TrackHeight = 24;
    private DragPart _drag;
    private double _anchor;
    private double _windowStart;
    private double _windowEnd;
    private double _clipStart;
    private double _clipEnd;

    private enum DragPart { None = 0, Position = 1, Start = 2, End = 3, Range = 4 }

    public bool IsOverview { get; set; }
    internal EditorSession? Session { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(RenderSize);
        dc.DrawRectangle(FindBrush("Bg.Surface", Brushes.Black), null, bounds);
        if (IsKeyboardFocused)
            dc.DrawRectangle(null, new Pen(FindBrush("Accent.Text", Brushes.White), 1), bounds);
        if (Session is not { HasVideo: true } session || ActualWidth <= 2 * Padding)
            return;

        var (start, end) = Window(session);
        var track = new Rect(Padding, 4, ActualWidth - 2 * Padding, TrackHeight);
        dc.DrawRectangle(FindBrush("Bg.ScrollTrack", Brushes.DarkSlateGray), null, track);
        var selected = FindBrush("Accent.Text", Brushes.SkyBlue);
        var position = FindBrush("Fg.Primary", Brushes.White);
        if (IsOverview && session.ZoomEnd - session.ZoomStart < session.Duration)
            dc.DrawRectangle(null, new Pen(position, 1),
                new Rect(X(session.ZoomStart, start, end), track.Top + 1,
                    X(session.ZoomEnd, start, end) - X(session.ZoomStart, start, end), track.Height - 2));
        if (session.TryGetClip(out double first, out double last) && first < end && last > start)
        {
            double left = X(Math.Clamp(first, start, end), start, end);
            double right = X(Math.Clamp(last, start, end), start, end);
            dc.PushOpacity(0.35);
            dc.DrawRectangle(selected, null, new Rect(left, track.Top + 3, right - left, track.Height - 6));
            dc.Pop();
            if (!IsOverview)
            {
                if (first >= start)
                    dc.DrawLine(new Pen(selected, 4), new(left, track.Top + 2), new(left, track.Bottom - 2));
                if (last <= end)
                    dc.DrawLine(new Pen(selected, 4), new(right, track.Top + 2), new(right, track.Bottom - 2));
            }
        }

        if (session.Position >= start && session.Position <= end)
        {
            double x = X(session.Position, start, end);
            dc.DrawLine(new Pen(position, 2), new(x, track.Top - 1), new(x, track.Bottom + 3));
        }
        var firstLabel = Label(start, position);
        var lastLabel = Label(end, position);
        dc.DrawText(firstLabel, new Point(track.Left, track.Bottom + 3));
        dc.DrawText(lastLabel, new Point(Math.Max(track.Left, track.Right - lastLabel.Width), track.Bottom + 3));
        var middle = Label((start + end) / 2, position);
        if (track.Width > 3 * Math.Max(firstLabel.Width, lastLabel.Width) + 32)
            dc.DrawText(middle, new Point((ActualWidth - middle.Width) / 2, track.Bottom + 3));
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Session is not { HasVideo: true, Busy: false } session || ActualWidth <= 2 * Padding)
            return;
        Focus();
        if (!CaptureMouse())
            return;
        var point = e.GetPosition(this);
        (_windowStart, _windowEnd) = Window(session);
        _anchor = TimeAt(point.X);
        _drag = DragPart.Position;
        if (!IsOverview && point.Y >= 4 && point.Y <= TrackHeight + 4 &&
            session.TryGetClip(out _clipStart, out _clipEnd))
        {
            double left = _clipStart >= _windowStart ? Math.Abs(point.X - X(_clipStart, _windowStart, _windowEnd)) : double.PositiveInfinity;
            double right = _clipEnd <= _windowEnd ? Math.Abs(point.X - X(_clipEnd, _windowStart, _windowEnd)) : double.PositiveInfinity;
            if (left <= 8 && left <= right)
                _drag = DragPart.Start;
            else if (right <= 8)
                _drag = DragPart.End;
            else if (_anchor > _clipStart && _anchor < _clipEnd)
                _drag = DragPart.Range;
        }
        if (_drag == DragPart.Position)
            UpdateDrag(point.X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag != DragPart.None)
            UpdateDrag(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == DragPart.None)
            return;
        UpdateDrag(e.GetPosition(this).X);
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = DragPart.None;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Session is not { HasVideo: true, Busy: false } session || e.Key is not (Key.Home or Key.End or Key.Left or Key.Right))
            return;
        double step = (IsOverview || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ? 5 : 0.1;
        session.Position = Math.Clamp(e.Key switch
        {
            Key.Home => 0,
            Key.End => session.Duration,
            Key.Left => session.Position - step,
            _ => session.Position + step,
        }, 0, session.Duration);
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TimelinePeer(this);

    private void UpdateDrag(double x)
    {
        if (Session is not { Busy: false } session)
            return;
        double time = TimeAt(x);
        switch (_drag)
        {
            case DragPart.Start:
                session.SetClip(Math.Min(time, Math.Max(0, _clipEnd - 0.001)), _clipEnd);
                break;
            case DragPart.End:
                session.SetClip(_clipStart, Math.Max(time, Math.Min(session.Duration, _clipStart + 0.001)));
                break;
            case DragPart.Range:
                double delta = Math.Clamp(time - _anchor, -_clipStart, Math.Max(0, session.Duration - _clipEnd));
                session.SetClip(_clipStart + delta, _clipEnd + delta);
                break;
            case DragPart.Position:
                session.Position = time;
                break;
        }
    }

    private (double Start, double End) Window(EditorSession session) =>
        IsOverview ? (0, session.Duration) : (session.ZoomStart, session.ZoomEnd);

    private double X(double time, double start, double end) =>
        Padding + (time - start) / Math.Max(0.001, end - start) * (ActualWidth - 2 * Padding);

    private double TimeAt(double x) =>
        _windowStart + (_windowEnd - _windowStart) * Math.Clamp((x - Padding) / (ActualWidth - 2 * Padding), 0, 1);

    private Brush FindBrush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private FormattedText Label(double seconds, Brush ink) => new(EditorSession.Stamp(seconds),
        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
        TryFindResource("Font.Size.S") is double size ? size : 12, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private sealed class TimelinePeer(ClipTimeline owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        public bool IsReadOnly => owner.Session is not { HasVideo: true, Busy: false };
        public double LargeChange => 5;
        public double SmallChange => owner.IsOverview ? 5 : 0.1;
        public double Minimum => 0;
        public double Maximum => owner.Session?.Duration ?? 1;
        public double Value => owner.Session?.Position ?? 0;

        public void SetValue(double value)
        {
            if (IsReadOnly || !owner.IsEnabled)
                throw new ElementNotEnabledException();
            if (!double.IsFinite(value) || value < Minimum || value > Maximum)
                throw new ArgumentOutOfRangeException(nameof(value));
            owner.Session!.Position = value;
        }

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

        protected override string GetClassNameCore() => nameof(ClipTimeline);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    }
}
