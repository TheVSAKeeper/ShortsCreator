using KeepShell.Testing;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using KeepShell.Services.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using ShortsCreator.Tools;
using ShortsCreator.Wpf.Scenes;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class EditorStateTests
{
    [Test]
    public async Task ToolsLocationSetsTheFfmpegPathAndSurvivesReopening()
    {
        var root = Directory.CreateTempSubdirectory("shorts-tools-location-");
        try
        {
            var profile = new ToolManager(Path.Combine(root.FullName, "profile"));
            var portable = new ToolManager(Path.Combine(root.FullName, "app"));
            var settings = new MemorySettings();
            var diagnostics = new StudioDiagnostics(NullLogger<StudioDiagnostics>.Instance);
            ToolsSession Open() => new(profile, portable, settings, diagnostics, new ShellLauncher(), new ClipboardService());

            var tools = Open();
            var profileBin = Path.Combine(profile.ToolsDirectory, "ffmpeg", "bin");
            Directory.CreateDirectory(profileBin);
            foreach (string tool in new[] { "ffmpeg.exe", "ffprobe.exe" })
                File.WriteAllText(Path.Combine(profileBin, tool), "");
            await Assert.That(tools.ResolveFfmpeg().Ffmpeg).IsEqualTo(Path.Combine(profileBin, "ffmpeg.exe"));

            await tools.UsePortableCommand.ExecuteAsync(null);
            await Assert.That(tools.Items.All(row => row.ToolStatus.Health == ToolHealth.Missing && row.SystemTool is null)).IsTrue();
            await Assert.That(tools.ToolsDirectory).IsEqualTo(portable.ToolsDirectory);
            await Assert.That(Open().ResolveFfmpeg().Ffmpeg)
                .IsEqualTo(Path.Combine(portable.ToolsDirectory, "ffmpeg", "bin", "ffmpeg.exe"));

            var portableFfmpeg = Path.Combine(portable.ToolsDirectory, "ffmpeg");
            Directory.CreateDirectory(portableFfmpeg);
            foreach (string tool in new[] { "ffmpeg.exe", "ffprobe.exe" })
                File.WriteAllText(Path.Combine(portableFfmpeg, tool), "");
            await Assert.That(Open().ResolveFfmpeg().Ffprobe).IsEqualTo(Path.Combine(portableFfmpeg, "ffprobe.exe"));
        }
        finally { root.Delete(recursive: true); }
    }

    [Test]
    public async Task DiagnosticBundlePreservesOutcomesAndRedactsChildOutput()
    {
        var diagnostics = new StudioDiagnostics(NullLogger<StudioDiagnostics>.Instance);
        diagnostics.Complete(diagnostics.Start("Проверка"), StudioOutcome.Succeeded, "640 × 360");
        diagnostics.Complete(diagnostics.Start("Экспорт"), StudioOutcome.Cancelled);
        diagnostics.ProcessFailed("ffmpeg.exe", 7,
            "Could not read C:\\Private\\video.mp4\nAuthorization: Bearer private-token");
        diagnostics.Complete(diagnostics.Start("Открытие"), StudioOutcome.Failed, "Неверный формат");
        diagnostics.Complete(diagnostics.Start("Открытие"), StudioOutcome.Succeeded);
        string text = diagnostics.Collect().Single().Text;
        await Assert.That(text.Contains("Проверка – Готово", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("Экспорт – Отменено", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("Открытие – Готово", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("Предыдущий сбой – Открытие · Ошибка", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("ffmpeg · код 7", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("Private", StringComparison.OrdinalIgnoreCase)).IsFalse();
    }

    [Test]
    [Arguments("00:00:02.500", "5,75", 8.0, true, 2.5, 5.75)]
    [Arguments("1", "3.334", 3.3336, true, 1.0, 3.3336)]
    [Arguments("0", "9", 8.0, false, 0.0, 9.0)]
    [Arguments("4", "3", 8.0, false, 4.0, 3.0)]
    public async Task PlaybackAndExportUseTheSameValidatedRange(string from, string to, double duration,
        bool valid, double start, double end)
    {
        var editor = new EditorSession(new SceneLibrary(Path.GetTempPath()), NullLogger<EditorSession>.Instance)
        {
            Duration = duration,
            ClipStart = from,
            ClipEnd = to,
        };
        await Assert.That(editor.TryGetClip(out double actualStart, out double actualEnd)).IsEqualTo(valid);
        await Assert.That(actualStart).IsEqualTo(start);
        await Assert.That(actualEnd).IsEqualTo(end);
    }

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
            var first = StudioProfiles.Default("Монтаж");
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

    [Test]
    [Arguments(10, 100, 56)]
    [Arguments(1080, 1920, 2000)]
    public async Task DrawCaptionClampsPanelWidthForNarrowOrLargeText(int outputWidth, int outputHeight, int pixelSize)
    {
        var baseProfile = StudioProfiles.Default("Подпись");
        var profile = baseProfile with
        {
            OutputWidth = outputWidth,
            OutputHeight = outputHeight,
            Caption = baseProfile.Caption with { Visible = true, PixelSize = pixelSize },
        };
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var visual = new DrawingVisual();
                using var dc = visual.RenderOpen();
                SceneDrawing.DrawCaption(dc, profile, "Широкий текст подписи");
            }
            catch (Exception error)
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
        await Assert.That(failure).IsNull();
    }
}
