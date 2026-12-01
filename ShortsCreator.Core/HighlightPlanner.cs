namespace ShortsCreator.Core;

public sealed record HighlightCandidate(int SegmentIndex, string Title, int Score);

public sealed record HighlightOptions(int Count = 5, double Length = 35, double PreRoll = 3)
{
    internal void Validate()
    {
        if (Count < 1 || !double.IsFinite(Length) || Length <= 0.01 || !double.IsFinite(PreRoll)
            || PreRoll < 0 || PreRoll >= Length)
            throw new ArgumentOutOfRangeException(nameof(HighlightOptions));
    }
}

public static class HighlightPlanner
{
    public static IReadOnlyList<HighlightClip> Plan(IReadOnlyList<TranscriptSegment> transcript,
        IReadOnlyList<HighlightCandidate> candidates, IReadOnlyList<AudioPeak> peaks, double duration,
        HighlightOptions? options = null)
    {
        if (!double.IsFinite(duration) || duration <= 0)
            throw new ArgumentOutOfRangeException(nameof(duration));
        options ??= new();
        options.Validate();
        var clips = new List<HighlightClip>();
        foreach (var candidate in candidates.OrderByDescending(candidate => candidate.Score))
        {
            if (candidate.SegmentIndex < 0 || candidate.SegmentIndex >= transcript.Count
                || string.IsNullOrWhiteSpace(candidate.Title))
                continue;
            var segment = transcript[candidate.SegmentIndex];
            var anchor = segment.Start;
            var peak = peaks.Where(peak => peak.Time >= Math.Max(0, anchor - options.PreRoll) && peak.Time <= anchor)
                .MaxBy(peak => peak.RiseDb);
            Add(peak?.Time ?? anchor, candidate.Title.Trim());
            if (clips.Count == options.Count)
                return clips;
        }
        foreach (var peak in peaks.OrderByDescending(peak => peak.RiseDb))
        {
            Add(peak.Time, "");
            if (clips.Count == options.Count)
                break;
        }
        return clips;

        void Add(double anchor, string title)
        {
            if (!double.IsFinite(anchor) || anchor < 0 || anchor >= duration)
                return;
            var length = Math.Min(duration, options.Length);
            var start = Math.Clamp(anchor - options.PreRoll, 0, duration - length);
            var end = Math.Min(start + length, duration);
            if (anchor >= end || clips.Any(clip => start < clip.End && end > clip.Start))
                return;
            clips.Add(new(start, end, title));
        }
    }
}
