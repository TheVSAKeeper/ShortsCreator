using System.IO.Compression;

namespace ShortsCreator.Tools;

internal sealed class ToolInstaller(ToolReleaseSource releases, ToolVersionDetector versions, RunToolProcess run)
{
    public async Task InstallAsync(
        ToolDescriptor tool, ToolRelease release, string destination, string? uvPath,
        IProgress<ToolProgress>? progress, CancellationToken token)
    {
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        using var installationLock = File.Open(destination + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None);
        var previous = PreviousDirectory(destination);
        if (!Directory.Exists(destination) && Directory.Exists(previous))
        {
            Directory.Move(previous, destination);
        }

        var stagePath = Path.Combine(parent, $".{tool.Id}-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(stagePath);
            var payload = Path.Combine(stagePath, "payload");
            if (tool == WellKnownShortsTools.GigaAm)
            {
                await PrepareGigaAmAsync(uvPath!, release, stagePath, payload, progress, token);
            }
            else
            {
                var archive = Path.Combine(stagePath, "package.zip");
                await releases.DownloadZipAsync(tool, release, archive, progress, token);
                progress?.Report(new(tool, ToolPhase.Preparing));
                await ExtractZipAsync(archive, payload, token);
            }

            progress?.Report(new(tool, ToolPhase.Verifying));
            var (executable, _) = FindExecutables(tool, payload);
            var installed = await versions.DetectAsync(tool, payload, executable, token);
            if (ToolVersionDetector.IsUpdateAvailable(installed, release.Version)
                || ToolVersionDetector.IsUpdateAvailable(release.Version, installed))
            {
                throw new InvalidDataException("Версия подготовленного инструмента не совпала с версией выпуска.");
            }

            progress?.Report(new(tool, ToolPhase.Activating));
            token.ThrowIfCancellationRequested();
            Activate(payload, destination, previous);
        }
        finally
        {
            TryDelete(stagePath);
        }
    }

    public static string PreviousDirectory(string destination) => destination + ".previous";

    public static (string Executable, string? Companion) FindExecutables(ToolDescriptor tool, string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new InvalidDataException($"Не найден каталог установки {tool.DisplayName}.");
        }

        string? executable;
        if (tool == WellKnownShortsTools.GigaAm)
        {
            executable = FindPython(Path.Combine(directory, "python"));
            return (executable, null);
        }

        var fileName = tool.Id + ".exe";
        var executablePaths = tool == WellKnownShortsTools.FFmpeg ? new[] { fileName, Path.Combine("bin", fileName) } : [fileName];
        executable = new[] { directory }.Concat(Directory.EnumerateDirectories(directory))
            .SelectMany(candidate => executablePaths.Select(path => Path.Combine(candidate, path)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SingleOrDefault(File.Exists);
        if (executable is null)
        {
            throw new InvalidDataException($"Не найден файл {fileName}.");
        }

        var bin = Path.GetDirectoryName(executable)!;
        if (tool == WellKnownShortsTools.Vlc
            && (!File.Exists(Path.Combine(bin, "libvlc.dll"))
                || !File.Exists(Path.Combine(bin, "libvlccore.dll"))
                || !Directory.Exists(Path.Combine(bin, "plugins"))))
        {
            throw new InvalidDataException("Не найдены библиотеки или каталог плагинов VLC.");
        }

        var companion = tool == WellKnownShortsTools.FFmpeg ? Path.Combine(bin, "ffprobe.exe") : null;
        if (companion is not null && !File.Exists(companion))
        {
            throw new InvalidDataException("Не найден файл ffprobe.exe.");
        }

        return (executable, companion);
    }

    private async Task PrepareGigaAmAsync(
        string uvPath, ToolRelease release, string stage, string payload,
        IProgress<ToolProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(payload);
        var pythonRoot = Path.Combine(payload, "python");
        var environment = new Dictionary<string, string>
        {
            ["UV_CACHE_DIR"] = Path.Combine(stage, "uv-cache"),
            ["UV_PYTHON_INSTALL_DIR"] = pythonRoot,
            ["UV_PYTHON_NO_REGISTRY"] = "1",
        };
        progress?.Report(new(WellKnownShortsTools.GigaAm, ToolPhase.PreparingPython));
        await run(uvPath, payload, ["--no-config", "python", "install", "--no-bin", "3.12"], environment, token);
        var python = FindPython(pythonRoot);
        var sitePackages = Path.Combine(Path.GetDirectoryName(python)!, "Lib", "site-packages");
        progress?.Report(new(WellKnownShortsTools.GigaAm, ToolPhase.InstallingPackages));
        await run(uvPath, payload,
            ["--no-config", "pip", "install", "--python", python, "--target", sitePackages,
                $"gigaam[torch] @ {release.DownloadUri}", "requests"], environment, token);
        await File.WriteAllTextAsync(Path.Combine(payload, ToolVersionDetector.GigaAmRevisionFile), release.Version, token);
    }

    private static string FindPython(string root)
    {
        if (Directory.Exists(root))
        {
            var python = Directory.EnumerateDirectories(root, "cpython-3.12.*")
                .Select(directory => Path.Combine(directory, "python.exe"))
                .SingleOrDefault(File.Exists);
            if (python is not null)
            {
                return python;
            }
        }

        throw new InvalidDataException("Не найден портативный Python 3.12.");
    }

    private static async Task ExtractZipAsync(string archivePath, string destination, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var kind = (entry.ExternalAttributes >> 16) & 0xF000;
            var path = entry.FullName.Replace('\\', '/').TrimEnd('/');
            if (kind is not (0 or 0x4000 or 0x8000)
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
                || path.Split('/').Any(InvalidWindowsSegment))
            {
                throw new InvalidDataException("ZIP содержит небезопасный путь или ссылку.");
            }
        }

        await archive.ExtractToDirectoryAsync(destination, overwriteFiles: false, token);
    }

    private static bool InvalidWindowsSegment(string segment)
    {
        if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ')
            || segment.Any(character => character < ' ' || ":<>|\"?*".Contains(character)))
        {
            return true;
        }

        var device = segment.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT"))
                && "123456789¹²³".Contains(device[3]));
    }

    private static void Activate(string payload, string destination, string previous)
    {
        if (Directory.Exists(previous))
        {
            Directory.Delete(previous, recursive: true);
        }

        if (Directory.Exists(destination))
        {
            Directory.Move(destination, previous);
        }

        try
        {
            Directory.Move(payload, destination);
        }
        catch
        {
            if (Directory.Exists(previous))
            {
                Directory.Move(previous, destination);
            }

            throw;
        }

        TryDelete(previous);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
