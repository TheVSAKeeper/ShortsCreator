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

    internal static ShortsProfile ReadProfile(string json)
    {
        var profile = JsonSerializer.Deserialize<ShortsProfile>(json, ProfileJson);
        return Validate(profile is { Caption: { } caption, OutputWidth: >= 2, OutputHeight: >= 2 }
            ? profile with
            {
                Caption = caption with { X = Clamp(caption.X, profile.OutputWidth), Y = Clamp(caption.Y, profile.OutputHeight) },
                Categories = profile.Categories?.Where(category => !string.IsNullOrWhiteSpace(category)).ToArray() ?? [],
            }
            : profile);
    }

    private static int? Clamp(int? coordinate, int size) =>
        coordinate is int value ? Math.Clamp(value, 0, size - 1) : null;

    public static ShortsProfile[] ReadLegacy(string path) => ReadLegacyJson(File.ReadAllText(path));

    internal static ShortsProfile[] ReadLegacyJson(string json)
    {
        var scenes = JsonSerializer.Deserialize<LegacyScene[]>(json)
            ?? throw new InvalidDataException("Ожидается список сцен WinForms.");
        var names = scenes.Where(scene => scene?.Name is { Length: <= 100 })
            .Select(scene => scene.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return scenes.Select(scene =>
        {
            var profile = StudioProfiles.Default(ImportName(scene?.Name, names));
            if (scene is null || scene.Crops?.Length != profile.Layers.Count || scene.Layout?.Length != profile.Layers.Count)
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
                    Visible = (scene.HiddenLayers & (1 << profile.Layers.Count)) == 0,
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
        if (profile is null)
            throw new InvalidDataException("Выберите профиль Shorts.");
        try { profile.Validate(); }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("Проверьте название, размеры, границы слоёв и оформление профиля.", exception);
        }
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

}
