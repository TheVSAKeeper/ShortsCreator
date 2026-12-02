using ShortsCreator.Wpf.Scenes;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class ProfileTests
{
    [Test]
    public async Task ProfileV1PreservesContractAndPaintOrder()
    {
        string path = Path.GetTempFileName();
        try
        {
            var original = StudioProfiles.Default("Монтаж");
            var layers = original.Layers.ToArray();
            layers[0] = layers[0] with { Fit = "cover", CornerRadius = 12 };
            var profile = original with
            {
                Categories = ["Escape from Tarkov"],
                BackgroundColor = "#102030",
                Caption = StudioProfiles.Default().Caption with { X = 250, OutlineColor = null },
                Subtitles = new() { Enabled = false, EmojiEnabled = false, MarginV = 120, FontSize = 40 },
                Layers = layers,
            };
            ProfileFiles.Save(path, profile);
            var bytes = File.ReadAllBytes(path);
            await Assert.That(bytes[0]).IsEqualTo((byte)'{');
            using var json = JsonDocument.Parse(bytes);
            await Assert.That(json.RootElement.GetProperty("format").GetString()).IsEqualTo("shorts-profile");
            await Assert.That(json.RootElement.GetProperty("schemaVersion").GetInt32()).IsEqualTo(1);
            var read = ProfileFiles.Read(path);
            await Assert.That(read.Name).IsEqualTo(profile.Name);
            await Assert.That(read.Categories.SequenceEqual(profile.Categories)).IsTrue();
            await Assert.That(read.Layers.SequenceEqual(profile.Layers)).IsTrue();
            await Assert.That(read.Caption).IsEqualTo(profile.Caption);
            await Assert.That(read.Subtitles).IsEqualTo(profile.Subtitles);
            await Assert.That(read.BackgroundColor).IsEqualTo(profile.BackgroundColor);
        }
        finally { File.Delete(path); }
    }

    [Test]
    [Arguments(0, 0, 1920, 1080, 854, 480, 0, 0, 854, 480)]
    [Arguments(558, 112, 804, 968, 1280, 720, 372, 75, 536, 645)]
    [Arguments(1918, 1078, 2, 2, 2, 2, 0, 0, 2, 2)]
    public async Task CropRescalesBothEdges(int x, int y, int width, int height, int actualWidth, int actualHeight,
        int expectedX, int expectedY, int expectedWidth, int expectedHeight)
    {
        var crop = new SceneBox(x, y, width, height).Scale(1920, 1080, actualWidth, actualHeight);
        await Assert.That(crop).IsEqualTo(new SceneBox(expectedX, expectedY, expectedWidth, expectedHeight));
    }

    [Test]
    [Arguments("shorts-profile", 2, 1080, "#000000", "contain", 0)]
    [Arguments("scene", 1, 1080, "#000000", "contain", 0)]
    [Arguments("shorts-profile", 1, 7681, "#000000", "contain", 0)]
    [Arguments("shorts-profile", 1, 1080, "black;invalid", "contain", 0)]
    [Arguments("shorts-profile", 1, 1080, "#000000", "fill", 0)]
    [Arguments("shorts-profile", 1, 1080, "#000000", "contain", int.MaxValue)]
    public async Task InvalidProfilesAreRejected(string format, int version, int outputWidth, string color, string fit, int left)
    {
        var profile = StudioProfiles.Default() with
        {
            Format = format,
            SchemaVersion = version,
            OutputWidth = outputWidth,
            BackgroundColor = color,
        };
        var layers = profile.Layers.ToArray();
        layers[0] = layers[0] with { Fit = fit, Layout = layers[0].Layout with { X = left } };
        profile = profile with { Layers = layers };
        await Assert.That(() => ProfileFiles.Validate(profile)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task LegacySceneConvertsGeometryVisibilityAndCaption()
    {
        const string scene = """
            [
              {"Name":"Первая","SourceWidth":640,"SourceHeight":360,
               "Crops":[{"X":15,"Y":20,"Width":41,"Height":52},{"X":15,"Y":20,"Width":41,"Height":52},
                        {"X":15,"Y":20,"Width":41,"Height":52},{"X":15,"Y":20,"Width":41,"Height":52}],
               "Layout":[{"X":0,"Y":620,"Width":1080,"Height":1300},{"X":148,"Y":28,"Width":480,"Height":300},
                         {"X":712,"Y":28,"Width":216,"Height":300},{"X":0,"Y":506,"Width":1080,"Height":124}],
               "HiddenLayers":18,"CaptionX":39,"CaptionY":400}
            ]
            """;
        var profile = ProfileFiles.ReadLegacyJson(scene).Single();
        await Assert.That(profile.SourceWidth).IsEqualTo(640);
        await Assert.That(profile.Layers[1].Visible).IsFalse();
        await Assert.That(profile.Layers[0].Visible).IsTrue();
        await Assert.That(profile.Layers[3].Crop).IsEqualTo(new SceneBox(15, 20, 41, 52));
        await Assert.That(profile.Layers[2].Layout.X).IsEqualTo(712);
        await Assert.That(profile.Caption.Visible).IsFalse();
        await Assert.That(profile.Caption.X).IsEqualTo(39);
        await Assert.That(profile.Caption.Y).IsEqualTo(400);
        await Assert.That(profile.OutputWidth).IsEqualTo(1080);
        await Assert.That(profile.OutputHeight).IsEqualTo(1920);

        var legacy = JsonNode.Parse(scene)!.AsArray();
        var duplicate = legacy[0]!.DeepClone();
        legacy[0]!["Name"] = new string('Д', 110) + "А";
        duplicate["Name"] = new string('Д', 110) + "Б";
        legacy.Add(duplicate);
        var shortened = ProfileFiles.ReadLegacyJson(legacy.ToJsonString());
        await Assert.That(shortened.Select(item => item.Name).Distinct().Count()).IsEqualTo(2);
        await Assert.That(shortened.All(item => item.Name.Length <= 100)).IsTrue();
        await Assert.That(shortened.All(item => item.Layers.SequenceEqual(profile.Layers))).IsTrue();
    }

    [Test]
    [Arguments("01:21:02.500", 4862.5)]
    [Arguments("00:12,500", 12.5)]
    [Arguments("5", 5)]
    public async Task TimelineParsesCommonTimeFormats(string value, double seconds) =>
        await Assert.That(EditorSession.ParseTime(value)).IsEqualTo(seconds);

    [Test]
    public async Task ProfileRequiresExplicitDiscriminators()
    {
        string path = Path.GetTempFileName();
        try
        {
            ProfileFiles.Save(path, StudioProfiles.Default());
            var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            json.Remove("format");
            await Assert.That(() => ProfileFiles.ReadProfile(json.ToJsonString())).Throws<JsonException>();
        }
        finally { File.Delete(path); }
    }
}
