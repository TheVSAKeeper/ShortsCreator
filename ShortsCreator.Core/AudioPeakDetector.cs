using System.Globalization;

namespace ShortsCreator.Core;

public sealed record AudioFrame(double Time, double RmsDb);
public sealed record AudioPeak(double Time, double RiseDb);

public sealed class AudioPeakDetector(FfmpegTools? tools = null, IToolProcess? process = null)
{
    private const string RmsKey = "lavfi.astats.Overall.RMS_level=";
    private readonly FfmpegTools _tools = tools ?? new();
    private readonly IToolProcess _process = process ?? new ToolProcess();

    public async Task<IReadOnlyList<AudioPeak>> DetectAsync(string inputPath, CancellationToken cancellationToken = default)
    {
        var result = await _process.RunAsync(new(FfmpegShortsRenderer.ToolPath(_tools.Ffmpeg),
            ["-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "file", "-i",
             Path.GetFullPath(inputPath), "-map", "0:a:0", "-af",
             "aresample=16000:async=1:first_pts=0,asetnsamples=n=8000:p=0,astats=metadata=1:reset=1,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-",
             "-f", "null", "-"]), cancellationToken).ConfigureAwait(false);
        return FindPeaks(ReadFrames(result.OutputOrThrow("FFmpeg audio analysis")));
    }

    public static IReadOnlyList<AudioPeak> FindPeaks(IEnumerable<AudioFrame> frames,
        double minimumRiseDb = 8, double minimumRmsDb = -45)
    {
        if (!double.IsFinite(minimumRiseDb) || minimumRiseDb <= 0 || !double.IsFinite(minimumRmsDb))
            throw new ArgumentOutOfRangeException(nameof(minimumRiseDb));
        var peaks = new List<AudioPeak>();
        var history = new Queue<AudioFrame>();
        foreach (var frame in frames.OrderBy(frame => frame.Time))
        {
            if (!double.IsFinite(frame.Time) || frame.Time < 0 || double.IsNaN(frame.RmsDb) || frame.RmsDb > 0)
                continue;
            while (history.TryPeek(out var oldest) && frame.Time - oldest.Time > 3)
                history.Dequeue();
            double rms = Math.Max(frame.RmsDb, -90);
            if (history.Count > 0 && frame.RmsDb >= minimumRmsDb)
            {
                var rise = rms - history.Average(previous => previous.RmsDb);
                if (rise >= minimumRiseDb)
                {
                    if (peaks.Count == 0 || frame.Time - peaks[^1].Time >= 2)
                        peaks.Add(new(frame.Time, rise));
                    else if (rise > peaks[^1].RiseDb)
                        peaks[^1] = new(frame.Time, rise);
                }
            }
            history.Enqueue(new(frame.Time, rms));
        }
        return peaks;
    }

    private static IEnumerable<AudioFrame> ReadFrames(string metadata)
    {
        using var reader = new StringReader(metadata);
        double? time = null;
        while (reader.ReadLine() is { } line)
        {
            const string timeKey = "pts_time:";
            var position = line.IndexOf(timeKey, StringComparison.Ordinal);
            if (position >= 0)
                time = double.TryParse(line.AsSpan(position + timeKey.Length), CultureInfo.InvariantCulture, out var value)
                    ? value : null;
            else if (time is double start && line.StartsWith(RmsKey, StringComparison.Ordinal))
            {
                var text = line.AsSpan(RmsKey.Length);
                if (text.SequenceEqual("-inf"))
                    yield return new(start, double.NegativeInfinity);
                else if (double.TryParse(text, CultureInfo.InvariantCulture, out var rms))
                    yield return new(start, rms);
                time = null;
            }
        }
    }
}
