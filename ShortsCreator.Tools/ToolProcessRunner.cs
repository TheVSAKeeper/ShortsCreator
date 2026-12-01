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
            IsolatePython(startInfo);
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
        var output = Task.WhenAll(stdout, stderr);
        try
        {
            await process.WaitForExitAsync(token);
            await output.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process, token);
            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidDataException(
                $"Команда {Path.GetFileName(executable)} завершилась с ошибкой. {stderr.Result.Trim()}");
        }

        return (string.IsNullOrWhiteSpace(stdout.Result) ? stderr.Result : stdout.Result).Trim();
    }

    private static async Task StopAsync(Process process, CancellationToken token)
    {
        try
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception error) when (error is AggregateException or System.ComponentModel.Win32Exception)
                {
                    process.Kill();
                }
            }

            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!process.HasExited)
            {
                throw new OperationCanceledException("Не удалось остановить дочерний процесс.", error, token);
            }
        }
    }

    public static void IsolatePython(ProcessStartInfo startInfo)
    {
        foreach (var key in startInfo.Environment.Keys.Where(key =>
            key.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            startInfo.Environment.Remove(key);
        }

        startInfo.Environment["PYTHONNOUSERSITE"] = "1";
    }
}
