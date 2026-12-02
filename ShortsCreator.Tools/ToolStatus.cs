namespace ShortsCreator.Tools;

public enum ToolHealth
{
    None = 0,
    Missing = 1,
    Incomplete = 2,
    Ready = 3,
}

public enum ToolPhase
{
    None = 0,
    CheckingRelease = 1,
    Downloading = 2,
    Preparing = 3,
    Verifying = 4,
    Activating = 5,
    VerifyingArchive = 6,
    PreparingPython = 7,
    InstallingPackages = 8,
}

public readonly record struct ToolProgress(ToolDescriptor Tool, ToolPhase Phase, int? DownloadPercent = null);

public sealed record ToolStatus(
    ToolDescriptor Tool,
    ToolHealth Health,
    string InstallationDirectory,
    string? ExecutablePath = null,
    string? CompanionPath = null,
    string? InstalledVersion = null,
    string? LatestVersion = null,
    bool UpdateAvailable = false,
    string? Diagnostic = null)
{
    public bool Succeeded => Diagnostic is null;
}

public sealed record ToolsCatalogState(string ToolsDirectory, IReadOnlyList<ToolStatus> Tools);
