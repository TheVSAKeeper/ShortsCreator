namespace ShortsCreator.Core;

public sealed record MediaInfo(int Width, int Height, double Duration, bool HasAudio);
public sealed record TranscriptWord(double Start, double End, string Text);
public sealed record TranscriptSegment(double Start, double End, string Text,
    IReadOnlyList<TranscriptWord>? Words = null);

public interface ITranscriber
{
    Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string mediaPath, CancellationToken cancellationToken);
}

public sealed record HighlightClip(double Start, double End, string Title)
{
    public double Duration => End - Start;
}
