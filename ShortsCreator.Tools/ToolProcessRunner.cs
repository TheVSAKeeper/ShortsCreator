using System.Diagnostics;

namespace ShortsCreator.Tools;

internal delegate Task<string> RunToolProcess(
    string executable, string directory, IReadOnlyList<string> arguments,
    IReadOnlyDictionary<string, string>? environment, CancellationToken token);

internal static class ToolProcessRunner
{
    public static async Task<string> RunAsync(
        string executable, string directory, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach (var key in startInfo.Environment.Keys.Where(key =>
                key.StartsWith("UV_", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                startInfo.Environment.Remove(key);
            }

            foreach (var (key, value) in environment)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = Process.Start(startInfo)
            ?? throw new IOException("Не удалось запустить инструмент.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidDataException(
                $"Команда {Path.GetFileName(executable)} завершилась с ошибкой. {stderr.Result.Trim()}");
        }

        return (string.IsNullOrWhiteSpace(stdout.Result) ? stderr.Result : stdout.Result).Trim();
    }
}
