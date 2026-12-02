using ShortsCreator.Wpf.Scenes;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;

namespace ShortsCreator.Wpf.Views;

public sealed class SourceSurface : FrameworkElement
{
    internal EditorSession? Session { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Session is not { } session)
            return;
        dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        if (session.PreviewFrame is { } frame)
            dc.DrawImage(frame, new Rect(RenderSize));
        var profile = session.Profile;
        if (session.SelectedLayer < 0 || session.SelectedLayer >= profile.Layers.Length)
            return;
        var layer = profile.Layers[session.SelectedLayer];
        var box = SceneDrawing.ToRect(layer.Crop.Scale(profile.SourceWidth, profile.SourceHeight,
            session.SourceWidth, session.SourceHeight));
        double grip = Math.Min(session.SourceWidth, session.SourceHeight) / 65d;
        dc.DrawRectangle(null, new Pen(Brushes.Black, grip / 2), box);
        dc.DrawRectangle(null, new Pen(Brushes.Cyan, grip / 4), box);
        foreach (var corner in new[] { box.TopLeft, box.TopRight, box.BottomLeft, box.BottomRight })
            dc.DrawEllipse(Brushes.Cyan, new Pen(Brushes.Black, grip / 6), corner, grip / 2, grip / 2);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SourceAutomationPeer(this);

    private sealed class SourceAutomationPeer(SourceSurface owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(SourceSurface);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
    }
}
