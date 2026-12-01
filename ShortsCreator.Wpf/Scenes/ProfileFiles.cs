using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShortsCreator.Wpf.Scenes;

internal static class ProfileFiles
{
    internal static readonly string LegacyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortsStudio", "scenes.json");

    private static readonly JsonSerializerOptions ProfileJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed record LegacyScene(string Name, int SourceWidth, int SourceHeight,
        SceneBox[] Crops, SceneBox[] Layout, int HiddenLayers = 0, int? CaptionX = null, int? CaptionY = null);

    public static ShortsProfile Read(string path) => ReadProfile(File.ReadAllText(path));

    internal static ShortsProfile ReadProfile(string json) =>
        Validate(JsonSerializer.Deserialize<ShortsProfile>(json, ProfileJson));

    public static ShortsProfile[] ReadLegacy(string path) => ReadLegacyJson(File.ReadAllText(path));

    internal static ShortsProfile[] ReadLegacyJson(string json)
    {
        var scenes = JsonSerializer.Deserialize<LegacyScene[]>(json)
            ?? throw new InvalidDataException("Ожидается список сцен WinForms.");
        var names = scenes.Where(scene => scene?.Name is { Length: <= 100 })
            .Select(scene => scene.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return scenes.Select(scene =>
        {
            var profile = ShortsProfile.Default(ImportName(scene?.Name, names));
            if (scene is null || scene.Crops?.Length != profile.Layers.Length || scene.Layout?.Length != profile.Layers.Length)
                throw new InvalidDataException("В сцене WinForms должны быть четыре области обрезки и четыре рамки.");
            return Validate(profile with
            {
                SourceWidth = scene.SourceWidth,
                SourceHeight = scene.SourceHeight,
                Layers = profile.Layers.Select((layer, index) => layer with
                {
                    Crop = scene.Crops[index],
                    Layout = scene.Layout[index],
                    Visible = (scene.HiddenLayers & (1 << index)) == 0,
                }).ToArray(),
                Caption = profile.Caption with
                {
                    Visible = (scene.HiddenLayers & (1 << profile.Layers.Length)) == 0,
                    X = scene.CaptionX,
                    Y = scene.CaptionY ?? profile.Caption.Y,
                },
            });
        }).ToArray();
    }

    private static string ImportName(string? name, HashSet<string> names)
    {
        if (name is null || name.Length <= 100)
            return name ?? "";

        for (int index = 1; ; index++)
        {
            string suffix = " " + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            int length = 100 - suffix.Length;
            if (char.IsHighSurrogate(name[length - 1]))
                length--;
            string shortened = name[..length] + suffix;
            if (names.Add(shortened))
                return shortened;
        }
    }

    public static ShortsProfile Validate(ShortsProfile? profile)
    {
        if (profile is null || profile.SchemaVersion != 1 || profile.Format != "shorts-profile")
            throw new InvalidDataException("Выберите профиль shorts-profile версии 1.");
        if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 100)
            throw new InvalidDataException("Укажите название сцены до 100 символов.");
        if (!ValidDimension(profile.SourceWidth) || !ValidDimension(profile.SourceHeight) ||
            !ValidDimension(profile.OutputWidth) || !ValidDimension(profile.OutputHeight))
            throw new InvalidDataException("Ширина и высота кадра должны быть от 2 до 7680 пикселей.");
        if (!ValidColor(profile.BackgroundColor) || profile.Categories is null || profile.Categories.Any(category => category is null))
            throw new InvalidDataException("Проверьте цвет фона и список категорий.");
        if (profile.Layers is not { Length: >= 1 and <= 16 })
            throw new InvalidDataException("В профиле должно быть от 1 до 16 слоёв.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in profile.Layers)
        {
            if (layer is null || string.IsNullOrWhiteSpace(layer.Id) || !ids.Add(layer.Id) || string.IsNullOrWhiteSpace(layer.Name)
                || layer.Crop?.Fits(profile.SourceWidth, profile.SourceHeight) != true
                || layer.Layout?.Fits(profile.OutputWidth, profile.OutputHeight) != true || layer.Fit is not ("contain" or "cover")
                || layer.CornerRadius < 0 || layer.BorderWidth < 0 || !OptionalColor(layer.BorderColor))
                throw new InvalidDataException("Проверьте имя и границы слоя, масштаб, рамку и скругление.");
        }
        var caption = profile.Caption;
        if (caption is null || string.IsNullOrWhiteSpace(caption.FontName) || caption.PixelSize <= 0 ||
            caption.Alignment is not ("left" or "center" or "right") || !ValidColor(caption.TextColor) ||
            !ValidColor(caption.BackgroundColor) || !OptionalColor(caption.OutlineColor))
            throw new InvalidDataException("Проверьте шрифт, размер, выравнивание и цвета подписи.");
        if (profile.Subtitles is null || profile.Subtitles.MarginV < 0 || profile.Subtitles.FontSize <= 0)
            throw new InvalidDataException("Проверьте отступ и размер субтитров.");
        return profile;
    }

    public static void Save(string path, ShortsProfile profile, bool overwrite = true)
    {
        string json = JsonSerializer.Serialize(Validate(profile), ProfileJson);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static string LibraryPath(string directory, string name)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())));
        return Path.Combine(directory, key + ".shorts-profile.json");
    }

    private static bool ValidDimension(int value) => value is >= 2 and <= 7680;
    private static bool OptionalColor(string? color) => color is null || ValidColor(color);

    private static bool ValidColor(string? color) =>
        color is { Length: 7 or 9 } && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
}
