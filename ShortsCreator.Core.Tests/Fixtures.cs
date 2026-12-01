namespace ShortsCreator.Core.Tests;

internal static class Fixtures
{
    public static ShortsProfile Profile() => new()
    {
        SchemaVersion = 1, Format = "shorts-profile", Name = "Эфир",
        SourceWidth = 1920, SourceHeight = 1080, OutputWidth = 1080, OutputHeight = 1920,
        Layers = [Layer("game"), Layer("camera") with
        {
            Crop = new(0, 0, 300, 180), Layout = new(148, 29, 480, 300)
        }]
    };

    public static ShortsLayer Layer(string id) => new()
    {
        Id = id, Name = id, Crop = new(558, 112, 804, 968), Layout = new(0, 620, 1080, 1300)
    };

    public static TranscriptSegment[] Transcript() => [new(10, 12, "Момент эфира"), new(48, 52, "Концовка")];
    public const string CandidateJson = """{"highlights":[{"segmentIndex":1,"title":"Концовка","score":93}]}""";
}

internal sealed class TempDirectory : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("shorts-tests-");
    public string Path => _directory.FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => _directory.Delete(recursive: true);
}

internal sealed class StubProcess(Func<ToolCommand, ToolResult> run) : IToolProcess
{
    public List<ToolCommand> Commands { get; } = [];

    public Task<ToolResult> RunAsync(ToolCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Commands.Add(command);
        return Task.FromResult(run(command));
    }
}
