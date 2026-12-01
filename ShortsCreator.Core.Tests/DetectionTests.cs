namespace ShortsCreator.Core.Tests;

public sealed class DetectionTests
{
    [Test]
    [Arguments(-35.0, -15.0, 2.5)]
    [Arguments(-15.0, -51.0, 2.0)]
    [Arguments(-60.0, -55.0, -1.0)]
    public async Task PeaksCompareAgainstRecentBaseline(double first, double follow, double expected)
    {
        var peaks = AudioPeakDetector.FindPeaks(
            [new(0, double.NegativeInfinity), new(0.5, -58), new(1, -60), new(2, first), new(2.5, follow)]);
        await Assert.That(peaks.SingleOrDefault()?.Time ?? -1).IsEqualTo(expected);
    }

    [Test]
    [Arguments(10, 12.0, 0.0, 10.0)]
    [Arguments(2, 6.0, 0.0, 0.0)]
    [Arguments(60, 12.0, 4.0, 16.0)]
    public async Task PlannerUsesMeasuredAnchorAndAvoidsOverlap(int duration, double length,
        double expectedStart, double expectedEnd)
    {
        var transcript = new TranscriptSegment[] { new(10, 11, "Начало"), new(11, 12, "Рядом"), new(40, 42, "Финал") };
        var clips = HighlightPlanner.Plan(transcript,
            [new(7, "Неверный индекс", 100), new(0, "Главный", 99), new(1, "Соседний", 98), new(2, "Финал", 97)],
            [new(7, 18), new(8, 24), new(11, 22)], duration, new(3, length, 4));
        if (duration < 10)
        {
            await Assert.That(clips.Count).IsEqualTo(0);
            return;
        }
        await Assert.That(clips[0].Start).IsEqualTo(expectedStart);
        await Assert.That(clips[0].End).IsEqualTo(expectedEnd);
        await Assert.That(clips[0].Title).IsEqualTo("Главный");
        await Assert.That(clips.Any(clip => clip.Title == "Соседний")).IsFalse();
    }
}
