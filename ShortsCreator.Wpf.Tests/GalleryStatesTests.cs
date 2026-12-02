using System.Diagnostics;
using System.IO;
using System.Text.Json;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class GalleryStatesTests
{
    [Test]
    public async Task MainShellRendersBothEditorStatesAndNavigationInThreeThemes()
    {
        await CaptureAsync(["--themes", "dark,light,tarkov", "--size", "1280x800"], 39);
    }

    [Test]
    public async Task XamlResolvesPreviewAtLargeFontScale()
    {
        await CaptureAsync(["--pages", "editor", "--themes", "dark", "--size", "880x800",
            "--font-scale", "1.5", "--element", "Preview"], 1);
    }

    private static async Task CaptureAsync(string[] arguments, int expectedFrames)
    {
        var directory = Directory.CreateTempSubdirectory("shorts-visual-");
        try
        {
            string executable = Path.Combine(AppContext.BaseDirectory, "ShortsCreator.Wpf.exe");
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            info.ArgumentList.Add("--gallery");
            info.ArgumentList.Add(directory.FullName);
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);

            using var process = Process.Start(info) ?? throw new InvalidOperationException("Галерея не запустилась.");
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Assert.That(process.ExitCode).IsEqualTo(0).Because(await error + await output +
                string.Join(Environment.NewLine, Directory.EnumerateFiles(directory.FullName, "binding-errors.json")
                    .Select(File.ReadAllText)));
            using var errors = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "binding-errors.json")));
            await Assert.That(errors.RootElement.GetProperty("count").GetInt32()).IsEqualTo(0);
            using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "index.json")));
            var frames = index.RootElement.GetProperty("frames").EnumerateArray().ToArray();
            await Assert.That(frames.Length).IsEqualTo(expectedFrames);
            foreach (var frame in frames)
            {
                var png = File.ReadAllBytes(Path.Combine(directory.FullName, frame.GetProperty("file").GetString()!));
                await Assert.That(png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })).IsTrue();
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
