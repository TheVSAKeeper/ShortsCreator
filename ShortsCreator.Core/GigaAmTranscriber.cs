using System.Text.Json;

namespace ShortsCreator.Core;

public sealed record GigaAmOptions(string Uv = "uv", string? PythonExecutable = null,
    string Model = "v3_e2e_rnnt", string? Device = null, string? ScriptPath = null, string? ModelDirectory = null);

public sealed class GigaAmTranscriber(GigaAmOptions? options = null, FfmpegTools? tools = null,
    IToolProcess? process = null) : ITranscriber
{
    private readonly GigaAmOptions _options = options ?? new();
    private readonly FfmpegTools _tools = tools ?? new();
    private readonly IToolProcess _process = process ?? new ToolProcess();

    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string mediaPath,
        CancellationToken cancellationToken = default)
    {
        var scratch = Directory.CreateTempSubdirectory("shorts-gigaam-");
        try
        {
            string audio = Path.Combine(scratch.FullName, "audio.wav");
            string segments = Path.Combine(scratch.FullName, "segments.json");
            string script = _options.ScriptPath is { } path ? Path.GetFullPath(path)
                : await ExtractScriptAsync(scratch.FullName, cancellationToken).ConfigureAwait(false);
            var extraction = await _process.RunAsync(new(FfmpegShortsRenderer.ToolPath(_tools.Ffmpeg),
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "file",
                 "-i", Path.GetFullPath(mediaPath), "-map", "0:a:0", "-af", "aresample=16000:async=1:first_pts=0",
                 "-ac", "1", "-c:a", "pcm_s16le", "-rf64", "auto", audio]), cancellationToken).ConfigureAwait(false);
            extraction.OutputOrThrow("FFmpeg audio extraction");

            var command = CreateTranscriptionCommand(script, audio, segments, scratch.FullName);
            var result = await _process.RunAsync(command, cancellationToken).ConfigureAwait(false);
            result.OutputOrThrow("GigaAM");
            await using var file = File.OpenRead(segments);
            var transcript = await JsonSerializer.DeserializeAsync<TranscriptSegment[]>(
                file, JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
            if (transcript is null || transcript.Any(segment => segment is null || segment.Text is null
                || !IsInterval(segment.Start, segment.End)
                || (segment.Words?.Any(word => word is null || word.Text is null || !IsInterval(word.Start, word.End)) ?? false)))
                throw new InvalidDataException("GigaAM returned an invalid transcript.");
            return transcript;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private ToolCommand CreateTranscriptionCommand(string script, string audio, string segments, string directory)
    {
        var arguments = new List<string>();
        string executable;
        Dictionary<string, string>? environment = null;
        if (_options.PythonExecutable is { } portablePython && _options.ModelDirectory is { } modelDirectory)
        {
            executable = Path.GetFullPath(portablePython);
            arguments.Add("-I");
            var models = Directory.CreateDirectory(modelDirectory).FullName;
            environment = new()
            {
                ["PATH"] = Path.GetDirectoryName(Path.GetFullPath(_tools.Ffmpeg)) + Path.PathSeparator
                    + Environment.GetEnvironmentVariable("PATH"),
                ["USERPROFILE"] = models,
                ["HOME"] = models,
                ["TORCH_HOME"] = Path.Combine(models, "torch"),
                ["HF_HOME"] = Path.Combine(models, "huggingface"),
                ["XDG_CACHE_HOME"] = models,
            };
        }
        else
        {
            executable = FfmpegShortsRenderer.ToolPath(_options.Uv);
            arguments.AddRange(["run", "--no-project"]);
            if (_options.PythonExecutable is { } python)
                arguments.AddRange(["--python", Path.GetFullPath(python), "python"]);
            else
                arguments.Add("--script");
        }

        arguments.AddRange([script, audio, segments, "--model", _options.Model]);
        if (_options.Device is { } device)
            arguments.AddRange(["--device", device]);
        if (_options.ModelDirectory is { } path)
            arguments.AddRange(["--model-directory", Path.GetFullPath(path)]);
        return new(executable, arguments, directory, Environment: environment);
    }

    private static async Task<string> ExtractScriptAsync(string directory, CancellationToken token)
    {
        string path = Path.Combine(directory, "transcribe.py");
        using var source = typeof(GigaAmTranscriber).Assembly.GetManifestResourceStream("ShortsCreator.Python.transcribe.py")
            ?? throw new InvalidOperationException("The GigaAM script is missing from the application.");
        await using var target = File.Create(path);
        await source.CopyToAsync(target, token).ConfigureAwait(false);
        return path;
    }

    private static bool IsInterval(double start, double end) =>
        double.IsFinite(start) && start >= 0 && double.IsFinite(end) && end >= start;
}
