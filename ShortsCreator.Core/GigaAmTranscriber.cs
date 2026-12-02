using System.Text.Json;

namespace ShortsCreator.Core;

public sealed record GigaAmOptions(string Uv = "uv", string? PythonExecutable = null,
    string Model = "v3_e2e_rnnt", string? Device = null, string? ScriptPath = null);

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

            var arguments = new List<string> { "run", "--no-project" };
            if (_options.PythonExecutable is { } python)
                arguments.AddRange(["--python", Path.GetFullPath(python), "python"]);
            else
                arguments.Add("--script");
            arguments.AddRange([script, audio, segments, "--model", _options.Model]);
            if (_options.Device is { } device)
                arguments.AddRange(["--device", device]);
            var result = await _process.RunAsync(new(FfmpegShortsRenderer.ToolPath(_options.Uv),
                arguments, scratch.FullName), cancellationToken).ConfigureAwait(false);
            result.OutputOrThrow("uv/GigaAM");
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
