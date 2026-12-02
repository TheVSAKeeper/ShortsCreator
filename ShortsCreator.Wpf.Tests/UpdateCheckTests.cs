using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using KeepShell.Testing;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class UpdateCheckTests
{
    [Test]
    public async Task CancellingUpdateDownloadKeepsVersionAvailableForRetry()
    {
        var options = StudioUpdates.Options();
        var environment = new UpdateEnvironment(UpdateKind.SingleFile, true, new Version(0, 1, 0),
            10, Path.Combine(AppContext.BaseDirectory, "ShortsCreator.Wpf.exe"), "x64");
        var settings = new SettingsStoreUpdateSettings(new MemorySettings(), options, new UpdateSettingsKeys());
        var installer = new CancellableInstaller();
        var source = new FakeReleaseSource("ShortsCreator-v0.2.0-win-x64-portable.exe");
        var coordinator = new UpdateCoordinator(new UpdateChecker(source, environment, options.Check),
            installer, settings, environment);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Assert.That(await coordinator.CheckAsync(manual: true, limit.Token)).IsTrue();
        var download = coordinator.DownloadAsync(limit.Token);
        await installer.Started.Task.WaitAsync(limit.Token);
        await Assert.That(coordinator.Stage).IsEqualTo(UpdateStage.Downloading);
        await coordinator.CancelPendingDownloadsAsync(limit.Token);
        await Assert.That(await download).IsFalse();
        await Assert.That(coordinator.Stage).IsEqualTo(UpdateStage.Available);
        await Assert.That(coordinator.Pending).IsNull();
    }

    private sealed class CancellableInstaller : IUpdateInstaller
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PendingUpdate> PrepareAsync(UpdateCandidate candidate, IProgress<int>? progress,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        }

        public PendingUpdate? ReadPending() => null;
        public bool DiscardPending(Version version) => false;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ApplyingStagedUpdateChecksIntegrityBeforeReplacingTheFile(bool intact)
    {
        var root = Directory.CreateTempSubdirectory("shorts-update-");
        try
        {
            string current = Path.Combine(root.FullName, "studio.exe");
            string prepared = Path.Combine(root.FullName, "prepared.exe");
            File.WriteAllText(current, "installed");
            File.WriteAllText(prepared, "prepared");
            string hash = intact ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(prepared))) : new('0', 64);
            PendingUpdateStore.Save(root.FullName, new("0.2.0", prepared, current, hash), NullLogger.Instance);
            var relaunch = new RecordingRelauncher();

            bool applied = UpdateApplier.TryApplyPending(root.FullName, current, new(0, 1, 0), relaunch, NullLogger.Instance);

            await Assert.That(applied).IsEqualTo(intact);
            await Assert.That(File.ReadAllText(current)).IsEqualTo(intact ? "prepared" : "installed");
            await Assert.That(relaunch.Argument).IsEqualTo(intact ? UpdateApplier.FinalizeArgument : null);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class RecordingRelauncher : IUpdateRelauncher
    {
        public string? Argument { get; private set; }

        public bool Relaunch(string executablePath, string argument)
        {
            Argument = argument;
            return true;
        }
    }

    [Test]
    [Arguments("ShortsCreator-v0.2.0-win-x64-portable.exe", true, true)]
    [Arguments("ShortsCreator-v0.2.0-win-arm64-portable.exe", true, false)]
    [Arguments("ShortsCreator-v0.2.0-win-x64.exe", false, true)]
    [Arguments("Other-v0.2.0-win-x64-portable.exe", true, false)]
    public async Task CheckSelectsOnlyMatchingReleaseAsset(string asset, bool selfContained, bool matches)
    {
        var options = StudioUpdates.Options();
        var environment = new UpdateEnvironment(UpdateKind.SingleFile, selfContained, new Version(0, 1, 0),
            10, Path.Combine(AppContext.BaseDirectory, "ShortsCreator.Wpf.exe"), "x64");
        var source = new FakeReleaseSource(asset);
        var candidate = await new UpdateChecker(source, environment, options.Check).CheckAsync(null, CancellationToken.None);
        await Assert.That(candidate is not null).IsEqualTo(matches);
        if (matches)
        {
            await Assert.That(candidate!.Variant.AssetName).IsEqualTo(asset);
            await Assert.That(candidate.Variant.Sha256).IsEqualTo(FakeReleaseSource.Hash);
        }
    }

    private sealed class FakeReleaseSource(string asset) : IReleaseSource
    {
        public static readonly string Hash = new('a', 64);
        private const string BaseUrl = "https://github.com/TheVSAKeeper/ShortsCreator/releases/download/v0.2.0/";
        private readonly ReleaseInfo _release = new("v0.2.0", BaseUrl, "Улучшения редактора", false, false,
            [new(asset, BaseUrl + asset, 10), new("SHA256SUMS.txt", BaseUrl + "SHA256SUMS.txt", 100)]);

        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken) => Task.FromResult<ReleaseInfo?>(_release);
        public Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReleaseInfo>>([_release]);

        public Task<string?> DownloadTextAsync(string url, CancellationToken cancellationToken) =>
            Task.FromResult<string?>($"{Hash}  {asset}\n");

        public Task DownloadFileAsync(string url, string destinationPath, IProgress<int>? progress,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Проверка релиза не загружает приложение.");
    }
}
