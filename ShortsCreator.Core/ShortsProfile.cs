namespace ShortsCreator.Core;

public sealed record ShortsProfile
{
    internal const int MaximumDimension = 7680;

    public required int SchemaVersion { get; init; }
    public required string Format { get; init; }
    public required string Name { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public required int SourceWidth { get; init; }
    public required int SourceHeight { get; init; }
    public required int OutputWidth { get; init; }
    public required int OutputHeight { get; init; }
    public string BackgroundColor { get; init; } = "#000000";
    public required IReadOnlyList<ShortsLayer> Layers { get; init; }
    public CaptionStyle Caption { get; init; } = new();
    public SubtitleStyle Subtitles { get; init; } = new();

    public void Validate()
    {
        if (SchemaVersion != 1 || Format != "shorts-profile")
            throw new InvalidDataException("Expected shorts-profile schema version 1.");
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100)
            throw new InvalidDataException("Profile name must contain 1 to 100 characters.");
        CheckDimensions(SourceWidth, SourceHeight);
        CheckDimensions(OutputWidth, OutputHeight);
        ProfileColor.Parse(BackgroundColor);
        if (Categories is null || Categories.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Invalid profile categories.");
        if (Layers is null || Layers.Count is < 1 or > 16)
            throw new InvalidDataException("Expected 1 to 16 layers.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in Layers)
        {
            if (layer is null || string.IsNullOrWhiteSpace(layer.Id) || !ids.Add(layer.Id)
                || string.IsNullOrWhiteSpace(layer.Name)
                || !layer.Crop.Fits(SourceWidth, SourceHeight)
                || !layer.Layout.Fits(OutputWidth, OutputHeight)
                || layer.Fit is not ("contain" or "cover")
                || layer.CornerRadius < 0 || layer.BorderWidth < 0)
                throw new InvalidDataException("Invalid profile layer.");
            if (layer.BorderColor is not null || layer.BorderWidth > 0)
                ProfileColor.Parse(layer.BorderColor);
        }

        if (Caption is null || string.IsNullOrWhiteSpace(Caption.FontName)
            || Caption.FontName.Any(c => c == ',' || char.IsControl(c))
            || Caption.PixelSize < 1
            || Caption.Alignment is not ("left" or "center" or "right")
            || (Caption.X is int x && (x < 0 || x >= OutputWidth))
            || (Caption.Y is int y && (y < 0 || y >= OutputHeight)))
            throw new InvalidDataException("Invalid caption style.");
        ProfileColor.Parse(Caption.TextColor);
        ProfileColor.Parse(Caption.BackgroundColor);
        if (Caption.OutlineColor is not null)
            ProfileColor.Parse(Caption.OutlineColor);
        if (Subtitles is null || Subtitles.FontSize < 1 || Subtitles.MarginV < 0)
            throw new InvalidDataException("Invalid subtitle style.");
    }

    internal static void CheckDimensions(int width, int height)
    {
        if (width is < 2 or > MaximumDimension || height is < 2 or > MaximumDimension)
            throw new InvalidDataException($"Video dimensions must be between 2 and {MaximumDimension}.");
    }
}

public readonly record struct VideoRect(int X, int Y, int Width, int Height)
{
    public bool Fits(int width, int height) =>
        X >= 0 && Y >= 0 && Width >= 2 && Height >= 2
        && Width <= width && Height <= height && X <= width - Width && Y <= height - Height;

    public VideoRect Scale(int sourceWidth, int sourceHeight, int actualWidth, int actualHeight)
    {
        ShortsProfile.CheckDimensions(actualWidth, actualHeight);
        if (!Fits(sourceWidth, sourceHeight))
            throw new InvalidDataException("Crop lies outside the source frame.");
        var x = Math.Clamp(ScaleEdge(X, sourceWidth, actualWidth), 0, actualWidth - 2);
        var y = Math.Clamp(ScaleEdge(Y, sourceHeight, actualHeight), 0, actualHeight - 2);
        var right = Math.Clamp(ScaleEdge(X + Width, sourceWidth, actualWidth), x + 2, actualWidth);
        var bottom = Math.Clamp(ScaleEdge(Y + Height, sourceHeight, actualHeight), y + 2, actualHeight);
        return new(x, y, right - x, bottom - y);
    }

    private static int ScaleEdge(int edge, int from, int to) => (int)Math.Round(edge * (double)to / from);
}

public sealed record ShortsLayer
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Visible { get; init; } = true;
    public required VideoRect Crop { get; init; }
    public required VideoRect Layout { get; init; }
    public string Fit { get; init; } = "contain";
    public int CornerRadius { get; init; }
    public int BorderWidth { get; init; }
    public string? BorderColor { get; init; }
    public bool Vignette { get; init; }
}

public sealed record CaptionStyle
{
    public bool Visible { get; init; } = true;
    public int? X { get; init; }
    public int? Y { get; init; }
    public string FontName { get; init; } = "Segoe UI";
    public int PixelSize { get; init; } = 56;
    public string Alignment { get; init; } = "center";
    public string TextColor { get; init; } = "#FFFFFF";
    public string BackgroundColor { get; init; } = "#00000000";
    public string? OutlineColor { get; init; } = "#000000";
}

public sealed record SubtitleStyle
{
    public bool Enabled { get; init; } = true;
    public bool EmojiEnabled { get; init; } = true;
    public int MarginV { get; init; } = 380;
    public int FontSize { get; init; } = 64;
}

internal readonly record struct ProfileColor(byte R, byte G, byte B, byte A)
{
    public static ProfileColor Parse(string? color)
    {
        if (color is null || color.Length is not (7 or 9) || color[0] != '#'
            || !uint.TryParse(color.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var hex))
            throw new InvalidDataException("Expected a #RRGGBB or #RRGGBBAA color.");

        if (color.Length == 7)
            hex = (hex << 8) | 255;
        return new((byte)(hex >> 24), (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
    }

    public string Ffmpeg => $"0x{R:X2}{G:X2}{B:X2}{A:X2}";
    public string Ass => $"&H{255 - A:X2}{B:X2}{G:X2}{R:X2}";
}
