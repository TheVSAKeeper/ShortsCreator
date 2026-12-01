using System.Diagnostics;

namespace ShortsCreator.Tools.Tests;

public sealed class ToolProcessRunnerTests
{
    private static readonly string PowerShell =
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    [Test]
    [Arguments(0)]
    [Arguments(7)]
    public async Task ReadsProcessOutputAndReportsExitFailure(int exitCode)
    {
        var running = RunPowerShell(Environment.SystemDirectory,
            $"[Console]::Out.WriteLine('stdout'); [Console]::Error.WriteLine('stderr'); exit {exitCode}",
            CancellationToken.None);
        if (exitCode == 0)
        {
            await Assert.That(await running).IsEqualTo("stdout");
        }
        else
        {
            var failure = await Assert.That(async () => await running).Throws<InvalidDataException>();
            await Assert.That(failure!.Message).Contains("stderr");
        }
    }

    [Test]
    public async Task CancellingProcessWithOpenOutputPipesStopsIt()
    {
        var directory = Directory.CreateTempSubdirectory("shortscreator-process-tests-");
        var ready = Path.Combine(directory.FullName, "ready.pid");
        using var cancellation = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var running = RunPowerShell(directory.FullName,
            "Set-Content -LiteralPath ready.pid -Value $PID; "
            + "while (-not (Test-Path -LiteralPath release)) { Start-Sleep -Milliseconds 30 }",
            cancellation.Token);
        try
        {
            var pid = 0;
            while (pid == 0)
            {
                if (running.IsCompleted)
                {
                    await running;
                    throw new InvalidOperationException("Проверяемый процесс завершился до сигнала готовности.");
                }

                if (File.Exists(ready))
                {
                    int.TryParse(await File.ReadAllTextAsync(ready, deadline.Token), out pid);
                }

                await Task.Delay(20, deadline.Token);
            }

            using var process = Process.GetProcessById(pid);
            cancellation.Cancel();
            await Assert.That(async () => await running.WaitAsync(TimeSpan.FromSeconds(5)))
                .Throws<OperationCanceledException>();
            await Assert.That(process.HasExited).IsTrue();
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "release"), "");
            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }

    private static Task<string> RunPowerShell(string directory, string command, CancellationToken token) =>
        ToolProcessRunner.RunAsync(PowerShell, directory,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command], null, token);
}
