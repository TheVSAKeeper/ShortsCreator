using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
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
                StandardInputEncoding = new UTF8Encoding(false),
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
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        var output = Task.WhenAll(stdout.ReadToEndAsync(cancellationToken), stderr.ReadToEndAsync(cancellationToken));
        try
        {
            ExceptionDispatchInfo? inputFailure = null;
            try
            {
                using var stdin = process.StandardInput;
                if (command.StandardInput is not null)
                    await stdin.WriteAsync(command.StandardInput.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (IOException error)
            {
                cancellationToken.ThrowIfCancellationRequested();
                inputFailure = ExceptionDispatchInfo.Capture(error);
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var streams = await output.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode == 0)
                inputFailure?.Throw();
            return new(process.ExitCode, streams[0], streams[1]);
        }
        catch (Exception error)
        {
            try
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    catch (Exception stopError) when (stopError is AggregateException or Win32Exception)
                    {
                        error.Data["ProcessTreeTerminationError"] = stopError;
                        if (!process.HasExited)
                            process.Kill();
                    }
                }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                error.Data["ProcessCleanupError"] = cleanupError;
            }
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
