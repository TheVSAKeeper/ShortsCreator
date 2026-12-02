using ShortsCreator.Wpf.Scenes;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;

namespace ShortsCreator.Wpf.Views;

public sealed class SceneSurface : FrameworkElement
{
    internal EditorSession? Session { get; set; }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Session is not { } session)
            return;
        drawingContext.PushClip(new RectangleGeometry(new(RenderSize)));
        SceneDrawing.Draw(drawingContext, session.Profile, session.PreviewFrame, session.SelectedLayer, session.Caption);
        drawingContext.Pop();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SurfaceAutomationPeer(this);

    private sealed class SurfaceAutomationPeer(SceneSurface owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(SceneSurface);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
    }
}
