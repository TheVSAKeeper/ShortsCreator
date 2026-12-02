using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ShortsCreator.Tools;

namespace ShortsCreator.Tools.Tests;

public sealed class ToolManagerTests
{
    [Test]
    [Arguments("../outside.txt")]
    [Arguments("nested/../outside.txt")]
    [Arguments("C:/outside.txt")]
    [Arguments("bin/extra.txt:stream")]
    [Arguments("bin/NUL.txt")]
    public async Task UnsafeZipDoesNotPublish(string unsafeEntry)
    {
        using var fixture = new Fixture();
        fixture.Archive = Zip("ffmpeg-release/bin/ffmpeg.exe", "ffmpeg-release/bin/ffprobe.exe", unsafeEntry);

        var result = await fixture.Manager.InstallAsync("ffmpeg");

        await Assert.That(result.Health).IsEqualTo(ToolHealth.Missing);
        await Assert.That(result.Diagnostic!).Contains("небезопасный путь");
        await Assert.That(Directory.EnumerateFiles(fixture.Root, "outside.txt", SearchOption.AllDirectories).Any())
            .IsFalse();
    }

    [Test]
    [Arguments("invalid archive")]
    [Arguments("checksum mismatch")]
    [Arguments("missing companion")]
    [Arguments("offline")]
    public async Task FailedUpdateLeavesCompletePreviousInstall(string failure)
    {
        using var fixture = new Fixture();
        var initial = await fixture.Manager.InstallAsync("ffmpeg");
        fixture.Latest = "2.0.0";
        switch (failure)
        {
            case "invalid archive":
                fixture.Archive = [1, 2, 3];
                break;
            case "checksum mismatch":
                fixture.BadChecksum = true;
                break;
            case "missing companion":
                fixture.Archive = Zip("ffmpeg-release/bin/ffmpeg.exe");
                break;
            case "offline":
                fixture.OfflineDownload = true;
                break;
        }

        var result = await fixture.Manager.UpdateAsync("ffmpeg");

        await Assert.That(initial.Succeeded).IsTrue();
        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(result.Health).IsEqualTo(ToolHealth.Ready);
        await Assert.That(result.InstalledVersion).IsEqualTo("1.0.0");
        await Assert.That(File.ReadAllText(result.CompanionPath!)).IsEqualTo("1.0.0");
        await Assert.That(Directory.GetDirectories(fixture.Manager.ToolsDirectory).Length).IsEqualTo(1);
    }

    [Test]
    public async Task RepairsPartialInstallAndThenUpdatesAfterReleaseCheck()
    {
        using var fixture = new Fixture();
        var bin = Path.Combine(fixture.Manager.ToolsDirectory, "ffmpeg", "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "ffmpeg.exe"), "0.9.0");

        var diagnostic = (await fixture.Manager.GetDiagnosticsAsync()).Tools.Single(tool => tool.Tool.Id == "ffmpeg");
        await Assert.That(diagnostic.Health).IsEqualTo(ToolHealth.Incomplete);
        await Assert.That(diagnostic.ExecutablePath).IsNull();
        await Assert.That(fixture.Requests.Count).IsEqualTo(0);

        var repaired = await fixture.Manager.InstallAsync("ffmpeg");
        fixture.Latest = "2.0.0";
        var check = (await fixture.Manager.CheckAsync()).Tools.Single(tool => tool.Tool.Id == "ffmpeg");
        var updated = await fixture.Manager.UpdateAsync("ffmpeg");

        await Assert.That(repaired.Succeeded).IsTrue();
        await Assert.That(check.UpdateAvailable).IsTrue();
        await Assert.That(updated.InstalledVersion).IsEqualTo("2.0.0");
        await Assert.That(File.ReadAllText(updated.CompanionPath!)).IsEqualTo("2.0.0");
        await Assert.That(updated.ExecutablePath).IsEqualTo(repaired.ExecutablePath);
    }

    [Test]
    public async Task CancelledUpdateLeavesOldInstall()
    {
        using var fixture = new Fixture();
        var initial = await fixture.Manager.InstallAsync("ffmpeg");
        fixture.Latest = "2.0.0";
        using var cancellation = new CancellationTokenSource();

        await Assert.That(async () => await fixture.Manager.UpdateAsync("ffmpeg",
            new OnPhase(phase =>
            {
                if (phase.Phase == ToolPhase.Activating)
                {
                    cancellation.Cancel();
                }
            }), cancellation.Token)).Throws<OperationCanceledException>();

        await Assert.That(File.ReadAllText(initial.ExecutablePath!)).IsEqualTo("1.0.0");
        await Assert.That(Directory.GetDirectories(fixture.Manager.ToolsDirectory).Length).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ArchiveProgressUsesContentLengthWhenAvailable(bool knownLength)
    {
        using var fixture = new Fixture { NoContentLength = !knownLength };
        var updates = new List<ToolProgress>();
        var result = await fixture.Manager.InstallAsync("uv", new OnPhase(updates.Add));

        await Assert.That(result.Succeeded).IsTrue();
        await Assert.That(updates.All(update => update.Tool == WellKnownShortsTools.Uv)).IsTrue();
        await Assert.That(updates.Select(update => update.Phase).Distinct().ToArray()).IsEquivalentTo(
            [ToolPhase.CheckingRelease, ToolPhase.Downloading, ToolPhase.VerifyingArchive, ToolPhase.Preparing,
                ToolPhase.Verifying, ToolPhase.Activating]);
        var downloads = updates.Where(update => update.Phase == ToolPhase.Downloading)
            .Select(update => update.DownloadPercent).ToArray();
        await Assert.That(downloads.SequenceEqual(knownLength ? [null, 0, 100] : [null])).IsTrue();
    }

    [Test]
    [Arguments("2024-07-10-git-1a86a7a48d-full_build", "2024-07-10-git-1a86a7a48d-full_build")]
    [Arguments("n8.0.1-full_build", "8.0.1")]
    public async Task FfmpegVersionComesFromItsHeader(string build, string expected)
    {
        var detector = new ToolVersionDetector((_, _, _, _, _) =>
            Task.FromResult($"ffmpeg version {build}\nbuilt with gcc 13.2.0"));
        var version = await detector.DetectAsync(WellKnownShortsTools.FFmpeg, ".", "ffmpeg.exe", CancellationToken.None);
        await Assert.That(version).IsEqualTo(expected);
    }

    [Test]
    public async Task ConcurrentOperationsOnOneManagerDoNotReinstall()
    {
        using var fixture = new Fixture();
        var results = await Task.WhenAll(fixture.Manager.InstallAsync("ffmpeg"),
            fixture.Manager.InstallAsync("ffmpeg"));

        await Assert.That(results.All(result => result.Succeeded)).IsTrue();
        await Assert.That(fixture.Requests.Count(uri => uri.Host == "test.invalid")).IsEqualTo(1);
    }

    [Test]
    public async Task FailedReleaseCheckPreservesLocalStatus()
    {
        using var fixture = new Fixture();
        await fixture.Manager.InstallAsync("ffmpeg");
        fixture.Offline = true;

        var check = await fixture.Manager.CheckAsync();
        var ffmpeg = check.Tools.Single(tool => tool.Tool.Id == "ffmpeg");

        await Assert.That(check.Tools.Count).IsEqualTo(4);
        await Assert.That(ffmpeg.Health).IsEqualTo(ToolHealth.Ready);
        await Assert.That(ffmpeg.LatestVersion).IsNull();
        await Assert.That(ffmpeg.Succeeded).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CancellationWinsOverLateIoOrProcessExitError(bool duringReleaseCheck)
    {
        using var fixture = new Fixture();
        await fixture.Manager.InstallAsync("ffmpeg");
        using var cancellation = new CancellationTokenSource();
        if (duringReleaseCheck)
        {
            fixture.BeforeRequest = () =>
            {
                cancellation.Cancel();
                throw new HttpRequestException("request closed");
            };
        }
        else
        {
            fixture.BeforeProcess = () =>
            {
                cancellation.Cancel();
                throw new System.ComponentModel.Win32Exception(5);
            };
        }

        await Assert.That(async () => await (duringReleaseCheck
                ? fixture.Manager.CheckAsync(cancellation.Token)
                : fixture.Manager.GetDiagnosticsAsync(cancellation.Token)))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task GigaAmUsesManagedPythonAndPortableFfmpeg()
    {
        using var fixture = new Fixture();
        var result = await fixture.Manager.InstallAsync("gigaam-env");
        await Assert.That(result.Succeeded).IsTrue();
        var launch = fixture.Manager.CreateGigaAmStartInfo(["transcribe.py", "path with spaces.wav"]);
        await Assert.That(result.InstalledVersion).IsEqualTo(Fixture.Revision);
        await Assert.That(result.ExecutablePath!).StartsWith(result.InstallationDirectory);
        await Assert.That(launch.FileName).IsEqualTo(result.ExecutablePath);
        await Assert.That(launch.ArgumentList[1]).IsEqualTo("path with spaces.wav");
        await Assert.That(launch.Environment["PYTHONNOUSERSITE"]).IsEqualTo("1");
        await Assert.That(launch.Environment["PATH"]!).StartsWith(
            Path.Combine(fixture.Manager.ToolsDirectory, "ffmpeg", "ffmpeg-release", "bin") + Path.PathSeparator);
        await Assert.That(fixture.Processes.Any(call => call.Arguments.Contains("--no-bin")
            && call.Environment!["UV_PYTHON_NO_REGISTRY"] == "1")).IsTrue();
        await Assert.That(fixture.Processes.Any(call => call.Arguments.Contains("--target")
            && call.Arguments.Any(arg => arg.EndsWith(Fixture.Revision + ".tar.gz")))).IsTrue();
    }

    [Test]
    public async Task GigaAmImportFailureDoesNotPublishPython()
    {
        using var fixture = new Fixture { FailPythonImport = true };
        var result = await fixture.Manager.InstallAsync("gigaam-env");

        await Assert.That(result.Health).IsEqualTo(ToolHealth.Missing);
        await Assert.That(result.ExecutablePath).IsNull();
        await Assert.That(result.Diagnostic!).Contains("gigaam import failed");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GigaAmActionsRepairMissingFfmpegWithoutReinstallingPython(bool update)
    {
        using var fixture = new Fixture();
        var initial = await fixture.Manager.InstallAsync("gigaam-env");
        await Assert.That(initial.Succeeded).IsTrue();
        Directory.Delete(Path.Combine(fixture.Manager.ToolsDirectory, "ffmpeg"), recursive: true);

        var result = await (update ? fixture.Manager.UpdateAsync("gigaam-env") : fixture.Manager.InstallAsync("gigaam-env"));

        await Assert.That(result.Succeeded).IsTrue();
        await Assert.That(result.ExecutablePath).IsEqualTo(initial.ExecutablePath);
        await Assert.That(fixture.Processes.Count(call => call.Arguments.Contains("--no-bin"))).IsEqualTo(1);
        await Assert.That(fixture.Manager.CreateGigaAmStartInfo([]).FileName).IsEqualTo(initial.ExecutablePath);
    }

    [Test]
    [Arguments("3.0.24")]
    [Arguments("3.0.17.4")]
    public async Task VlcReleaseCheckAcceptsWindowsArchiveVersions(string version)
    {
        using var fixture = new Fixture { VlcVersion = version };
        var catalog = await fixture.Manager.CheckAsync();
        var status = catalog.Tools.Single(tool => tool.Tool.Id == "vlc");

        await Assert.That(status.Succeeded).IsTrue();
        await Assert.That(status.LatestVersion).IsEqualTo(version);
        await Assert.That(fixture.Requests.Any(uri =>
            uri.AbsolutePath.EndsWith($"/{version}/win64/vlc-{version}-win64.zip.sha256"))).IsTrue();
    }

    [Test]
    public async Task PythonIsolationRemovesInheritedSettings()
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo();
        startInfo.Environment["PYTHONHOME"] = "foreign-python";
        startInfo.Environment["PYTHONPATH"] = "foreign-packages";
        startInfo.Environment["PYTHONUSERBASE"] = "foreign-site";
        startInfo.Environment["PYTHONSTARTUP"] = "startup.py";

        ToolProcessRunner.IsolatePython(startInfo);

        await Assert.That(startInfo.Environment.Keys.Where(key =>
            key.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)).ToArray())
            .IsEquivalentTo(["PYTHONNOUSERSITE"]);
        await Assert.That(startInfo.Environment["PYTHONNOUSERSITE"]).IsEqualTo("1");
    }

    [Test]
    [Arguments("3.0.24", "3.0.24.0", false)]
    [Arguments("3.0.24", "3.0.23", false)]
    [Arguments("3.0.9", "3.0.10", true)]
    public async Task VersionComparisonDoesNotDowngrade(string installed, string release, bool expected)
    {
        await Assert.That(ToolVersionDetector.IsUpdateAvailable(installed, release)).IsEqualTo(expected);
    }

    private static byte[] Zip(params string[] paths) => CreateZip("1.0.0", paths);

    private static byte[] CreateZip(string version, params string[] paths)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in paths)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(version);
            }
        }

        return stream.ToArray();
    }

    private sealed class OnPhase(Action<ToolProgress> action) : IProgress<ToolProgress>
    {
        public void Report(ToolProgress value) => action(value);
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public const string Revision = "0123456789abcdef0123456789abcdef01234567";
        private readonly HttpClient _client;

        public Fixture()
        {
            _client = new(this, disposeHandler: false);
            Manager = new(Root, _client, RunAsync);
        }

        public string Root { get; } = Directory.CreateTempSubdirectory("shortscreator-tools-tests-").FullName;
        public ToolManager Manager { get; }
        public string Latest { get; set; } = "1.0.0";
        public string VlcVersion { get; set; } = "3.0.24";
        public byte[]? Archive { get; set; }
        public bool BadChecksum { get; set; }
        public bool Offline { get; set; }
        public bool OfflineDownload { get; set; }
        public bool NoContentLength { get; set; }
        public bool FailPythonImport { get; set; }
        public Action? BeforeRequest { get; set; }
        public Action? BeforeProcess { get; set; }
        public System.Collections.Concurrent.ConcurrentQueue<Uri> Requests { get; } = new();
        public List<(IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string>? Environment)> Processes { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            BeforeRequest?.Invoke();
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Requests.Enqueue(uri);
            if (Offline || (OfflineDownload && uri.Host == "test.invalid"))
            {
                throw new HttpRequestException("offline");
            }

            var uv = uri.AbsolutePath.Contains("/uv/", StringComparison.Ordinal);
            var package = uv ? CreateZip(Latest, "uv.exe") :
                Archive ?? CreateZip(Latest, "ffmpeg-release/bin/ffmpeg.exe", "ffmpeg-release/bin/ffprobe.exe");
            var checksum = BadChecksum ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(package));
            HttpContent content = uri.Host switch
            {
                "test.invalid" => new ByteArrayContent(package),
                "downloads.videolan.org" when uri.AbsolutePath.EndsWith(".sha256") => new StringContent(checksum),
                "downloads.videolan.org" => new StringContent($"<a href=\"vlc-{VlcVersion}-win64.zip\">ZIP</a>"),
                _ when uri.AbsolutePath.EndsWith("/commits/main") =>
                    new StringContent(JsonSerializer.Serialize(new { sha = Revision })),
                _ => new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = Latest,
                    assets = new[]
                    {
                        new
                        {
                            name = uv ? "uv-x86_64-pc-windows-msvc.zip" : $"ffmpeg-{Latest}-full_build-shared.zip",
                            browser_download_url = uv ? "https://test.invalid/uv/package.zip" : "https://test.invalid/package.zip",
                            digest = "sha256:" + checksum,
                        },
                    },
                })),
            };
            if (NoContentLength)
                content.Headers.ContentLength = null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }

        private Task<string> RunAsync(string executable, string directory, IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string>? environment, CancellationToken token)
        {
            BeforeProcess?.Invoke();
            token.ThrowIfCancellationRequested();
            Processes.Add((arguments, environment));
            if (arguments.Contains("--no-bin"))
            {
                var installation = Path.Combine(environment!["UV_PYTHON_INSTALL_DIR"], "cpython-3.12.15-windows-x86_64-none");
                Directory.CreateDirectory(installation);
                File.WriteAllText(Path.Combine(installation, "python.exe"), "");
                return Task.FromResult("");
            }

            if (arguments.Contains("--target"))
            {
                return Task.FromResult("");
            }

            if (arguments.Contains("-I") && FailPythonImport)
            {
                throw new InvalidDataException("gigaam import failed");
            }

            return Task.FromResult("version " + File.ReadAllText(executable));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _client.Dispose();
                Directory.Delete(Root, recursive: true);
            }

            base.Dispose(disposing);
        }
    }
}
