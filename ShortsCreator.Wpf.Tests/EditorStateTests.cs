using KeepShell.Testing;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using Microsoft.Extensions.Logging.Abstractions;
using ShortsCreator.Wpf.Scenes;
using System.IO;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class EditorStateTests
{
    [Test]
    public async Task DragCommitsOneUndoStepAndPreservesSelectedLayer()
    {
        var editor = new EditorSession(new SceneLibrary(Path.GetTempPath()), NullLogger<EditorSession>.Instance)
        {
            SelectedLayer = 1,
        };
        var originalProfile = editor.Profile;
        var originalLayer = originalProfile.Layers[1];
        var originalNames = editor.LayerNames;
        var moved = originalLayer.Layout with { X = originalLayer.Layout.X + 11 };
        var crop = originalLayer.Crop with { X = originalLayer.Crop.X + 2 };
        editor.PreviewLayer(moved);
        editor.PreviewLayer(moved, crop);
        await Assert.That(ReferenceEquals(editor.LayerNames, originalNames)).IsTrue();
        editor.DragFinished(originalProfile, commit: true);
        await Assert.That(editor.SelectedLayer).IsEqualTo(1);
        await Assert.That(editor.Profile.Layers[1].Layout).IsEqualTo(moved);
        await Assert.That(editor.Profile.Layers[1].Crop).IsEqualTo(crop);
        editor.UndoCommand.Execute(null);
        await Assert.That(editor.Profile.Layers[1]).IsEqualTo(originalLayer);
        editor.RedoCommand.Execute(null);
        await Assert.That(editor.Profile.Layers[1].Crop).IsEqualTo(crop);
    }

    [Test]
    public async Task ConcurrentSaveWithoutOverwriteKeepsExistingScene()
    {
        var directory = Directory.CreateTempSubdirectory("shorts-scenes-");
        try
        {
            var library = new SceneLibrary(directory.FullName);
            var first = ShortsProfile.Default("Монтаж");
            library.Save(first, overwrite: false);
            await Assert.That(() => library.Save(first with { BackgroundColor = "#FFFFFF" }, overwrite: false))
                .Throws<IOException>();
            var saved = library.Read(out int unreadable).Single();
            await Assert.That(saved.BackgroundColor).IsEqualTo(first.BackgroundColor);
            await Assert.That(unreadable).IsEqualTo(0);
            await Assert.That(directory.GetFiles().Length).IsEqualTo(1);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public async Task UpdateConsentAndAutomaticChecksPersistThroughKeepShellSettings()
    {
        var store = new MemorySettings();
        var options = StudioUpdates.Options();
        var keys = new UpdateSettingsKeys();
        var current = new SettingsStoreUpdateSettings(store, options, keys)
        {
            AutomaticCheckEnabled = false,
            ApplyMode = UpdateApplyMode.Automatic,
            AllowFrameworkDependentUpdate = true,
        };
        current.Save();
        var reopened = new SettingsStoreUpdateSettings(store, options, keys);
        await Assert.That(reopened.AutomaticCheckEnabled).IsFalse();
        await Assert.That(reopened.ApplyMode).IsEqualTo(UpdateApplyMode.Automatic);
        await Assert.That(reopened.AllowFrameworkDependentUpdate).IsTrue();
    }
}
