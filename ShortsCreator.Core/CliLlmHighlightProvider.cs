using System.Text;
using System.Text.Json;

namespace ShortsCreator.Core;

public enum HighlightCli
{
    None = 0,
    Codex = 1,
    Claude = 2,
    OpenCode = 3,
    Agy = 4
}

public sealed record HighlightCliInstallation(HighlightCli Kind, string Executable);

public sealed class CliLlmHighlightProvider(HighlightCliInstallation? installation = null,
    IToolProcess? process = null) : ILlmHighlightProvider
{
    private readonly IToolProcess _process = process ?? new ToolProcess();

    public static IReadOnlyList<HighlightCliInstallation> DetectAvailable()
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = [.. path, Path.Combine(local, "agy", "bin"), Path.Combine(roaming, "npm"),
                Path.Combine(user, ".local", "bin"), Path.Combine(local, "Microsoft", "WinGet", "Links")];
        }
        return DetectAvailable(path);
    }

    public static IReadOnlyList<HighlightCliInstallation> DetectAvailable(IEnumerable<string> directories)
    {
        var paths = directories.Select(directory => directory.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified).Distinct().ToArray();
        string[] extensions = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ""] : [""];
        var result = new List<HighlightCliInstallation>();
        foreach (var kind in new[] { HighlightCli.Codex, HighlightCli.Claude, HighlightCli.OpenCode, HighlightCli.Agy })
        {
            var name = kind.ToString().ToLowerInvariant();
            var executable = paths.SelectMany(path => extensions.Select(extension => Path.Combine(path, name + extension)))
                .FirstOrDefault(path => File.Exists(path) && (OperatingSystem.IsWindows()
                    || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0));
            if (executable is not null)
                result.Add(new(kind, executable));
        }
        return result;
    }

    public async Task<IReadOnlyList<HighlightCandidate>> SelectAsync(IReadOnlyList<TranscriptSegment> transcript, int count,
        CancellationToken cancellationToken = default)
    {
        var cli = installation ?? DetectAvailable().FirstOrDefault()
            ?? throw new InvalidOperationException("No supported highlight CLI was found.");
        var prompt = HighlightPrompt.Instructions(count) + "\n\n" + HighlightPrompt.Transcript(transcript);
        var work = Directory.CreateTempSubdirectory("shorts-llm-");
        try
        {
            var command = CreateCommand(cli, work.FullName, prompt);
            var result = await _process.RunAsync(command, cancellationToken).ConfigureAwait(false);
            var text = ParseOutput(cli.Kind, result.OutputOrThrow(cli.Kind.ToString()));
            return HighlightPrompt.Parse(text, transcript.Count, count);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static ToolCommand CreateCommand(HighlightCliInstallation cli, string directory, string prompt)
    {
        var executable = FfmpegShortsRenderer.ToolPath(cli.Executable);
        switch (cli.Kind)
        {
            case HighlightCli.Codex:
                return new(executable, ["exec", "--json", "--skip-git-repo-check", "--sandbox", "read-only",
                    "--ignore-user-config", "--ignore-rules",
                    "-c", "approval_policy='never'", "-c", "features.shell_tool=false",
                    "-c", "features.hooks=false", "-c", "features.multi_agent=false", "-c", "web_search='disabled'",
                    "-c", "project_doc_max_bytes=0", "-"], directory, prompt);
            case HighlightCli.Claude:
                File.WriteAllText(Path.Combine(directory, "mcp.json"), """{"mcpServers":{}}""");
                return new(executable, ["--print", "--output-format", "json", "--permission-mode", "dontAsk",
                    "--tools", "", "--strict-mcp-config", "--mcp-config", "mcp.json",
                    "--disable-slash-commands", "--setting-sources", ""], directory, prompt);
            case HighlightCli.OpenCode:
                var config = Path.Combine(directory, "opencode.json");
                File.WriteAllText(config, """
                    {"permission":{"*":"deny"},"agent":{"shorts":{"mode":"primary","permission":{"*":"deny"}}}}
                    """);
                return new(executable, ["run", "--format", "json", "--pure", "--agent", "shorts"], directory, prompt,
                    new Dictionary<string, string> { ["OPENCODE_CONFIG"] = config, ["OPENCODE_CONFIG_CONTENT"] = "{}" });
            case HighlightCli.Agy:
                File.WriteAllText(Path.Combine(directory, "settings.json"), """
                    {"toolPermission":"strict","permissions":{"allow":[],"ask":[],"deny":["command(*)","read_file(*)","write_file(*)","read_url(*)","execute_url(*)","mcp(*)"]}}
                    """);
                return new(executable, ["--input-format", "stream-json", "--output-format", "stream-json",
                    "--disable-slash-commands", "--settings", "settings.json"], directory,
                    JsonSerializer.Serialize(new { @event = "user", message = new { content = prompt } }) + "\n");
            default:
                throw new ArgumentOutOfRangeException(nameof(cli));
        }
    }

    private static string? ParseOutput(HighlightCli kind, string output)
    {
        if (kind == HighlightCli.Claude)
        {
            using var json = JsonDocument.Parse(output);
            if (json.RootElement.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True)
                throw new InvalidDataException("Claude did not complete highlight selection.");
            return Text(json.RootElement, "result");
        }

        var text = new StringBuilder();
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (!line.TrimStart().StartsWith('{'))
                continue;
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            string? type = Text(root, "type");
            switch (kind)
            {
                case HighlightCli.Codex when type == "item.completed" && root.TryGetProperty("item", out var item)
                    && Text(item, "type") == "agent_message":
                    text.Clear().Append(Text(item, "text"));
                    break;
                case HighlightCli.OpenCode when type == "text" && root.TryGetProperty("part", out var part):
                    text.Append(Text(part, "text"));
                    break;
                case HighlightCli.Agy when Text(root, "event") == "result" || root.TryGetProperty("status", out _):
                    var result = root.TryGetProperty("result", out var nested) && nested.ValueKind == JsonValueKind.Object
                        ? nested : root;
                    if (Text(result, "status") != "SUCCESS")
                        throw new InvalidDataException("Antigravity did not complete highlight selection.");
                    return Text(result, "response");
                case HighlightCli.Codex when type is "error" or "turn.failed":
                case HighlightCli.OpenCode when type == "error":
                    throw new InvalidDataException($"{kind} did not complete highlight selection.");
            }
        }
        return text.Length == 0 ? null : text.ToString();
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
