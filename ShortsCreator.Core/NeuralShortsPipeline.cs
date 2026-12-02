namespace ShortsCreator.Core;

public sealed record RenderedHighlight(HighlightClip Clip, string VideoPath);

public enum NeuralPhase
{
    None = 0,
    Probing = 1,
    Transcribing = 2,
    DetectingAudioPeaks = 3,
    Selecting = 4,
    Rendering = 5,
}

public sealed class NeuralShortsPipeline
{
    private readonly ILlmHighlightProvider _highlights;
    private readonly ITranscriber _transcriber;
    private readonly AudioPeakDetector _peaks;
    private readonly FfmpegShortsRenderer _renderer;

    public NeuralShortsPipeline(ILlmHighlightProvider highlights, FfmpegTools? tools = null,
        ITranscriber? transcriber = null, IToolProcess? process = null)
    {
        _highlights = highlights ?? throw new ArgumentNullException(nameof(highlights));
        _transcriber = transcriber ?? new GigaAmTranscriber(tools: tools, process: process);
        _peaks = new AudioPeakDetector(tools, process);
        _renderer = new FfmpegShortsRenderer(tools, process);
    }

    public async Task<IReadOnlyList<RenderedHighlight>> RunAsync(string inputPath, string outputDirectory,
        ShortsProfile profile, HighlightOptions? options = null, CancellationToken cancellationToken = default,
        IProgress<NeuralPhase>? progress = null)
    {
        profile.Validate();
        options ??= new();
        options.Validate();
        inputPath = Path.GetFullPath(inputPath);
        outputDirectory = Path.GetFullPath(outputDirectory);
        progress?.Report(NeuralPhase.Probing);
        var media = await _renderer.ProbeAsync(inputPath, cancellationToken).ConfigureAwait(false);
        if (!media.HasAudio)
            return [];

        progress?.Report(NeuralPhase.Transcribing);
        var transcript = (await _transcriber.TranscribeAsync(inputPath, cancellationToken).ConfigureAwait(false))
            .Where(segment => !string.IsNullOrWhiteSpace(segment.Text) && segment.Start < media.Duration)
            .OrderBy(segment => segment.Start).ToArray();
        progress?.Report(NeuralPhase.DetectingAudioPeaks);
        var peaks = await _peaks.DetectAsync(inputPath, cancellationToken).ConfigureAwait(false);
        var candidates = new List<HighlightCandidate>();
        int offset = 0;
        progress?.Report(NeuralPhase.Selecting);
        foreach (var batch in TranscriptBatches(transcript))
        {
            var selection = await _highlights.SelectAsync(batch, options.Count, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(selection.Where(item => item.SegmentIndex >= 0 && item.SegmentIndex < batch.Count)
                .Select(item => item with { SegmentIndex = item.SegmentIndex + offset }));
            offset += batch.Count;
        }
        var clips = HighlightPlanner.Plan(transcript, candidates, peaks, media.Duration, options);
        if (clips.Count == 0)
            return [];

        progress?.Report(NeuralPhase.Rendering);
        Directory.CreateDirectory(outputDirectory);
        string id = Guid.NewGuid().ToString("N");
        var staged = Directory.CreateDirectory(Path.Combine(outputDirectory, ".shorts-" + id));
        var destination = Path.Combine(outputDirectory, "shorts-" + id);
        var rendered = new List<RenderedHighlight>(clips.Count);
        bool published = false;
        try
        {
            for (int i = 0; i < clips.Count; i++)
            {
                string file = FormattableString.Invariant($"short-{i + 1:D2}.mp4");
                await _renderer.RenderAsync(inputPath, Path.Combine(staged.FullName, file), media, profile, clips[i],
                    transcript, cancellationToken).ConfigureAwait(false);
                rendered.Add(new(clips[i], Path.Combine(destination, file)));
            }
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staged.FullName, destination);
            published = true;
            return rendered;
        }
        finally
        {
            if (!published)
                staged.Delete(recursive: true);
        }
    }

    private static IEnumerable<IReadOnlyList<TranscriptSegment>> TranscriptBatches(TranscriptSegment[] transcript)
    {
        const int targetCharacters = 24_000;
        var batch = new List<TranscriptSegment>();
        long length = 0;
        foreach (var segment in transcript)
        {
            if (batch.Count > 0 && length + segment.Text.Length > targetCharacters)
            {
                yield return batch;
                batch = [];
                length = 0;
            }
            batch.Add(segment);
            length += segment.Text.Length + 80L;
        }
        if (batch.Count > 0)
            yield return batch;
    }
}
