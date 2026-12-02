using KeepShell.Bootstrap;
using ShortsCreator.Wpf.Scenes;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ShortsCreator.Wpf.Views;

public partial class EditorView : UserControl, IView<EditorSession>
{
    private EditorSession? _session;
    private Drag? _drag;
    private bool _restoring;

    private sealed record Drag(ShortsProfile Original, Point Start, int Horizontal, int Vertical,
        bool IsSource = false, Rect? CaptionPanel = null);

    public EditorView()
    {
        InitializeComponent();
        CaptionFont.ItemsSource = Fonts.SystemFontFamilies.Select(font => font.Source).Order().ToArray();
    }

    internal void SelectInspectorTab(int index) => Inspector.SelectedIndex = index;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not EditorSession session || _session is not null)
            return;
        _session = Preview.Session = session;
        Original.Session = Overview.Session = Detail.Session = session;
        session.PropertyChanged += OnSessionChanged;
        session.ReadLibrary();
        RefreshValues();
        Preview.InvalidateVisual();
        Original.InvalidateVisual();
        Overview.InvalidateVisual();
        Detail.InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        FinishDrag(commit: false);
        if (_session is not null)
            _session.PropertyChanged -= OnSessionChanged;
        _session = Preview.Session = null;
        Original.Session = Overview.Session = Detail.Session = null;
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorSession.Profile) or nameof(EditorSession.SelectedLayer))
        {
            if (_drag is null)
                RefreshValues();
        }
        if (e.PropertyName is nameof(EditorSession.Profile) or nameof(EditorSession.SelectedLayer) or
            nameof(EditorSession.Caption) or nameof(EditorSession.Frame) or nameof(EditorSession.PlayingFrame))
        {
            Preview.InvalidateVisual();
            Original.InvalidateVisual();
        }
        if (e.PropertyName is nameof(EditorSession.Position) or nameof(EditorSession.Duration) or
            nameof(EditorSession.ZoomStart) or nameof(EditorSession.ZoomEnd) or nameof(EditorSession.ClipStart) or
            nameof(EditorSession.ClipEnd) or nameof(EditorSession.HasVideo))
        {
            Overview.InvalidateVisual();
            Detail.InvalidateVisual();
        }
    }

    private void RefreshValues()
    {
        if (_session is not { } session || _restoring)
            return;
        _restoring = true;
        try
        {
            var profile = session.Profile;
            var layer = profile.Layers[Math.Clamp(session.SelectedLayer, 0, profile.Layers.Count - 1)];
            LayerName.Text = layer.Name;
            LayerVisible.IsChecked = layer.Visible;
            LayerCrop.Text = FormatBox(layer.Crop);
            LayerLayout.Text = FormatBox(layer.Layout);
            LayerFit.SelectedValue = layer.Fit;
            LayerRadius.Text = layer.CornerRadius.ToString(CultureInfo.InvariantCulture);
            LayerBorder.Text = layer.BorderWidth.ToString(CultureInfo.InvariantCulture);
            LayerBorderColor.Text = layer.BorderColor ?? "";
            LayerVignette.IsChecked = layer.Vignette;

            var caption = profile.Caption;
            CaptionVisible.IsChecked = caption.Visible;
            CaptionFont.Text = caption.FontName;
            CaptionSize.Text = caption.PixelSize.ToString(CultureInfo.InvariantCulture);
            CaptionX.Text = caption.X?.ToString(CultureInfo.InvariantCulture) ?? "";
            CaptionY.Text = (caption.Y ?? 350).ToString(CultureInfo.InvariantCulture);
            CaptionAlignment.SelectedValue = caption.Alignment;
            CaptionColor.Text = caption.TextColor;
            CaptionBackground.Text = caption.BackgroundColor;
            CaptionOutline.Text = caption.OutlineColor ?? "";

            SceneName.Text = profile.Name;
            SceneCategories.Text = string.Join(Environment.NewLine, profile.Categories);
            SceneBackground.Text = profile.BackgroundColor;
            FrameSizes.Text = $"Исходник {profile.SourceWidth} × {profile.SourceHeight} · Кадр {profile.OutputWidth} × {profile.OutputHeight}";
            SubtitlesEnabled.IsChecked = profile.Subtitles.Enabled;
            SubtitlesEmoji.IsChecked = profile.Subtitles.EmojiEnabled;
            SubtitlesMargin.Text = profile.Subtitles.MarginV.ToString(CultureInfo.InvariantCulture);
            SubtitlesSize.Text = profile.Subtitles.FontSize.ToString(CultureInfo.InvariantCulture);
        }
        finally { _restoring = false; }
    }

    private void OnLayerApply(object sender, RoutedEventArgs e) => Edit(session =>
    {
        var current = session.Profile;
        int index = Math.Clamp(session.SelectedLayer, 0, current.Layers.Count - 1);
        var layers = current.Layers.ToArray();
        layers[index] = layers[index] with
        {
            Name = LayerName.Text.Trim(),
            Visible = LayerVisible.IsChecked == true,
            Crop = ParseBox(LayerCrop),
            Layout = ParseBox(LayerLayout),
            Fit = (string)LayerFit.SelectedValue,
            CornerRadius = Number(LayerRadius),
            BorderWidth = Number(LayerBorder),
            BorderColor = Optional(LayerBorderColor.Text),
            Vignette = LayerVignette.IsChecked == true,
        };
        session.Update(current with { Layers = layers }, index);
    });

    private void OnLayerAdd(object sender, RoutedEventArgs e) => Edit(session =>
    {
        var profile = session.Profile;
        var fullFrame = new SceneBox(0, 0, profile.SourceWidth, profile.SourceHeight);
        var layout = new SceneBox(0, 0, Math.Max(2, profile.OutputWidth / 2), Math.Max(2, profile.OutputHeight / 3));
        var layer = new ShortsLayer
        {
            Id = Guid.NewGuid().ToString("N"), Name = "Новый слой", Crop = fullFrame, Layout = layout,
        };
        session.Update(profile with { Layers = [.. profile.Layers, layer] }, profile.Layers.Count);
    });

    private void OnLayerRemove(object sender, RoutedEventArgs e) => Edit(session =>
    {
        if (session.Profile.Layers.Count == 1)
            throw new InvalidDataException("Сохраните хотя бы один слой. Его можно скрыть.");
        int index = Math.Clamp(session.SelectedLayer, 0, session.Profile.Layers.Count - 1);
        session.Update(session.Profile with
        {
            Layers = session.Profile.Layers.Where((_, layerIndex) => layerIndex != index).ToArray(),
        }, Math.Min(index, session.Profile.Layers.Count - 2));
    });

    private void OnLayerOrder(object sender, RoutedEventArgs e) => Edit(session =>
    {
        var layers = session.Profile.Layers.ToArray();
        int index = session.SelectedLayer;
        int other = index + int.Parse((string)((MenuItem)sender).Tag, CultureInfo.InvariantCulture);
        if (index < 0 || other < 0 || other >= layers.Length)
            return;
        (layers[index], layers[other]) = (layers[other], layers[index]);
        session.Update(session.Profile with { Layers = layers }, other);
    });

    private void OnCaptionApply(object sender, RoutedEventArgs e) => Edit(session =>
        session.Update(session.Profile with
        {
            Caption = new()
            {
                Visible = CaptionVisible.IsChecked == true,
                X = string.IsNullOrWhiteSpace(CaptionX.Text) ? null : Number(CaptionX),
                Y = Number(CaptionY), FontName = CaptionFont.Text.Trim(), PixelSize = Number(CaptionSize),
                Alignment = (string)CaptionAlignment.SelectedValue, TextColor = CaptionColor.Text.Trim(),
                BackgroundColor = CaptionBackground.Text.Trim(), OutlineColor = Optional(CaptionOutline.Text),
            },
        }));

    private void OnProfileApply(object sender, RoutedEventArgs e) => Edit(session =>
        session.Update(session.Profile with
        {
            Name = SceneName.Text.Trim(),
            Categories = SceneCategories.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            BackgroundColor = SceneBackground.Text.Trim(),
            Subtitles = new()
            {
                Enabled = SubtitlesEnabled.IsChecked == true, EmojiEnabled = SubtitlesEmoji.IsChecked == true,
                MarginV = Number(SubtitlesMargin), FontSize = Number(SubtitlesSize),
            },
        }));

    private void OnZoom(object sender, RoutedEventArgs e) =>
        _session?.SetZoom(double.Parse((string)((MenuItem)sender).Tag, CultureInfo.InvariantCulture));

    private void OnCameraPreset(object sender, RoutedEventArgs e) => Edit(session =>
    {
        bool visible = (string)((MenuItem)sender).Tag == "show";
        var layers = session.Profile.Layers.ToArray();
        int index = Array.FindIndex(layers, layer => layer.Id == "camera");
        if (index < 0)
            throw new InvalidDataException("В этой сцене нет слоя «Камера».");
        if (layers[index].Visible == visible)
            return;
        layers[index] = layers[index] with { Visible = visible };
        session.Update(session.Profile with { Layers = layers });
    });

    private void OnLayerVisibility(object sender, RoutedEventArgs e)
    {
        if (_restoring)
            return;
        Edit(session =>
        {
            if (session.SelectedLayer < 0)
                return;
            var layers = session.Profile.Layers.ToArray();
            layers[session.SelectedLayer] = layers[session.SelectedLayer] with { Visible = LayerVisible.IsChecked == true };
            session.Update(session.Profile with { Layers = layers });
        });
    }

    private void OnSourceDown(object sender, MouseButtonEventArgs e)
    {
        if (_session is not { CanEditTimeline: true, SelectedLayer: >= 0 } session)
            return;
        var profile = session.Profile;
        var point = SourcePoint(e.GetPosition(Original), profile);
        var box = SceneDrawing.ToRect(profile.Layers[session.SelectedLayer].Crop);
        double grip = Math.Min(profile.SourceWidth, profile.SourceHeight) / 35d;
        int horizontal = NearEdge(point.X, box.Left, box.Right, grip);
        int vertical = NearEdge(point.Y, box.Top, box.Bottom, grip);
        if (!box.Contains(point) && (horizontal == 0 || vertical == 0))
            return;
        Original.Focus();
        if (Original.CaptureMouse())
        {
            _drag = new(profile, point, horizontal, vertical, IsSource: true);
            session.IsMoving = true;
        }
        e.Handled = true;
    }

    private Point SourcePoint(Point point, ShortsProfile profile) =>
        new(point.X * profile.SourceWidth / Original.ActualWidth, point.Y * profile.SourceHeight / Original.ActualHeight);

    private void OnPreviewDown(object sender, MouseButtonEventArgs e)
    {
        if (_session is not { Busy: false } session)
            return;
        var profile = session.Profile;
        var point = e.GetPosition(Preview);
        if (SceneDrawing.MeasureCaption(profile, session.Caption) is { } caption && caption.Panel.Contains(point))
        {
            Preview.Focus();
            if (Preview.CaptureMouse())
            {
                _drag = new(profile, point, 0, 0, CaptionPanel: caption.Panel);
                session.IsMoving = true;
            }
            e.Handled = true;
            return;
        }
        int selected = session.SelectedLayer;
        double grip = Math.Min(profile.OutputWidth, profile.OutputHeight) / 45d;
        int horizontal = 0, vertical = 0;
        if (selected >= 0 && selected < profile.Layers.Count)
        {
            var box = SceneDrawing.ToRect(profile.Layers[selected].Layout);
            horizontal = NearEdge(point.X, box.Left, box.Right, grip);
            vertical = NearEdge(point.Y, box.Top, box.Bottom, grip);
        }
        if (horizontal == 0 || vertical == 0)
        {
            horizontal = vertical = 0;
            selected = Array.FindLastIndex(profile.Layers.ToArray(), layer =>
                layer.Visible && SceneDrawing.ToRect(layer.Layout).Contains(point));
        }
        session.SelectedLayer = selected;
        Preview.Focus();
        if (selected >= 0 && Preview.CaptureMouse())
        {
            _drag = new(profile, point, horizontal, vertical);
            session.IsMoving = true;
        }
        e.Handled = true;
    }

    private void OnPreviewMove(object sender, MouseEventArgs e)
    {
        if (_drag is not { } drag || _session is not { } session)
            return;
        if (drag.CaptionPanel is { } panel)
        {
            var movement = e.GetPosition(Preview) - drag.Start;
            if (movement.LengthSquared == 0)
                return;
            session.Profile = drag.Original with
            {
                Caption = drag.Original.Caption with
                {
                    X = (int)Math.Clamp(panel.X + movement.X, 0, drag.Original.OutputWidth - panel.Width),
                    Y = (int)Math.Clamp(panel.Y + movement.Y, 0, drag.Original.OutputHeight - panel.Height),
                },
            };
            return;
        }
        if (session.SelectedLayer < 0)
            return;
        var layer = drag.Original.Layers[session.SelectedLayer];
        var box = layer.Layout;
        if (drag.IsSource)
        {
            var area = layer.Crop;
            var movement = SourcePoint(e.GetPosition(Original), drag.Original) - drag.Start;
            int x = (int)Math.Round(movement.X), y = (int)Math.Round(movement.Y);
            var adjusted = drag.Horizontal == 0 && drag.Vertical == 0
                ? MoveBox(area, x, y, drag.Original.SourceWidth, drag.Original.SourceHeight)
                : Resize(area, x, y, drag.Horizontal, drag.Vertical, drag.Original.SourceWidth,
                    drag.Original.SourceHeight, keepRatio: false);
            session.PreviewLayer(box, adjusted);
            return;
        }
        var delta = e.GetPosition(Preview) - drag.Start;
        int dx = (int)Math.Round(delta.X), dy = (int)Math.Round(delta.Y);
        if (drag.Horizontal == 0)
        {
            session.PreviewLayer(box with
            {
                X = Math.Clamp(box.X + dx, 0, drag.Original.OutputWidth - box.Width),
                Y = Math.Clamp(box.Y + dy, 0, drag.Original.OutputHeight - box.Height),
            });
            return;
        }
        bool crop = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (crop)
        {
            var area = layer.Crop;
            int cropX = (int)Math.Round(dx * (double)area.Width / box.Width);
            int cropY = (int)Math.Round(dy * (double)area.Height / box.Height);
            session.PreviewLayer(box, Resize(area, cropX, cropY, drag.Horizontal, drag.Vertical,
                drag.Original.SourceWidth, drag.Original.SourceHeight, keepRatio: false));
        }
        else
        {
            session.PreviewLayer(Resize(box, dx, dy, drag.Horizontal, drag.Vertical,
                drag.Original.OutputWidth, drag.Original.OutputHeight,
                keepRatio: !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
        }
    }

    private void OnPreviewUp(object sender, MouseButtonEventArgs e)
    {
        FinishDrag(commit: true);
        e.Handled = true;
    }

    private void OnPreviewCaptureLost(object sender, MouseEventArgs e) => FinishDrag(commit: false);

    private void FinishDrag(bool commit)
    {
        if (_drag is not { } drag || _session is not { } session)
            return;
        _drag = null;
        session.IsMoving = false;
        session.DragFinished(drag.Original, commit);
        if (drag.IsSource)
            Original.ReleaseMouseCapture();
        else
            Preview.ReleaseMouseCapture();
        RefreshValues();
    }

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (_session is not { } session || e.OriginalSource is TextBox or ComboBox)
            return;
        if (e.Key == Key.Escape)
        {
            FinishDrag(commit: false);
            session.SelectedLayer = -1;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y or Key.S)
        {
            var command = e.Key == Key.Z ? session.UndoCommand : e.Key == Key.Y ? session.RedoCommand : session.SaveSceneCommand;
            command.Execute(null);
        }
        else if (e.Key == Key.I && session.HasVideo)
            session.MarkStartCommand.Execute(null);
        else if (e.Key == Key.O && session.HasVideo)
            session.MarkEndCommand.Execute(null);
        else if (e.Key == Key.Space && session.CanEditTimeline &&
            e.OriginalSource is not (ButtonBase or MenuItem or ListBoxItem))
        {
            if (!e.IsRepeat)
                session.TogglePlaybackCommand.Execute(null);
        }
        else if (Original.IsKeyboardFocused && session.CanEditTimeline && session.SelectedLayer >= 0 &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var profile = session.Profile;
            var layers = profile.Layers.ToArray();
            var layer = layers[session.SelectedLayer];
            int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
            int dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
            var crop = MoveBox(layer.Crop, dx, dy, profile.SourceWidth, profile.SourceHeight);
            if (crop != layer.Crop)
            {
                layers[session.SelectedLayer] = layer with { Crop = crop };
                session.Update(profile with { Layers = layers });
            }
        }
        else if (Preview.IsKeyboardFocused && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            if (session.SelectedLayer < 0)
            {
                var change = e.Key == Key.Left ? -5 : e.Key == Key.Right ? 5 : 0;
                session.Position = Math.Clamp(session.Position + change, 0, session.Duration);
            }
            else
            {
                var profile = session.Profile;
                var layers = profile.Layers.ToArray();
                var layer = layers[session.SelectedLayer];
                var box = layer.Layout;
                int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
                int dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
                layers[session.SelectedLayer] = layer with
                {
                    Layout = box with { X = Math.Clamp(box.X + dx, 0, profile.OutputWidth - box.Width),
                        Y = Math.Clamp(box.Y + dy, 0, profile.OutputHeight - box.Height) },
                };
                session.Update(profile with { Layers = layers });
            }
        }
        else
            return;
        e.Handled = true;
    }

    private void Edit(Action<EditorSession> action)
    {
        if (_session is not { } session || _drag is not null)
            return;
        try
        {
            action(session);
            session.Status = "Изменения применены к сцене.";
        }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or OverflowException)
        {
            session.Status = exception.Message;
        }
    }

    private static int NearEdge(double value, double first, double last, double grip) =>
        Math.Abs(value - first) <= grip ? -1 : Math.Abs(value - last) <= grip ? 1 : 0;

    private static SceneBox MoveBox(SceneBox box, int dx, int dy, int width, int height) =>
        box with { X = Math.Clamp(box.X + dx, 0, width - box.Width), Y = Math.Clamp(box.Y + dy, 0, height - box.Height) };

    private static SceneBox Resize(SceneBox box, int dx, int dy, int xSide, int ySide,
        int frameWidth, int frameHeight, bool keepRatio)
    {
        int maxWidth = xSide < 0 ? box.X + box.Width : frameWidth - box.X;
        int maxHeight = ySide < 0 ? box.Y + box.Height : frameHeight - box.Y;
        int width = Math.Clamp(box.Width + xSide * dx, 2, maxWidth);
        int height = Math.Clamp(box.Height + ySide * dy, 2, maxHeight);
        if (keepRatio)
        {
            double ratio = Math.Abs(dx) >= Math.Abs(dy) ? width / (double)box.Width : height / (double)box.Height;
            ratio = Math.Clamp(ratio, Math.Max(2d / box.Width, 2d / box.Height),
                Math.Min(maxWidth / (double)box.Width, maxHeight / (double)box.Height));
            width = Math.Clamp((int)Math.Round(box.Width * ratio), 2, maxWidth);
            height = Math.Clamp((int)Math.Round(box.Height * ratio), 2, maxHeight);
        }
        return new(xSide < 0 ? box.X + box.Width - width : box.X,
            ySide < 0 ? box.Y + box.Height - height : box.Y, width, height);
    }

    private static string FormatBox(SceneBox box) => $"{box.X}, {box.Y}, {box.Width}, {box.Height}";

    private static SceneBox ParseBox(TextBox field)
    {
        var parts = field.Text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4 || parts.Any(part => !int.TryParse(part, out _)))
            throw new FormatException("Введите четыре целых числа: X, Y, ширина, высота.");
        return new(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]));
    }

    private static int Number(TextBox field) =>
        int.TryParse(field.Text, out int result) ? result : throw new FormatException("Введите целое число в поле размера или позиции.");

    private static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
