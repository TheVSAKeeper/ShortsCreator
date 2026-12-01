using System.Diagnostics;
using System.Text;

namespace ShortsCreator.Core;

public sealed record ToolCommand(string Executable, IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null, string? StandardInput = null,
    IReadOnlyDictionary<string, string>? Environment = null);

public sealed record ToolResult(int ExitCode, string StandardOutput, string StandardError)
{
    public string OutputOrThrow(string tool)
    {
        if (ExitCode != 0)
            throw new InvalidOperationException($"{tool} exited with code {ExitCode}. {StandardError.Trim()}");
        return StandardOutput;
    }
}

public interface IToolProcess
{
    Task<ToolResult> RunAsync(ToolCommand command, CancellationToken cancellationToken);
}

public sealed class ToolProcess : IToolProcess
{
    public async Task<ToolResult> RunAsync(ToolCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new()
            {
                FileName = command.Executable, UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = command.WorkingDirectory ?? "",
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            }
        };
        if (command.Environment is not null)
            foreach (var (name, value) in command.Environment)
                process.StartInfo.Environment[name] = value;
        if (OperatingSystem.IsWindows() && Path.GetExtension(command.Executable).ToLowerInvariant() is ".cmd" or ".bat")
            ConfigureBatch(process.StartInfo, command);
        else
            foreach (var argument in command.Arguments)
                process.StartInfo.ArgumentList.Add(argument);

        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using (var stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
            {
                if (command.StandardInput is not null)
                    await stdin.WriteAsync(command.StandardInput.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            throw;
        }
    }

    private static void ConfigureBatch(ProcessStartInfo startInfo, ToolCommand command)
    {
        var tokens = new List<string>();
        foreach (var value in new[] { command.Executable }.Concat(command.Arguments))
        {
            if (value.Length == 0)
            {
                tokens.Add("\"\"");
                continue;
            }
            if (value.IndexOfAny(['"', '\r', '\n', '\0']) >= 0)
                throw new ArgumentException("Command shim arguments cannot contain quotes or line breaks.");
            string key = $"SHORTS_SHIM_ARG_{tokens.Count}";
            startInfo.Environment[key] = value;
            tokens.Add($"\"%{key}%\"");
        }
        startInfo.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        startInfo.Arguments = $"/d /v:off /s /c \"{string.Join(' ', tokens)}\"";
    }
}

public sealed record FfmpegTools(string Ffmpeg = "ffmpeg", string Ffprobe = "ffprobe");
