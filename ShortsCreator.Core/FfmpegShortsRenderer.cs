using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ShortsCreator.Core;

public sealed class FfmpegShortsRenderer(FfmpegTools? tools = null, IToolProcess? process = null)
{
    private readonly FfmpegTools _tools = tools ?? new();
    private readonly IToolProcess _process = process ?? new ToolProcess();

    public async Task<MediaInfo> ProbeAsync(string inputPath, CancellationToken cancellationToken = default)
    {
        var result = await _process.RunAsync(new(ToolPath(_tools.Ffprobe),
            ["-v", "error", "-protocol_whitelist", "file", "-show_entries",
             "format=duration:stream=codec_type,width,height:stream_disposition=attached_pic", "-of", "json",
             Path.GetFullPath(inputPath)]), cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(result.OutputOrThrow("ffprobe"));
        var root = document.RootElement;
        var streams = root.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(stream => stream.GetProperty("codec_type").GetString() == "video"
            && (!stream.TryGetProperty("disposition", out var disposition)
                || !disposition.TryGetProperty("attached_pic", out var attached) || attached.GetInt32() == 0));
        if (video.ValueKind == JsonValueKind.Undefined
            || !root.TryGetProperty("format", out var format) || !format.TryGetProperty("duration", out var duration)
            || !double.TryParse(duration.GetString(), CultureInfo.InvariantCulture, out var seconds)
            || !double.IsFinite(seconds) || seconds <= 0)
            throw new InvalidDataException("A video stream and positive media duration are required.");
        int width = video.GetProperty("width").GetInt32(), height = video.GetProperty("height").GetInt32();
        ShortsProfile.CheckDimensions(width, height);
        return new(width, height, seconds, streams.Any(stream => stream.GetProperty("codec_type").GetString() == "audio"));
    }

    public static string BuildFilterComplex(ShortsProfile profile, int actualWidth, int actualHeight,
        bool includeAss = false)
    {
        profile.Validate();
        ShortsProfile.CheckDimensions(actualWidth, actualHeight);
        var layers = profile.Layers.Where(layer => layer.Visible).ToArray();
        var graph = new StringBuilder("[0:V:0]setpts=PTS-STARTPTS,setsar=1,");
        if (layers.Length > 0)
        {
            graph.Append(CultureInfo.InvariantCulture, $"split={layers.Length + 1}[base]");
            for (var i = 0; i < layers.Length; i++)
                graph.Append(CultureInfo.InvariantCulture, $"[source{i}]");
            graph.Append(";[base]");
        }

        var color = ProfileColor.Parse(profile.BackgroundColor);
        byte r = (byte)(color.R * color.A / 255), g = (byte)(color.G * color.A / 255),
            b = (byte)(color.B * color.A / 255);
        graph.Append(CultureInfo.InvariantCulture,
            $"scale={profile.OutputWidth}:{profile.OutputHeight},setsar=1,format=rgb24,lutrgb=r={r}:g={g}:b={b},format=yuv444p[canvas0];");

        for (var i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            var crop = layer.Crop.Scale(profile.SourceWidth, profile.SourceHeight, actualWidth, actualHeight);
            var box = layer.Layout;
            bool cover = layer.Fit == "cover";
            graph.Append(CultureInfo.InvariantCulture,
                $"[source{i}]crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}:exact=1,format=yuv444p,");
            AppendFit(graph, crop, box, cover);
            if (layer.Vignette)
                graph.Append(",vignette=angle=PI/5:mode=forward");
            if (layer.BorderWidth > 0)
                graph.Append(CultureInfo.InvariantCulture,
                    $",drawbox=color={ProfileColor.Parse(layer.BorderColor).Ffmpeg}:t={layer.BorderWidth}");
            if (layer.CornerRadius > 0)
            {
                string radius = FormattableString.Invariant($"min({layer.CornerRadius},min(W,H)/2)");
                string dx = $"max(0,abs(X-(W-1)/2)-(W/2-{radius}))";
                string dy = $"max(0,abs(Y-(H-1)/2)-(H/2-{radius}))";
                graph.Append($",format=yuva444p,geq=lum='lum(X,Y)':cb='cb(X,Y)':cr='cr(X,Y)':a='255*lte(hypot({dx},{dy}),{radius})'");
            }
            graph.Append(CultureInfo.InvariantCulture, $"[layer{i}];[canvas{i}][layer{i}]");
            var x = cover ? "" : FormattableString.Invariant($"+({box.Width}-overlay_w)/2");
            var y = cover ? "" : FormattableString.Invariant($"+({box.Height}-overlay_h)/2");
            graph.Append(CultureInfo.InvariantCulture,
                $"overlay=x={box.X}{x}:y={box.Y}{y}:format=yuv444:shortest=1[canvas{i + 1}];");
        }

        var pixelFormat = profile.OutputWidth % 2 == 0 && profile.OutputHeight % 2 == 0 ? "yuv420p" : "yuv444p";
        graph.Append(CultureInfo.InvariantCulture, $"[canvas{layers.Length}]");
        if (includeAss)
            graph.Append("ass=shorts.ass,");
        return graph.Append($"format={pixelFormat}[shorts]").ToString();
    }

    private static void AppendFit(StringBuilder graph, VideoRect crop, VideoRect box, bool cover)
    {
        int widthAtHeight = (int)Math.Round(box.Height * (double)crop.Width / crop.Height, MidpointRounding.AwayFromZero);
        int heightAtWidth = (int)Math.Round(box.Width * (double)crop.Height / crop.Width, MidpointRounding.AwayFromZero);
        if (!cover && (widthAtHeight == 0 || heightAtWidth == 0))
        {
            graph.Append(CultureInfo.InvariantCulture,
                $"scale={Math.Clamp(widthAtHeight, 1, box.Width)}:{Math.Clamp(heightAtWidth, 1, box.Height)},setsar=1");
            return;
        }
        if (cover && Math.Max(widthAtHeight, heightAtWidth) > ShortsProfile.MaximumDimension)
        {
            int width = Math.Clamp((int)Math.Round(crop.Height * (double)box.Width / box.Height), 1, crop.Width);
            int height = Math.Clamp((int)Math.Round(crop.Width * (double)box.Height / box.Width), 1, crop.Height);
            graph.Append(CultureInfo.InvariantCulture,
                $"crop={width}:{height}:exact=1,scale={box.Width}:{box.Height},setsar=1");
            return;
        }
        string aspectRatio = cover ? "increase" : "decrease";
        graph.Append(CultureInfo.InvariantCulture,
            $"scale={box.Width}:{box.Height}:force_original_aspect_ratio={aspectRatio},setsar=1");
        if (cover)
            graph.Append(CultureInfo.InvariantCulture, $",crop={box.Width}:{box.Height}:exact=1");
    }

    public async Task RenderAsync(string inputPath, string outputPath, MediaInfo media, ShortsProfile profile,
        HighlightClip clip, IReadOnlyList<TranscriptSegment> transcript, CancellationToken cancellationToken = default)
    {
        inputPath = Path.GetFullPath(inputPath);
        outputPath = Path.GetFullPath(outputPath);
        if (string.Equals(inputPath, outputPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Render output must differ from the input.", nameof(outputPath));
        if (clip.End > media.Duration)
            throw new ArgumentOutOfRangeException(nameof(clip), "Clip ends after the source.");

        var ass = AssSubtitleBuilder.Build(profile, clip, transcript);
        var graph = BuildFilterComplex(profile, media.Width, media.Height, ass is not null);
        var destination = Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var scratch = Directory.CreateTempSubdirectory("shorts-render-");
        var staged = Path.Combine(destination.FullName, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (ass is not null)
                await File.WriteAllTextAsync(Path.Combine(scratch.FullName, "shorts.ass"), ass, cancellationToken)
                    .ConfigureAwait(false);
            var result = await _process.RunAsync(new(ToolPath(_tools.Ffmpeg),
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Number(clip.Start), "-noautorotate",
                 "-protocol_whitelist", "file", "-i", inputPath, "-t", Number(clip.Duration),
                 "-filter_complex", graph, "-map", "[shorts]", "-map", "0:a:0?", "-c:v", "libx264",
                 "-preset", "fast", "-c:a", "aac", "-movflags", "+faststart", "-f", "mp4", staged],
                scratch.FullName), cancellationToken).ConfigureAwait(false);
            result.OutputOrThrow("FFmpeg");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, outputPath, overwrite: false);
        }
        finally
        {
            File.Delete(staged);
            scratch.Delete(recursive: true);
        }
    }

    internal static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);

    internal static string ToolPath(string value) =>
        string.IsNullOrEmpty(Path.GetDirectoryName(value)) ? value : Path.GetFullPath(value);
}
