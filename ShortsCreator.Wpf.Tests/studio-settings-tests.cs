using KeepShell.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using ShortsCreator.Wpf.Scenes;
using System.IO;
using System.Text.Json;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class StudioSettingsTests
{
    [Test]
    [Arguments(24, false)]
    [Arguments(2000, true)]
    public async Task UpdateIntervalsFitTheTimerWithoutChangingTheStoredSchedule(int hours, bool bounded)
    {
        var interval = TimeSpan.FromHours(hours);
        using var timer = new PeriodicTimer(StudioUpdates.TimerPeriod(interval));
        await Assert.That(timer.Period < interval).IsEqualTo(bounded);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StorageChoiceSurvivesRestartAndLeavesOriginalData(bool copy)
    {
        var root = Directory.CreateTempSubdirectory("shorts-storage-");
        try
        {
            string app = Path.Combine(root.FullName, "app");
            string profile = Path.Combine(root.FullName, "profile");
            var storage = new StudioStorage(profile, app);
            Directory.CreateDirectory(storage.ScenesDirectory);
            string scene = Path.Combine(storage.ScenesDirectory, "scene.json");
            File.WriteAllText(scene, "scene");
            File.WriteAllText(Path.Combine(profile, "mcp-endpoint.json"), "session");
            storage.Select(useAppData: false, copy);

            var reopened = new StudioStorage(profile, app);
            await Assert.That(reopened.UseAppData).IsFalse();
            await Assert.That(File.Exists(Path.Combine(reopened.ScenesDirectory, "scene.json"))).IsEqualTo(copy);
            await Assert.That(File.Exists(Path.Combine(reopened.DataDirectory, "mcp-endpoint.json"))).IsFalse();
            await Assert.That(File.ReadAllText(scene)).IsEqualTo("scene");
            reopened.Select(useAppData: true, copy);
            await Assert.That(new StudioStorage(profile, app).UseAppData).IsTrue();
        }
        finally { root.Delete(recursive: true); }
    }

    [Test]
    public async Task AStorageConflictKeepsBothFilesAndTheActiveLocation()
    {
        var root = Directory.CreateTempSubdirectory("shorts-storage-conflict-");
        try
        {
            string app = Path.Combine(root.FullName, "app");
            string profile = Path.Combine(root.FullName, "profile");
            var storage = new StudioStorage(profile, app);
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(storage.AdjacentDirectory);
            string first = Path.Combine(profile, "settings.toml");
            string second = Path.Combine(storage.AdjacentDirectory, "settings.toml");
            File.WriteAllText(first, "[profile]");
            File.WriteAllText(second, "[portable]");
            await Assert.That(() => storage.Select(useAppData: false, copy: true)).Throws<IOException>();
            await Assert.That(File.ReadAllText(first)).IsEqualTo("[profile]");
            await Assert.That(File.ReadAllText(second)).IsEqualTo("[portable]");
            await Assert.That(new StudioStorage(profile, app).UseAppData).IsTrue();
        }
        finally { root.Delete(recursive: true); }
    }

    [Test]
    public async Task StartupAndEditorDefaultsRestoreAndFallBackFromOldValues()
    {
        var root = Directory.CreateTempSubdirectory("shorts-defaults-");
        try
        {
            var store = new MemorySettings();
            var preferences = new StudioPreferences(store) { StartupPage = "neural", DefaultScene = "В эфире" };
            var library = new SceneLibrary(root.FullName);
            library.Save(StudioProfiles.Default("В эфире"), overwrite: false);
            EditorSession Open() => new(library, NullLogger<EditorSession>.Instance, preferences: new StudioPreferences(store));

            await Assert.That(new StudioPreferences(store).StartupPage).IsEqualTo("neural");
            await Assert.That(Open().Profile.Name).IsEqualTo("В эфире");
            preferences.StartupPage = "deleted-page";
            preferences.DefaultScene = "Удалённая сцена";
            await Assert.That(new StudioPreferences(store).StartupPage).IsEqualTo("editor");
            await Assert.That(Open().Profile.Name).IsEqualTo(StudioProfiles.Default().Name);
        }
        finally { root.Delete(recursive: true); }
    }

    [Test]
    [Arguments(0, "mcpServers")]
    [Arguments(3, "mcp")]
    public async Task McpJsonFormatsEncodeTheHeaderAndEndpoint(int format, string section)
    {
        const string endpoint = "http://127.0.0.1:7654/mcp";
        const string token = "temporary-token";
        using var document = JsonDocument.Parse(StudioMcpSettings.FormatConnection(format, endpoint, token));
        var service = document.RootElement.GetProperty(section).GetProperty("shortscreator");
        await Assert.That(service.GetProperty("url").GetString()).IsEqualTo(endpoint);
        await Assert.That(service.GetProperty("headers").GetProperty("Authorization").GetString()).IsEqualTo($"Bearer {token}");
    }
}
