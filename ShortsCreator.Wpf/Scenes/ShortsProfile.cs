using System.Text.Json.Serialization;

namespace ShortsCreator.Wpf.Scenes;

public sealed record SceneBox(int X, int Y, int Width, int Height)
{
    public bool Fits(int frameWidth, int frameHeight) =>
        X >= 0 && Y >= 0 && Width >= 2 && Height >= 2 &&
        X <= frameWidth - Width && Y <= frameHeight - Height;

    public SceneBox Scale(int sourceWidth, int sourceHeight, int width, int height)
    {
        int x = Math.Clamp(ScaleEdge(X, width, sourceWidth), 0, width - 2);
        int y = Math.Clamp(ScaleEdge(Y, height, sourceHeight), 0, height - 2);
        int right = Math.Clamp(ScaleEdge(X + Width, width, sourceWidth), x + 2, width);
        int bottom = Math.Clamp(ScaleEdge(Y + Height, height, sourceHeight), y + 2, height);
        return new(x, y, right - x, bottom - y);
    }

    private static int ScaleEdge(int edge, int actual, int reference) =>
        (int)Math.Round(edge * (double)actual / reference);
}

public sealed record SceneLayer(
    string Id, string Name, bool Visible, SceneBox Crop, SceneBox Layout,
    string Fit, int CornerRadius, int BorderWidth, string? BorderColor, bool Vignette);

public sealed record CaptionStyle(
    bool Visible, int? X, int Y, string FontName, int PixelSize,
    string Alignment, string TextColor, string BackgroundColor, string? OutlineColor);

public sealed record SubtitleStyle(bool Enabled, bool EmojiEnabled, int MarginV, int FontSize);

public sealed record ShortsProfile(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string Format,
    string Name, string[] Categories,
    int SourceWidth, int SourceHeight, int OutputWidth, int OutputHeight,
    string BackgroundColor, SceneLayer[] Layers, CaptionStyle Caption, SubtitleStyle Subtitles)
{
    private static readonly SceneLayer[] Preset =
    [
        new("game", "Игра", true, new(558, 112, 804, 968), new(0, 620, 1080, 1300), "contain", 0, 0, null, true),
        new("camera", "Камера", true, new(48, 628, 220, 180), new(148, 28, 480, 300), "contain", 0, 3, "#FFFFFF99", false),
        new("health", "Здоровье", true, new(12, 0, 164, 244), new(712, 28, 216, 300), "contain", 0, 3, "#FFFFFF99", false),
        new("inventory", "Инвентарь", true, new(570, 0, 898, 112), new(0, 506, 1080, 124), "contain", 0, 0, null, false),
    ];

    public static ShortsProfile Default(string name = "Новая сцена") =>
        new(1, "shorts-profile", name, [], 1920, 1080, 1080, 1920, "#000000", [.. Preset],
            new(true, null, 350, "Segoe UI", 56, "center", "#FFFFFF", "#00000000", "#000000"),
            new(true, true, 380, 64));
}
