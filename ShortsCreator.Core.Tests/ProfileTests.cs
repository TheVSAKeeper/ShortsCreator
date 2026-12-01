using System.Text;
using System.Text.Json;

namespace ShortsCreator.Core.Tests;

public sealed class ProfileTests
{
    [Test]
    [Arguments(0, 60)]
    [Arguments(20, null)]
    [Arguments(31, 350)]
    public async Task LegacyScenesRoundTrip(int hidden, int? captionY)
    {
        using var temp = new TempDirectory();
        var crops = new[] { new VideoRect(558, 112, 804, 968), new(48, 628, 220, 180),
            new(12, 0, 164, 244), new(570, 0, 898, 112) };
        var layout = new[] { new VideoRect(0, 620, 1080, 1300), new(148, 28, 480, 300),
            new(712, 28, 216, 300), new(0, 506, 1080, 124) };
        var legacy = JsonSerializer.Serialize(new[]
        {
            new { Name = "Сцена 1", SourceWidth = 1920, SourceHeight = 1080, Crops = crops,
                Layout = layout, HiddenLayers = hidden, CaptionX = (int?)41, CaptionY = captionY }
        });
        var profile = LegacySceneMigration.Parse(legacy).Single();
        await Assert.That(profile.Layers.Select(layer => layer.Id).ToArray())
            .IsEquivalentTo(new[] { "game", "camera", "health", "inventory" });
        for (int i = 0; i < crops.Length; i++)
        {
            await Assert.That(profile.Layers[i].Crop).IsEqualTo(crops[i]);
            await Assert.That(profile.Layers[i].Layout).IsEqualTo(layout[i]);
            await Assert.That(profile.Layers[i].Visible).IsEqualTo((hidden & (1 << i)) == 0);
        }
        await Assert.That(profile.Caption.X).IsEqualTo(41);
        await Assert.That(profile.Caption.Y).IsEqualTo(captionY);
        await Assert.That(profile.Caption.Visible).IsEqualTo((hidden & 16) == 0);
        string path = temp.File("scenes.json");
        LegacySceneMigration.Export(path, [profile]);
        var again = LegacySceneMigration.Import(path).Single();
        await Assert.That(JsonSerializer.Serialize(again)).IsEqualTo(JsonSerializer.Serialize(profile));
    }

    [Test]
    [Arguments(1280, 720, 372, 75, 536, 645)]
    [Arguments(2, 2, 0, 0, 2, 2)]
    [Arguments(1920, 1080, 558, 112, 804, 968)]
    public async Task CropScalesByEdges(int actualW, int actualH, int x, int y, int width, int height)
    {
        var crop = Fixtures.Layer("game").Crop.Scale(1920, 1080, actualW, actualH);
        await Assert.That(crop).IsEqualTo(new VideoRect(x, y, width, height));
    }

    [Test]
    [Arguments("version")]
    [Arguments("format")]
    [Arguments("bounds")]
    [Arguments("layout")]
    [Arguments("color")]
    [Arguments("layers")]
    [Arguments("font")]
    public async Task InvalidProfilePreservesExistingFile(string error)
    {
        using var temp = new TempDirectory();
        string path = temp.File("profile.json");
        var profile = Fixtures.Profile();
        ShortsProfileStore.Save(path, profile);
        var before = File.ReadAllBytes(path);
        var invalid = error switch
        {
            "version" => profile with { SchemaVersion = 2 },
            "format" => profile with { Format = "other" },
            "bounds" => profile with { SourceWidth = 7681 },
            "layout" => profile with { Layers = [Fixtures.Layer("layer") with { Layout = new(int.MaxValue, 0, 3, 3) }] },
            "color" => profile with { BackgroundColor = "#FFFFFF;null" },
            "layers" => profile with { Layers = [] },
            "font" => profile with { Caption = new() { FontName = "Arial\n[Events]" } },
            _ => throw new ArgumentOutOfRangeException(nameof(error))
        };
        await Assert.That(() => ShortsProfileStore.Save(path, invalid)).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllBytes(path)).IsEquivalentTo(before);
        await Assert.That(Directory.GetFiles(temp.Path).Length).IsEqualTo(1);
    }

    [Test]
    public async Task StoreUsesCamelCaseAndUtf8AndReplacesAtomically()
    {
        using var temp = new TempDirectory();
        string path = temp.File("new/profile.shorts-profile.json");
        var profile = Fixtures.Profile() with { Categories = ["Игры"], BackgroundColor = "#001122CC" };
        ShortsProfileStore.Save(path, profile);
        ShortsProfileStore.Save(path, profile with { Name = "Новая сцена" });
        var data = File.ReadAllBytes(path);
        await Assert.That(data[0]).IsEqualTo((byte)'{');
        var json = Encoding.UTF8.GetString(data);
        await Assert.That(json).Contains("\"schemaVersion\": 1");
        await Assert.That(json).Contains("\"fit\": \"contain\"");
        var saved = ShortsProfileStore.Load(path);
        await Assert.That(saved.Name).IsEqualTo("Новая сцена");
        await Assert.That(saved.Categories.Single()).IsEqualTo("Игры");
        await Assert.That(saved.BackgroundColor).IsEqualTo("#001122CC");
    }
}
