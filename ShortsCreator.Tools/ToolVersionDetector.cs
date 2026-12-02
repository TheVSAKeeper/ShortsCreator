using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ShortsCreator.Tools;

internal sealed partial class ToolVersionDetector(RunToolProcess run)
{
    internal const string GigaAmRevisionFile = "gigaam-revision";

    public async Task<string> DetectAsync(
        ToolDescriptor tool, string directory, string executable, CancellationToken token)
    {
        if (tool == WellKnownShortsTools.GigaAm)
        {
            var revision = (await File.ReadAllTextAsync(Path.Combine(directory, GigaAmRevisionFile), token)).Trim();
            if (revision.Length != 40 || !revision.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Запись о версии GigaAM повреждена.");
            }

            await run(executable, directory,
                ["-I", "-c", "import gigaam, requests, torchaudio; assert callable(gigaam.load_model)"], null, token);
            return revision;
        }

        var output = tool == WellKnownShortsTools.Vlc
            ? FileVersionInfo.GetVersionInfo(executable).FileVersion ?? ""
            : await run(executable, directory, [tool == WellKnownShortsTools.FFmpeg ? "-version" : "--version"], null, token);

        if (tool == WellKnownShortsTools.FFmpeg)
        {
            string firstLine = output.Split('\n', 2)[0];
            var ffmpeg = FFmpegVersion().Match(firstLine);
            if (ffmpeg.Success)
            {
                string version = ffmpeg.Groups[1].Value;
                var numbered = NumberedVersion().Match(version.TrimStart('n'));
                return numbered.Success && numbered.Index == 0 ? numbered.Value : version;
            }
            output = firstLine;
        }

        var match = NumberedVersion().Match(output);
        return match.Success ? match.Value : throw new InvalidDataException("Не удалось определить версию инструмента.");
    }

    public static bool IsUpdateAvailable(string? installed, string latest)
    {
        if (Version.TryParse(installed, out var current) && Version.TryParse(latest, out var available))
        {
            return Normalize(available) > Normalize(current);
        }

        return !string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase);
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    [GeneratedRegex(@"\b\d+\.\d+(?:\.\d+){0,2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedVersion();

    [GeneratedRegex(@"^(?:ffmpeg|ffprobe) version (\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex FFmpegVersion();
}
