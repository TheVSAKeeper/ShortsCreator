namespace ShortsCreator.Core.Tests;

public sealed class PipelineTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PipelinePublishesOnlyCompleteBatch(bool rendererFails)
    {
        using var temp = new TempDirectory();
        var provider = new Selector();
        int renders = 0;
        var process = new StubProcess(command =>
        {
            if (command.Executable == "probe")
                return new(0, """{"streams":[{"codec_type":"video","width":1920,"height":1080},{"codec_type":"audio"}],"format":{"duration":"95"}}""", "");
            if (command.Arguments.Contains("-af"))
                return new(0, """
                    frame:0 pts:0 pts_time:0
                    lavfi.astats.Overall.RMS_level=-inf
                    frame:1 pts:8000 pts_time:0.5
                    lavfi.astats.Overall.RMS_level=-15
                    """, "");
            File.WriteAllText(command.Arguments[^1], File.ReadAllText(Path.Combine(command.WorkingDirectory!, "shorts.ass")));
            return ++renders == 2 && rendererFails ? new(1, "", "render failed") : new(0, "", "");
        });
        var pipeline = new NeuralShortsPipeline(provider, new("renderer", "probe"), new Transcriber(),
            process);
        var profile = Fixtures.Profile();
        var options = new HighlightOptions(2, 15, 2);

        if (rendererFails)
        {
            await Assert.That(async () => await pipeline.RunAsync(temp.File("input.mp4"), temp.Path, profile, options))
                .Throws<InvalidOperationException>();
            await Assert.That(Directory.GetFileSystemEntries(temp.Path).Length).IsEqualTo(0);
        }
        else
        {
            var clips = await pipeline.RunAsync(temp.File("input.mp4"), temp.Path, profile, options);
            await Assert.That(clips.Count).IsEqualTo(2);
            await Assert.That(clips[0].Clip.Start).IsEqualTo(46);
            await Assert.That(File.ReadAllText(clips[0].VideoPath)).Contains("Концовка");
            await Assert.That(Directory.GetDirectories(temp.Path).Length).IsEqualTo(1);
        }
        await Assert.That(provider.Requests).IsEqualTo(2);
        await Assert.That(renders).IsEqualTo(2);
    }

    private sealed class Transcriber : ITranscriber
    {
        public Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string mediaPath, CancellationToken cancellationToken)
        {
            var transcript = Fixtures.Transcript();
            return Task.FromResult<IReadOnlyList<TranscriptSegment>>(
                [transcript[0] with { Text = new string('а', 24_000) }, transcript[1]]);
        }
    }

    private sealed class Selector : ILlmHighlightProvider
    {
        public int Requests { get; private set; }

        public Task<IReadOnlyList<HighlightCandidate>> SelectAsync(IReadOnlyList<TranscriptSegment> transcript, int count,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult<IReadOnlyList<HighlightCandidate>>([new(0, transcript.Single().Text[..7], Requests * 10)]);
        }
    }
}
