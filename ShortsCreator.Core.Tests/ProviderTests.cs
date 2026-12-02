using System.Net;
using System.Text;
using System.Text.Json;

namespace ShortsCreator.Core.Tests;

public sealed class ProviderTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ApiUsesSelectedEndpointModelAndBearerToken(bool deepSeek)
    {
        var uri = deepSeek ? "https://api.deepseek.com/chat/completions" : "http://localhost:8412/v1/chat/completions";
        string model = deepSeek ? "deepseek-flash" : "local";
        using var http = new HttpClient(new StubHttp(async request =>
        {
            await Assert.That(request.RequestUri!.AbsoluteUri).IsEqualTo(uri);
            await Assert.That(request.Headers.Authorization!.ToString()).IsEqualTo("Bearer test-credential");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            await Assert.That(json.RootElement.GetProperty("model").GetString()).IsEqualTo(model);
            await Assert.That(json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString())
                .Contains("\"segmentIndex\":1");
            return LlmResponse(Fixtures.CandidateJson);
        }));
        var provider = deepSeek ? OpenAiCompatibleLlmProvider.DeepSeek(http, "test-credential")
            : new(http, new Uri(uri), model, "test-credential");
        var candidates = await provider.SelectAsync(Fixtures.Transcript(), 2);
        await Assert.That(candidates.Single()).IsEqualTo(new HighlightCandidate(1, "Концовка", 93));
    }

    [Test]
    [Arguments(-1, 93)]
    [Arguments(2, 93)]
    [Arguments(1, 105)]
    public async Task ApiRejectsCandidatesOutsideSchema(int segmentIndex, int score)
    {
        string reply = JsonSerializer.Serialize(new { highlights = new[] { new { segmentIndex, title = "Текст", score } } });
        using var http = new HttpClient(new StubHttp(_ => Task.FromResult(LlmResponse(reply))));
        await Assert.That(async () => await OpenAiCompatibleLlmProvider.DeepSeek(http, "key")
            .SelectAsync(Fixtures.Transcript(), 2)).Throws<InvalidDataException>();
    }

    [Test]
    [Arguments("""{"highlights":[{"score":90,"title":"Без индекса"}]}""")]
    [Arguments("""{"highlights":[{"segmentIndex":0,"title":"Без оценки"}]}""")]
    [Arguments("""{"highlights":[{"segmentIndex":"0","score":90,"title":"Неверный тип"}]}""")]
    public async Task ApiRejectsMissingAndMistypedCandidateFields(string reply)
    {
        using var http = new HttpClient(new StubHttp(_ => Task.FromResult(LlmResponse(reply))));
        await Assert.That(async () => await OpenAiCompatibleLlmProvider.DeepSeek(http, "key")
            .SelectAsync(Fixtures.Transcript(), 2)).Throws<InvalidDataException>();
    }

    [Test]
    [Arguments(HighlightCli.Codex, "exec")]
    [Arguments(HighlightCli.Claude, "--print")]
    [Arguments(HighlightCli.OpenCode, "run")]
    [Arguments(HighlightCli.Agy, "--input-format")]
    public async Task CliDetectsAndUsesBackendProtocol(HighlightCli kind, string firstArgument)
    {
        using var temp = new TempDirectory();
        string path = temp.File(kind.ToString().ToLowerInvariant() + (OperatingSystem.IsWindows() ? ".cmd" : ""));
        File.WriteAllText(path, "");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var installation = CliLlmHighlightProvider.DetectAvailable([temp.Path]).Single();
        await Assert.That(installation).IsEqualTo(new HighlightCliInstallation(kind, path));

        string candidate = Fixtures.CandidateJson;
        var output = kind switch
        {
            HighlightCli.Codex => JsonSerializer.Serialize(new { type = "item.completed",
                item = new { type = "agent_message", text = candidate } }),
            HighlightCli.Claude => JsonSerializer.Serialize(new { result = candidate }),
            HighlightCli.OpenCode => JsonSerializer.Serialize(new { type = "text", part = new { text = candidate } }),
            HighlightCli.Agy => JsonSerializer.Serialize(new { @event = "result",
                result = new { status = "SUCCESS", response = candidate } }),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var process = new StubProcess(_ => new(0, output, ""));
        var selection = await new CliLlmHighlightProvider(installation, process).SelectAsync(Fixtures.Transcript(), 2);
        var call = process.Commands.Single();
        await Assert.That(call.Executable).IsEqualTo(path);
        await Assert.That(call.Arguments[0]).IsEqualTo(firstArgument);
        await Assert.That(call.Arguments.Contains("Момент эфира")).IsFalse();
        await Assert.That(call.StandardInput).Contains("segmentIndex");
        await Assert.That(Directory.Exists(call.WorkingDirectory)).IsFalse();
        await Assert.That(selection.Single().SegmentIndex).IsEqualTo(1);
    }

    [Test]
    public async Task DetectionChoosesRunnableShimForCurrentPlatform()
    {
        using var first = new TempDirectory();
        using var second = new TempDirectory();
        var posix = first.File("codex");
        var windows = second.File("codex.cmd");
        File.WriteAllText(posix, "#!/bin/sh\n");
        File.WriteAllText(windows, "@echo off\r\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(posix, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var selected = CliLlmHighlightProvider.DetectAvailable([first.Path, second.Path]).Single();
        await Assert.That(selected.Executable).IsEqualTo(OperatingSystem.IsWindows() ? windows : posix);
    }

    [Test]
    [Arguments(".cmd")]
    [Arguments(".bat")]
    public async Task WindowsShimReceivesEmptyArgument(string extension)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        var shim = temp.File("shim & args" + extension);
        File.WriteAllText(shim, "@echo off\r\necho %1\r\necho [%~1]\r\necho [%~2]\r\n");
        var result = await new ToolProcess().RunAsync(new(shim, ["", "tail"], temp.Path), default);
        string[] lines = result.OutputOrThrow("shim").Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(string.Join('|', lines)).IsEqualTo("\"\"|[]|[tail]");
    }

    [Test]
    [Arguments(0)]
    [Arguments(24000)]
    public async Task ToolProcessPreservesEarlyExitDiagnostics(int inputLength)
    {
        using var temp = new TempDirectory();
        string input = new('я', inputLength);
        var command = new ToolCommand("/bin/sh", ["-c", "echo startup failed >&2; exit 31"], temp.Path, input);
        if (OperatingSystem.IsWindows())
        {
            var shim = temp.File("early-exit.cmd");
            File.WriteAllText(shim, "@echo off\r\necho startup failed 1>&2\r\nexit /b 31\r\n");
            command = new(shim, [], temp.Path, input);
        }

        var result = await new ToolProcess().RunAsync(command, default);
        await Assert.That(result.ExitCode).IsEqualTo(31);
        await Assert.That(result.StandardError.Trim()).IsEqualTo("startup failed");
    }

    [Test]
    [Arguments(0)]
    [Arguments(24000)]
    public async Task ToolProcessPreservesCancellation(int inputLength)
    {
        using var temp = new TempDirectory();
        string marker = temp.File("started");
        string input = new('я', inputLength);
        var command = new ToolCommand("/bin/sh", ["-c", "echo ready > started; while :; do :; done"], temp.Path, input);
        if (OperatingSystem.IsWindows())
        {
            var shim = temp.File("wait-for-cancellation.cmd");
            File.WriteAllText(shim, "@echo off\r\necho ready > started\r\n:wait\r\ngoto wait\r\n");
            command = new(shim, [], temp.Path, input);
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var running = new ToolProcess().RunAsync(command, cancellation.Token);
        while (!File.Exists(marker) && !running.IsCompleted)
            await Task.Delay(20);
        cancellation.Cancel();

        await Assert.That(File.Exists(marker)).IsTrue();
        await Assert.That(async () => await running).Throws<OperationCanceledException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GigaAmUsesUvAndReadsTimedTranscript(bool installedPython)
    {
        using var temp = new TempDirectory();
        var process = new StubProcess(command =>
        {
            if (command.Executable == "custom-uv")
            {
                var output = Path.Combine(command.WorkingDirectory!, "segments.json");
                File.WriteAllText(output, """[{"start":10.2,"end":11.9,"text":"Дальше","words":[{"start":10.2,"end":11.3,"text":"Дальше"}]}]""");
            }
            return new(0, "", "");
        });
        var python = installedPython ? temp.File("python.exe") : null;
        var runner = new GigaAmTranscriber(new(Uv: "custom-uv", PythonExecutable: python), new("custom-ffmpeg"), process);
        var transcript = await runner.TranscribeAsync(temp.File("stream.mp4"));
        await Assert.That(process.Commands[0].Executable).IsEqualTo("custom-ffmpeg");
        await Assert.That(process.Commands[1].Arguments.Contains("--script")).IsEqualTo(!installedPython);
        await Assert.That(process.Commands[1].Arguments.Contains("--python")).IsEqualTo(installedPython);
        await Assert.That(process.Commands[1].Arguments.Any(argument => argument.EndsWith("transcribe.py", StringComparison.Ordinal))).IsTrue();
        await Assert.That(transcript.Single().Words!.Single()).IsEqualTo(new TranscriptWord(10.2, 11.3, "Дальше"));
    }

    [Test]
    public async Task PortableGigaAmRunsInstalledPythonAndUsesLocalModelCaches()
    {
        using var temp = new TempDirectory();
        string python = temp.File(Path.Combine("app", "tools", "gigaam-env", "python.exe"));
        string ffmpeg = temp.File(Path.Combine("app", "tools", "ffmpeg", "ffmpeg.exe"));
        string models = temp.File(Path.Combine("app", "tools", "models"));
        var process = new StubProcess(command =>
        {
            if (command.Executable == python)
            {
                var output = Path.Combine(command.WorkingDirectory!, "segments.json");
                File.WriteAllText(output, "[]");
            }
            return new(0, "", "");
        });
        var runner = new GigaAmTranscriber(new(PythonExecutable: python, ModelDirectory: models), new(ffmpeg), process);

        await runner.TranscribeAsync(temp.File("stream.mp4"));

        var command = process.Commands[1];
        await Assert.That(command.Executable).IsEqualTo(python);
        await Assert.That(command.Arguments[0]).IsEqualTo("-I");
        await Assert.That(command.Arguments.TakeLast(2).SequenceEqual(["--model-directory", models])).IsTrue();
        await Assert.That(command.Environment!["USERPROFILE"]).IsEqualTo(models);
        await Assert.That(command.Environment["PATH"].Split(Path.PathSeparator)[0]).IsEqualTo(Path.GetDirectoryName(ffmpeg));
    }

    [Test]
    public async Task BundledPythonScriptHasUvMetadata()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Python", "transcribe.py");
        var source = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        await Assert.That(source.Split('\n').Any(line => line.TrimEnd('\r') == "# /// script")).IsTrue();
    }

    private static HttpResponseMessage LlmResponse(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = text } } } }),
            Encoding.UTF8, "application/json")
    };

    private sealed class StubHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
