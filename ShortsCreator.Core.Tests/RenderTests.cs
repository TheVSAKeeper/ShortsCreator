namespace ShortsCreator.Core.Tests;

public sealed class RenderTests
{
    [Test]
    [Arguments("cover", true)]
    [Arguments("contain", false)]
    public async Task GraphScalesLayersInPaintOrder(string fit, bool cover)
    {
        var profile = Fixtures.Profile();
        profile = profile with
        {
            Layers = [profile.Layers[0] with { Fit = fit, Vignette = true, CornerRadius = 30,
                BorderWidth = 3, BorderColor = "#FFFFFF99" }, profile.Layers[1],
                Fixtures.Layer("hidden") with { Visible = false }]
        };
        var graph = FfmpegShortsRenderer.BuildFilterComplex(profile, 1280, 720, includeAss: true);
        await Assert.That(graph).Contains("[source0]crop=536:645:372:75:exact=1");
        await Assert.That(graph).Contains(cover ? "aspect_ratio=increase,setsar=1,crop=1080:1300"
            : "aspect_ratio=decrease,setsar=1");
        await Assert.That(graph).Contains("vignette=angle=PI/5:mode=forward,drawbox=color=0xFFFFFF99:t=3");
        await Assert.That(graph).Contains("geq=");
        await Assert.That(graph).Contains("[canvas0][layer0]");
        await Assert.That(graph).Contains("[canvas1][layer1]");
        await Assert.That(graph).Contains("[canvas2]ass=shorts.ass,format=yuv420p[shorts]");
        await Assert.That(graph.Contains("source2")).IsFalse();
    }

    [Test]
    [Arguments("contain", "format=yuv444p,scale=2:1,setsar=1")]
    [Arguments("cover", "format=yuv444p,crop=1:2:exact=1,scale=2:3000,setsar=1")]
    public async Task ExtremeAspectRatiosAvoidZeroAndOversizedScales(string fit, string filter)
    {
        var profile = Fixtures.Profile() with { OutputHeight = 3000, Layers = [
            Fixtures.Layer("wide") with { Fit = fit, Crop = new(0, 0, 200, 2), Layout = new(0, 0, 2, 3000) }] };
        var graph = FfmpegShortsRenderer.BuildFilterComplex(profile, 1920, 1080);
        await Assert.That(graph).Contains(filter);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task HiddenLayersLeaveRenderableCanvas(bool ass)
    {
        var profile = Fixtures.Profile() with { Layers = [Fixtures.Layer("hidden") with { Visible = false }] };
        var graph = FfmpegShortsRenderer.BuildFilterComplex(profile, 1920, 1080, includeAss: ass);
        await Assert.That(graph).StartsWith("[0:V:0]setpts=PTS-STARTPTS,setsar=1,scale=1080:1920");
        await Assert.That(graph.Contains("split=")).IsFalse();
        await Assert.That(graph.Contains("ass=shorts.ass")).IsEqualTo(ass);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AssClipsWordTimingsAndTreatsTextAsData(bool emoji)
    {
        var profile = Fixtures.Profile() with { Subtitles = new() { EmojiEnabled = emoji, FontSize = 50, MarginV = 200 } };
        var clip = new HighlightClip(10, 13, "{\\pos(0,0)}\nКлип");
        var ass = AssSubtitleBuilder.Build(profile, clip, [new(9, 14, "взрыв",
            [new(9.5, 10.5, "взрыв"), new(11, 12, "дальше"), new(13.5, 14, "лишнее")])])!;
        await Assert.That(ass).Contains("0:00:00.00,0:00:02.00,Subtitle");
        await Assert.That(ass).Contains("{\\kf50}взрыв {\\k50}{\\kf100}дальше");
        await Assert.That(ass).Contains("｛＼pos(0,0)｝\\NКлип");
        await Assert.That(ass).Contains("Style: Subtitle,Segoe UI,50");
        await Assert.That(ass.Contains("💥")).IsEqualTo(emoji);
        await Assert.That(ass.Contains("лишнее")).IsFalse();
    }
}
