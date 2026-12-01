using System.Text.Json;

namespace ShortsCreator.Core;

public static class LegacySceneMigration
{
    private static readonly (string Id, string Name)[] Preset =
        [("game", "Игра"), ("camera", "Камера"), ("health", "Здоровье"), ("inventory", "Инвентарь")];
    private static readonly int CaptionHidden = 1 << Preset.Length;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortsStudio", "scenes.json");

    public static IReadOnlyList<ShortsProfile> Import(string path) => Parse(File.ReadAllText(path));

    public static IReadOnlyList<ShortsProfile> Parse(string json)
    {
        var scenes = JsonSerializer.Deserialize<LegacyScene[]>(json)
            ?? throw new InvalidDataException("Missing legacy scenes.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ShortsProfile>(scenes.Length);
        foreach (var scene in scenes)
        {
            if (scene is null || scene.Crops?.Length != Preset.Length || scene.Layout?.Length != Preset.Length
                || !names.Add(scene.Name))
                throw new InvalidDataException("Invalid legacy scene.");

            var profile = new ShortsProfile
            {
                SchemaVersion = 1, Format = "shorts-profile", Name = scene.Name,
                SourceWidth = scene.SourceWidth, SourceHeight = scene.SourceHeight,
                OutputWidth = 1080, OutputHeight = 1920,
                Caption = new() { X = scene.CaptionX, Y = scene.CaptionY, Visible = (scene.HiddenLayers & CaptionHidden) == 0 },
                Layers = Preset.Select((preset, i) => new ShortsLayer
                {
                    Id = preset.Id, Name = preset.Name, Crop = scene.Crops[i], Layout = scene.Layout[i],
                    Visible = (scene.HiddenLayers & (1 << i)) == 0,
                    Vignette = i == 0,
                    BorderWidth = i is 1 or 2 ? 3 : 0,
                    BorderColor = i is 1 or 2 ? "#FFFFFF99" : null
                }).ToArray()
            };
            profile.Validate();
            result.Add(profile);
        }
        return result;
    }

    public static void Export(string path, IEnumerable<ShortsProfile> profiles)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scenes = profiles.Select(profile =>
        {
            profile.Validate();
            if (profile.OutputWidth != 1080 || profile.OutputHeight != 1920
                || !profile.Layers.Select(layer => layer.Id).SequenceEqual(Preset.Select(layer => layer.Id))
                || !names.Add(profile.Name))
                throw new InvalidDataException("Legacy scenes require unique names and the original four layers in order.");
            int hidden = profile.Caption.Visible ? 0 : CaptionHidden;
            for (int i = 0; i < Preset.Length; i++)
                if (!profile.Layers[i].Visible)
                    hidden |= 1 << i;
            return new LegacyScene(profile.Name, profile.SourceWidth, profile.SourceHeight,
                profile.Layers.Select(layer => layer.Crop).ToArray(),
                profile.Layers.Select(layer => layer.Layout).ToArray(),
                hidden, profile.Caption.X, profile.Caption.Y);
        }).ToArray();
        ShortsProfileStore.WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(scenes,
            new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed record LegacyScene(string Name, int SourceWidth, int SourceHeight,
        VideoRect[] Crops, VideoRect[] Layout, int HiddenLayers = 0, int? CaptionX = null, int? CaptionY = null);
}
