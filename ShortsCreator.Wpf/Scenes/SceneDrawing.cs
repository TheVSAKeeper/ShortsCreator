using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShortsCreator.Wpf.Scenes;

internal static class SceneDrawing
{
    private static readonly Brush[] Placeholders =
    [
        new SolidColorBrush(Color.FromRgb(54, 75, 96)),
        new SolidColorBrush(Color.FromRgb(76, 63, 105)),
        new SolidColorBrush(Color.FromRgb(56, 90, 83)),
        new SolidColorBrush(Color.FromRgb(73, 79, 91)),
    ];

    public static Rect ImageRect(SceneBox layout, SceneBox crop, string fit)
    {
        var box = ToRect(layout);
        if (fit == "cover")
            return box;
        double scale = Math.Min(box.Width / crop.Width, box.Height / crop.Height);
        double width = Math.Max(1, Math.Round(crop.Width * scale));
        double height = Math.Max(1, Math.Round(crop.Height * scale));
        return new(box.X + Math.Floor((box.Width - width) / 2), box.Y + Math.Floor((box.Height - height) / 2),
            width, height);
    }

    public static SceneBox CropToCover(SceneBox crop, SceneBox layout)
    {
        double ratio = layout.Width / (double)layout.Height;
        int width = Math.Clamp((int)Math.Round(crop.Height * ratio), 2, crop.Width);
        int height = Math.Clamp((int)Math.Round(crop.Width / ratio), 2, crop.Height);
        return new(crop.X + (crop.Width - width) / 2, crop.Y + (crop.Height - height) / 2, width, height);
    }

    public static void Draw(DrawingContext dc, ShortsProfile profile, ImageSource? frame, int selected, string caption)
    {
        var canvas = new Rect(0, 0, profile.OutputWidth, profile.OutputHeight);
        dc.DrawRectangle(Brushes.Black, null, canvas);
        dc.DrawRectangle(BrushFor(profile.BackgroundColor), null, canvas);
        for (int i = 0; i < profile.Layers.Count; i++)
        {
            var layer = profile.Layers[i];
            if (!layer.Visible)
                continue;
            DrawLayer(dc, layer, profile, frame, i);
        }

        DrawCaption(dc, profile, caption);
        if (selected >= 0 && selected < profile.Layers.Count)
        {
            var box = ToRect(profile.Layers[selected].Layout);
            double grip = Math.Min(profile.OutputWidth, profile.OutputHeight) / 60d;
            var line = new Pen(Brushes.Cyan, Math.Max(1, grip / 3));
            dc.DrawRectangle(null, line, box);
            foreach (var corner in new[] { box.TopLeft, box.TopRight, box.BottomLeft, box.BottomRight })
                dc.DrawEllipse(Brushes.Cyan, null, corner, grip / 2, grip / 2);
        }
    }

    private static void DrawLayer(DrawingContext dc, ShortsLayer layer, ShortsProfile profile, ImageSource? frame, int index)
    {
        int width = frame is BitmapSource bitmap ? bitmap.PixelWidth : (int)(frame?.Width ?? profile.SourceWidth);
        int height = frame is BitmapSource image ? image.PixelHeight : (int)(frame?.Height ?? profile.SourceHeight);
        var crop = layer.Crop.Scale(profile.SourceWidth, profile.SourceHeight, width, height);
        var rect = ImageRect(layer.Layout, crop, layer.Fit);
        if (layer.Fit == "cover")
            crop = CropToCover(crop, layer.Layout);
        Brush ink = frame is null ? Placeholders[index % Placeholders.Length] : new ImageBrush(frame)
        {
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new(crop.X / (double)width, crop.Y / (double)height,
                crop.Width / (double)width, crop.Height / (double)height),
            Stretch = Stretch.Fill,
        };
        double radius = Math.Min(layer.CornerRadius, Math.Min(rect.Width, rect.Height) / 2);
        var clip = new RectangleGeometry(rect, radius, radius);
        dc.PushClip(clip);
        dc.DrawRectangle(ink, null, rect);
        if (layer.Vignette)
        {
            var vignette = new RadialGradientBrush(Colors.Transparent, Color.FromArgb(160, 0, 0, 0))
            {
                RadiusX = 0.72,
                RadiusY = 0.72,
            };
            dc.DrawRectangle(vignette, null, rect);
        }
        if (layer.BorderWidth > 0 && layer.BorderColor is { } color)
            dc.DrawGeometry(null, new Pen(BrushFor(color), layer.BorderWidth * 2d), clip);
        if (frame is null)
        {
            var name = new FormattedText(layer.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), Math.Min(33, rect.Height / 4), Brushes.White, 1)
            {
                MaxTextWidth = Math.Max(1, rect.Width - 10),
                TextAlignment = TextAlignment.Center,
            };
            dc.DrawText(name, new(rect.X + 5, rect.Y + (rect.Height - name.Height) / 2));
        }
        dc.Pop();
    }

    public static void DrawCaption(DrawingContext dc, ShortsProfile profile, string text)
    {
        var style = profile.Caption;
        if (MeasureCaption(profile, text) is not { } measured)
            return;
        var (panel, caption, padding) = measured;
        dc.PushClip(new RectangleGeometry(panel));
        dc.DrawRectangle(BrushFor(style.BackgroundColor), null, panel);
        var origin = new Point(panel.X + padding, panel.Y + padding);
        if (style.OutlineColor is { } outline)
            dc.DrawGeometry(null, new Pen(BrushFor(outline), Math.Clamp(style.PixelSize / 9d, 2, 12)),
                caption.BuildGeometry(origin));
        dc.DrawText(caption, origin);
        dc.Pop();
    }

    internal static (Rect Panel, FormattedText Text, double Padding)? MeasureCaption(ShortsProfile profile, string text)
    {
        var style = profile.Caption;
        if (!style.Visible || string.IsNullOrWhiteSpace(text))
            return null;

        double width = profile.OutputWidth;
        double height = profile.OutputHeight;
        double margin = Math.Min(40, width / 10);
        double padding = Math.Min(16, width / 10);
        double y = Math.Clamp(style.Y ?? 350, 0, height - 1);
        var foreground = BrushFor(style.TextColor);
        var caption = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(style.FontName), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            Math.Min(style.PixelSize, Math.Max(width, height)), foreground, 1)
        {
            MaxTextWidth = Math.Max(1, width - 2 * (margin + padding)),
            MaxTextHeight = Math.Max(1, height - 2 * padding),
            TextAlignment = style.Alignment switch
            {
                "left" => TextAlignment.Left,
                "right" => TextAlignment.Right,
                _ => TextAlignment.Center,
            },
            Trimming = TextTrimming.CharacterEllipsis,
        };
        caption.MaxTextWidth = Math.Max(1, Math.Ceiling(caption.Width));
        double panelWidth = Math.Min(width, caption.MaxTextWidth + 2 * padding);
        double panelHeight = Math.Min(height, caption.Height + 2 * padding);
        double x = style.X ?? (style.Alignment switch
        {
            "left" => margin,
            "right" => width - margin - panelWidth,
            _ => (width - panelWidth) / 2,
        });
        var panel = new Rect(Math.Clamp(x, 0, width - panelWidth), Math.Min(y, height - panelHeight),
            panelWidth, panelHeight);
        return (panel, caption, padding);
    }

    public static Rect ToRect(SceneBox box) => new(box.X, box.Y, box.Width, box.Height);

    private static SolidColorBrush BrushFor(string html)
    {
        string argb = html.Length == 9 ? "#" + html[7..] + html[1..7] : html;
        return new((Color)ColorConverter.ConvertFromString(argb));
    }
}
