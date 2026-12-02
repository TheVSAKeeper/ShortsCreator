using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace ShortsCreator.Wpf;

internal sealed record StudioStorageChange(bool UseAppData, bool Copy);

public sealed class StudioStorage
{
    private const string ModeFile = ".storage-mode";
    private const string Portable = "portable";

    internal StudioStorage(string appData, string appDirectory)
    {
        AppDataDirectory = Path.GetFullPath(appData);
        AdjacentDirectory = Path.GetFullPath(Path.Combine(appDirectory, "ShortsCreator-data"));
        var marker = Path.Combine(AdjacentDirectory, ModeFile);
        UseAppData = !File.Exists(marker) || File.ReadAllText(marker).Trim() != Portable;
    }

    public string AppDataDirectory { get; }
    public string AdjacentDirectory { get; }
    public bool UseAppData { get; }
    public string DataDirectory => DirectoryFor(UseAppData);
    public string ScenesDirectory => Path.Combine(DataDirectory, "scenes");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    internal string DirectoryFor(bool useAppData) => useAppData ? AppDataDirectory : AdjacentDirectory;

    internal void Select(bool useAppData, bool copy)
    {
        if (useAppData == UseAppData)
            return;

        string target = DirectoryFor(useAppData);
        string relative = Path.GetRelativePath(DataDirectory, target);
        string reverse = Path.GetRelativePath(target, DataDirectory);
        if (!IsOutside(relative) || !IsOutside(reverse))
            throw new IOException("Каталоги данных должны находиться отдельно друг от друга.");

        EnsureDirectory(target);
        EnsureDirectory(AdjacentDirectory);
        if (copy && Directory.Exists(DataDirectory))
        {
            var files = new List<(string Source, string Target)>();
            PlanCopy(DataDirectory, target, files, isRoot: true);
            foreach (var (source, destination) in files)
            {
                EnsureDirectory(Path.GetDirectoryName(destination)!);
                WriteAtomically(destination, temp => File.Copy(source, temp), overwrite: false);
            }
        }

        WriteAtomically(Path.Combine(AdjacentDirectory, ModeFile),
            temp => File.WriteAllText(temp, useAppData ? "appdata" : Portable), overwrite: true);
    }

    private static bool IsOutside(string relative) => Path.IsPathRooted(relative) ||
        relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static void PlanCopy(string source, string target, List<(string Source, string Target)> files, bool isRoot = false)
    {
        RejectLink(source);
        if (Directory.Exists(target))
            RejectLink(target);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            string name = Path.GetFileName(entry);
            if (isRoot && (name is ModeFile or "mcp-endpoint.json" or "mcp-shots"))
                continue;
            FileAttributes kind = RejectLink(entry);
            string destination = Path.Combine(target, name);
            if ((kind & FileAttributes.Directory) != 0 && !File.Exists(destination))
            {
                PlanCopy(entry, destination, files);
            }
            else if ((kind & FileAttributes.Directory) != 0 || Directory.Exists(destination))
            {
                throw Conflict(destination);
            }
            else if (!File.Exists(destination))
            {
                files.Add((entry, destination));
            }
            else
            {
                RejectLink(destination);
                using var first = File.OpenRead(entry);
                using var second = File.OpenRead(destination);
                if (first.Length != second.Length || !SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second)))
                    throw Conflict(destination);
            }
        }
    }

    private static IOException Conflict(string destination) => new(
        $"По адресу «{destination}» уже есть другие данные. Исходные файлы сохранены.");

    private static void EnsureDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            if (Path.GetDirectoryName(path) is { } parent)
                EnsureDirectory(parent);
            Directory.CreateDirectory(path);
        }
        RejectLink(path);
    }

    private static FileAttributes RejectLink(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Перенос через ссылку «{path}» не поддерживается.");
        return attributes;
    }

    private static void WriteAtomically(string path, Action<string> write, bool overwrite)
    {
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            write(temp);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }

    internal static string ExecutableDirectory(string? processPath, string baseDirectory) =>
        IsDotnetHost(processPath) ? baseDirectory : Path.GetDirectoryName(processPath) ?? baseDirectory;

    internal static ProcessStartInfo? RestartInfo(string? processPath, string assemblyPath)
    {
        if (string.IsNullOrEmpty(processPath))
            return null;
        bool dotnet = IsDotnetHost(processPath);
        var start = new ProcessStartInfo(processPath) { UseShellExecute = false, CreateNoWindow = dotnet };
        if (dotnet)
            start.ArgumentList.Add(assemblyPath);
        return start;
    }

    private static bool IsDotnetHost(string? path) =>
        string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase);
}
