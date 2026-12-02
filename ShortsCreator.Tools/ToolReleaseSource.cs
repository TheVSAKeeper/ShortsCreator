using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShortsCreator.Tools;

internal sealed record ToolRelease(string Version, Uri DownloadUri, string? Sha256 = null);

internal sealed partial class ToolReleaseSource(HttpClient http)
{
    public async Task<ToolRelease> GetLatestAsync(ToolDescriptor tool, CancellationToken token)
    {
        return tool.Id switch
        {
            "ffmpeg" => await GetGitHubZipAsync("GyanD/codexffmpeg",
                tag => $"ffmpeg-{tag}-full_build-shared.zip", token),
            "vlc" => await GetVlcAsync(token),
            "uv" => await GetGitHubZipAsync("astral-sh/uv", _ => "uv-x86_64-pc-windows-msvc.zip", token),
            "gigaam-env" => await GetGigaAmAsync(token),
            _ => throw new ArgumentException("Неизвестный инструмент.", nameof(tool)),
        };
    }

    private async Task<ToolRelease> GetGitHubZipAsync(
        string repository, Func<string, string> assetName, CancellationToken token)
    {
        using var release = await GetGitHubJsonAsync($"{repository}/releases/latest", token);
        var tag = release.RootElement.GetProperty("tag_name").GetString()!;
        foreach (var asset in release.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != assetName(tag))
            {
                continue;
            }

            var uri = ParseHttpsUri(asset.GetProperty("browser_download_url").GetString());
            var digest = asset.GetProperty("digest").GetString();
            if (digest is null || !digest.StartsWith("sha256:", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Поставщик не указал SHA-256 архива.");
            }

            return new(tag.TrimStart('v'), uri, ParseSha256(digest[7..]));
        }

        throw new InvalidDataException($"В выпуске {tag} нет ZIP для Windows x64.");
    }

    private async Task<ToolRelease> GetVlcAsync(CancellationToken token)
    {
        const string latestDirectory = "https://downloads.videolan.org/videolan/vlc/last/win64/";
        var listing = await http.GetStringAsync(latestDirectory, token);
        var match = VlcArchive().Match(listing);
        if (!match.Success)
        {
            throw new InvalidDataException("На сервере VideoLAN нет ZIP для Windows x64.");
        }

        var version = match.Groups[1].Value;
        var uri = new Uri($"https://downloads.videolan.org/videolan/vlc/{version}/win64/{match.Value}");
        var checksum = (await http.GetStringAsync(uri.AbsoluteUri + ".sha256", token)).Trim();
        return new(version, uri, ParseSha256(checksum.Split((char[]?)null, 2)[0]));
    }

    private async Task<ToolRelease> GetGigaAmAsync(CancellationToken token)
    {
        using var commit = await GetGitHubJsonAsync("salute-developers/GigaAM/commits/main", token);
        var sha = commit.RootElement.GetProperty("sha").GetString();
        if (sha is null || sha.Length != 40 || !sha.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("GitHub вернул некорректную ревизию GigaAM.");
        }

        return new(sha, new($"https://github.com/salute-developers/GigaAM/archive/{sha}.tar.gz"));
    }

    private async Task<JsonDocument> GetGitHubJsonAsync(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{path}");
        request.Headers.UserAgent.ParseAdd("ShortsCreator.Tools/1.0");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token);
    }

    public async Task DownloadZipAsync(ToolDescriptor tool, ToolRelease release, string destination,
        IProgress<ToolProgress>? progress, CancellationToken token)
    {
        progress?.Report(new(tool, ToolPhase.Downloading));
        using var response = await http.GetAsync(release.DownloadUri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        long? length = response.Content.Headers.ContentLength;
        await using (var output = File.Create(destination))
        {
            byte[] buffer = new byte[81920];
            long downloaded = 0;
            int? lastPercent = null;
            if (length is > 0)
            {
                lastPercent = 0;
                progress?.Report(new(tool, ToolPhase.Downloading, lastPercent));
            }

            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                downloaded += count;
                if (length is > 0)
                {
                    int percent = (int)Math.Min(100, downloaded * 100.0 / length.Value);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(new(tool, ToolPhase.Downloading, percent));
                    }
                }
            }
        }

        progress?.Report(new(tool, ToolPhase.VerifyingArchive));
        await using var archive = File.OpenRead(destination);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(archive, token));
        if (!string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Контрольная сумма скачанного архива не совпала.");
        }
    }

    private static Uri ParseHttpsUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : throw new InvalidDataException("Некорректный адрес скачивания.");

    private static string ParseSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit)
            ? value
            : throw new InvalidDataException("Некорректная контрольная сумма SHA-256.");

    [GeneratedRegex(@"vlc-(\d+\.\d+\.\d+(?:\.\d+)?)-win64\.zip(?=[""'])", RegexOptions.CultureInvariant)]
    private static partial Regex VlcArchive();
}
