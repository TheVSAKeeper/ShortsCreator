using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace ShortsCreator.Tools;

public sealed class ToolManager
{
    private static readonly HttpClient SharedHttpClient = new();
    private readonly ToolReleaseSource _releases;
    private readonly ToolVersionDetector _versions;
    private readonly ToolInstaller _installer;
    private readonly SemaphoreSlim _operation = new(1, 1);

    public ToolManager(string applicationDirectory, HttpClient? httpClient = null)
        : this(applicationDirectory, httpClient ?? SharedHttpClient, ToolProcessRunner.RunAsync)
    {
    }

    internal ToolManager(string applicationDirectory, HttpClient httpClient, RunToolProcess run)
    {
        ToolsDirectory = Path.Combine(Path.GetFullPath(applicationDirectory), "tools");
        _releases = new(httpClient);
        _versions = new(run);
        _installer = new(_releases, _versions, run);
    }

    public string ToolsDirectory { get; }

    public (string Executable, string? Companion)? FindInstalled(string toolId)
    {
        var tool = FindTool(toolId);
        string directory = GetInstallationDirectory(tool);
        if (!Directory.Exists(directory))
            return null;
        try { return ToolInstaller.FindExecutables(tool, directory); }
        catch (Exception error) when (IsOperationFailure(error)) { return null; }
    }

    public (string Executable, string? Companion)? FindSystemTool(string toolId)
    {
        var tool = FindTool(toolId);
        if (tool == WellKnownShortsTools.GigaAm)
            return null;

        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => directory.Trim().Trim('"')).Where(Path.IsPathFullyQualified).ToArray();
        if (tool == WellKnownShortsTools.Vlc)
        {
            directories = [.. directories, .. new[]
                { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(folder => Environment.GetFolderPath(folder)).Where(Path.IsPathFullyQualified)
                .Select(directory => Path.Combine(directory, "VideoLAN", "VLC"))];
        }

        var extension = OperatingSystem.IsWindows() ? ".exe" : "";
        var executable = FindOnPath(directories, tool.Id + extension);
        if (executable is null)
            return null;
        if (tool != WellKnownShortsTools.FFmpeg)
            return (executable, null);
        var companion = FindOnPath([Path.GetDirectoryName(executable)!, .. directories], "ffprobe" + extension);
        return companion is null ? null : (executable, companion);
    }

    public async Task<ToolStatus?> InspectSystemToolAsync(ToolStatus managed, CancellationToken token)
    {
        if (managed.Health == ToolHealth.Ready || FindSystemTool(managed.Tool.Id) is not { } found)
            return null;

        var directory = Path.GetDirectoryName(found.Executable)!;
        var status = new ToolStatus(managed.Tool, ToolHealth.Ready, directory, found.Executable, found.Companion);
        try
        {
            string version = await _versions.DetectAsync(managed.Tool, directory, found.Executable, token);
            if (found.Companion is { } companion)
                await _versions.DetectAsync(managed.Tool, Path.GetDirectoryName(companion)!, companion, token);
            return status with { InstalledVersion = version };
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return WithError(status with { Health = ToolHealth.Incomplete }, "Не удалось проверить системную версию", error);
        }
    }

    private static string? FindOnPath(IEnumerable<string> directories, string fileName) =>
        directories.Select(directory => Path.Combine(directory, fileName)).FirstOrDefault(File.Exists);

    public Task<ToolsCatalogState> CheckAsync(CancellationToken cancellationToken = default) =>
        SerializeAsync(token => InspectCatalogAsync(checkReleases: true, token), cancellationToken);

    public Task<ToolsCatalogState> GetDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        SerializeAsync(token => InspectCatalogAsync(checkReleases: false, token), cancellationToken);

    public Task<ToolStatus> InstallAsync(string toolId, IProgress<ToolProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SerializeAsync(token => ApplyAsync(FindTool(toolId), update: false, progress, token), cancellationToken);

    public Task<ToolStatus> UpdateAsync(string toolId, IProgress<ToolProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SerializeAsync(token => ApplyAsync(FindTool(toolId), update: true, progress, token), cancellationToken);

    public ProcessStartInfo CreateGigaAmStartInfo(IEnumerable<string> arguments)
    {
        var (python, _) = ToolInstaller.FindExecutables(WellKnownShortsTools.GigaAm,
            GetInstallationDirectory(WellKnownShortsTools.GigaAm));
        var (ffmpeg, _) = ToolInstaller.FindExecutables(WellKnownShortsTools.FFmpeg,
            GetInstallationDirectory(WellKnownShortsTools.FFmpeg));
        var startInfo = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.TryGetValue("PATH", out var path);
        startInfo.Environment["PATH"] = Path.GetDirectoryName(ffmpeg) + Path.PathSeparator + path;
        ToolProcessRunner.IsolatePython(startInfo);
        return startInfo;
    }

    private async Task<ToolsCatalogState> InspectCatalogAsync(bool checkReleases, CancellationToken token)
    {
        var statuses = await Task.WhenAll(WellKnownShortsTools.All.Select(
            tool => InspectAsync(tool, checkReleases, token)));
        return new(ToolsDirectory, Array.AsReadOnly(statuses));
    }

    private async Task<ToolStatus> InspectAsync(ToolDescriptor tool, bool checkRelease, CancellationToken token)
    {
        var status = await InspectLocalAsync(tool, token);
        if (!checkRelease)
        {
            return status;
        }

        try
        {
            var release = await _releases.GetLatestAsync(tool, token);
            return WithRelease(status, release);
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return WithError(status, "Не удалось проверить обновление", error);
        }
    }

    private async Task<ToolStatus> InspectLocalAsync(ToolDescriptor tool, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = GetInstallationDirectory(tool);
        if (!Directory.Exists(directory))
        {
            return new(tool, ToolHealth.Missing, directory);
        }

        var incomplete = new ToolStatus(tool, ToolHealth.Incomplete, directory);
        try
        {
            var (executable, companion) = ToolInstaller.FindExecutables(tool, directory);
            var version = await _versions.DetectAsync(tool, directory, executable, token);
            return new(tool, ToolHealth.Ready, directory, executable, companion, version);
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return WithError(incomplete, "Установка неполная или повреждена", error);
        }
    }

    private async Task<ToolStatus> ApplyAsync(ToolDescriptor tool, bool update, IProgress<ToolProgress>? progress,
        CancellationToken token)
    {
        var status = await InspectLocalAsync(tool, token);
        try
        {
            if (tool == WellKnownShortsTools.GigaAm)
            {
                await EnsureDependencyAsync(WellKnownShortsTools.FFmpeg, progress, token);
            }

            if (!update && status.Health == ToolHealth.Ready)
            {
                return status;
            }

            progress?.Report(new(tool, ToolPhase.CheckingRelease));
            var release = await _releases.GetLatestAsync(tool, token);
            status = WithRelease(status, release);
            if (status.Health == ToolHealth.Ready && !status.UpdateAvailable)
            {
                return status;
            }

            var uvPath = tool == WellKnownShortsTools.GigaAm
                ? await EnsureDependencyAsync(WellKnownShortsTools.Uv, progress, token)
                : null;
            var destination = Path.Combine(ToolsDirectory, tool.Id);
            await _installer.InstallAsync(tool, release, destination, uvPath, progress, token);
            var (executable, companion) = ToolInstaller.FindExecutables(tool, destination);
            return new(tool, ToolHealth.Ready, destination, executable, companion, release.Version, release.Version);
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            token.ThrowIfCancellationRequested();
            var current = await InspectLocalAsync(tool, token);
            return WithError(current with { LatestVersion = status.LatestVersion, UpdateAvailable = status.UpdateAvailable },
                "Не удалось установить инструмент", error);
        }
    }

    private async Task<string> EnsureDependencyAsync(ToolDescriptor dependency, IProgress<ToolProgress>? progress,
        CancellationToken token)
    {
        var result = await ApplyAsync(dependency, update: false, progress, token);
        return result.ExecutablePath ?? throw new InvalidDataException(
            $"Не удалось подготовить {dependency.DisplayName}. {result.Diagnostic}");
    }

    private string GetInstallationDirectory(ToolDescriptor tool)
    {
        var directory = Path.Combine(ToolsDirectory, tool.Id);
        var previous = ToolInstaller.PreviousDirectory(directory);
        return !Directory.Exists(directory) && Directory.Exists(previous) ? previous : directory;
    }

    private static ToolDescriptor FindTool(string id) =>
        WellKnownShortsTools.All.SingleOrDefault(tool => tool.Id == id)
        ?? throw new ArgumentException($"Неизвестный инструмент {id}.", nameof(id));

    private static ToolStatus WithRelease(ToolStatus status, ToolRelease release) => status with
    {
        LatestVersion = release.Version,
        UpdateAvailable = status.Health == ToolHealth.Ready
            && ToolVersionDetector.IsUpdateAvailable(status.InstalledVersion, release.Version),
    };

    private static ToolStatus WithError(ToolStatus status, string message, Exception error) => status with
    {
        Diagnostic = string.Join(" ", new[] { status.Diagnostic, $"{message}. {error.Message}" }
            .OfType<string>()),
    };

    private static bool IsOperationFailure(Exception error) =>
        error is IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException
            or Win32Exception or JsonException or KeyNotFoundException or InvalidOperationException
            or OperationCanceledException;

    private async Task<T> SerializeAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken token)
    {
        await _operation.WaitAsync(token);
        try
        {
            return await operation(token);
        }
        finally
        {
            _operation.Release();
        }
    }
}
