using KeepShell.Updates;
using System.IO;
using TUnit.Assertions.Extensions;

namespace ShortsCreator.Wpf.Tests;

public sealed class UpdateCheckTests
{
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
