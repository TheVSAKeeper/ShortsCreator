using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShortsCreator.Wpf.Scenes;

internal sealed record SourceVideo(string Path, double Duration, int Width, int Height, bool HasAudio = false);

internal static class VideoSource
{
    public static async Task<SourceVideo> InspectAsync(string path, CancellationToken token,
        FfmpegTools? tools = null, IToolProcess? process = null)
    {
        path = Path.GetFullPath(path);
        var media = await new FfmpegShortsRenderer(tools, process).ProbeAsync(path, token);
        if (media.Duration >= TimeSpan.MaxValue.TotalSeconds)
            throw new InvalidDataException("Слишком большая длительность записи.");
        return new(path, media.Duration, media.Width, media.Height, media.HasAudio);
    }

    public static async Task<BitmapSource> FrameAsync(SourceVideo source, double position, CancellationToken token,
        FfmpegTools? tools = null, StudioDiagnostics? diagnostics = null)
    {
        using var output = new MemoryStream();
        await RunAsync(tools?.Ffmpeg ?? "ffmpeg", ["-nostdin", "-v", "error", "-ss", Number(position),
            "-protocol_whitelist", "file", "-noautorotate", "-i", source.Path, "-map", "0:V:0",
            "-frames:v", "1", "-f", "image2pipe", "-c:v", "png", "pipe:1"], output, token, diagnostics);
        if (output.Length == 0)
            throw new InvalidDataException("В этой позиции нет кадра. Передвиньте курсор ближе к началу.");
        output.Position = 0;
        var bitmap = BitmapFrame.Create(output, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return bitmap;
    }

    internal static Task CreatePlaybackProxyAsync(SourceVideo source, double start, double end, string destination,
        CancellationToken token, FfmpegTools? tools, StudioDiagnostics? diagnostics) =>
        RunAsync(tools?.Ffmpeg ?? "ffmpeg",
            ["-nostdin", "-v", "error", "-ss", Number(start), "-protocol_whitelist", "file", "-noautorotate", "-i", source.Path,
             "-map", "0:V:0", "-map", "0:a:0?", "-t", Number(end - start), "-vf", "scale=trunc(min(1280\\,iw)/2)*2:-2",
             "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", destination],
            Stream.Null, token, diagnostics);

    public static async Task ExportAsync(SourceVideo source, ShortsProfile profile, string caption,
        double start, double end, string destination, CancellationToken token,
        FfmpegTools? tools = null, StudioDiagnostics? diagnostics = null)
    {
        ProfileFiles.Validate(profile);
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start || end > source.Duration)
            throw new InvalidDataException("Укажите начало и конец внутри видео. Конец должен быть позже начала.");
        if ((profile.OutputWidth & 1) != 0 || (profile.OutputHeight & 1) != 0)
            throw new InvalidDataException("Для MP4 с H.264 нужны чётные ширина и высота профиля.");

        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".mp4";
        string overlay = temporary + ".png";
        try
        {
            bool hasCaption = profile.Caption.Visible && !string.IsNullOrWhiteSpace(caption);
            var arguments = new List<string>
            {
                "-nostdin", "-v", "error", "-ss", Number(start), "-protocol_whitelist", "file", "-noautorotate", "-i", source.Path,
            };
            if (hasCaption)
            {
                SaveCaptionOverlay(profile, caption, overlay);
                arguments.AddRange(["-i", overlay]);
            }
            arguments.AddRange(["-filter_complex", Filter(source, profile, hasCaption), "-map", "[out]",
                "-map", "0:a:0?", "-t", Number(end - start), "-r", "60", "-c:v", "libx264",
                "-pix_fmt", "yuv420p", "-preset", "fast", "-c:a", "aac", "-movflags", "+faststart", temporary]);
            await RunAsync(tools?.Ffmpeg ?? "ffmpeg", arguments, Stream.Null, token, diagnostics);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(overlay);
            File.Delete(temporary);
        }
    }

    internal static string Filter(SourceVideo source, ShortsProfile profile, bool caption)
    {
        var layers = profile.Layers.Where(layer => layer.Visible).ToArray();
        var graph = new List<string>
        {
            $"[0:V:0]format=yuv444p,split={layers.Length + 1}[base]" +
                string.Concat(Enumerable.Range(0, layers.Length).Select(i => $"[source{i}]")),
            $"[base]scale={profile.OutputWidth}:{profile.OutputHeight},setsar=1,drawbox=c=black:t=fill,drawbox=c={ColorArgument(profile.BackgroundColor)}:t=fill[stage0]",
        };

        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            var crop = layer.Crop.Scale(profile.SourceWidth, profile.SourceHeight, source.Width, source.Height);
            var rect = SceneDrawing.ImageRect(layer.Layout, crop, layer.Fit);
            if (layer.Fit == "cover")
                crop = SceneDrawing.CropToCover(crop, layer.Layout);
            string effects = layer.Vignette ? ",vignette=angle=PI/5:mode=forward" : "";
            if (layer.BorderWidth > 0 && layer.BorderColor is { } color)
                effects += $",drawbox=c={ColorArgument(color)}:t={Math.Min(layer.BorderWidth, Math.Max(rect.Width, rect.Height))}";
            double radius = Math.Min(layer.CornerRadius, Math.Min(rect.Width, rect.Height) / 2);
            if (radius > 0)
            {
                string r = Number(radius);
                string x = $"max(0,max({r}-X,X-(W-1-{r})))";
                string y = $"max(0,max({r}-Y,Y-(H-1-{r})))";
                effects += $",format=yuva444p,geq=lum='lum(X,Y)':cb='cb(X,Y)':cr='cr(X,Y)':a='if(lte(hypot({x},{y}),{r}),255,0)'";
            }
            graph.Add($"[source{i}]crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y},scale={rect.Width}:{rect.Height},setsar=1{effects}[layer{i}]");
            graph.Add($"[stage{i}][layer{i}]overlay={rect.X}:{rect.Y}:format=yuv444[stage{i + 1}]");
        }
        graph.Add(caption ? $"[stage{layers.Length}][1:v]overlay=0:0:format=yuv444:repeatlast=1[out]"
            : $"[stage{layers.Length}]null[out]");
        return string.Join(';', graph);
    }

    private static string ColorArgument(string color) => color.Length == 9
        ? "0x" + color[1..7] + "@" + Number(Convert.ToInt32(color[7..], 16) / 255d)
        : "0x" + color[1..];

    private static string Number(double number) => number.ToString("0.######", CultureInfo.InvariantCulture);

    private static void SaveCaptionOverlay(ShortsProfile profile, string caption, string path)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
            SceneDrawing.DrawCaption(context, profile, caption);
        var image = new RenderTargetBitmap(profile.OutputWidth, profile.OutputHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static async Task RunAsync(string executable, IEnumerable<string> arguments, Stream output,
        CancellationToken token, StudioDiagnostics? diagnostics)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            throw new InvalidOperationException("Установите FFmpeg на странице «Инструменты».", exception);
        }

        using var cancellation = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { }
        });
        var stderr = process.StandardError.ReadToEndAsync();
        var consume = process.StandardOutput.BaseStream.CopyToAsync(output, token);
        try { await consume; }
        catch
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { }
            await Task.WhenAll(process.WaitForExitAsync(), stderr);
            throw;
        }
        await Task.WhenAll(process.WaitForExitAsync(), stderr);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            diagnostics?.ProcessFailed(executable, process.ExitCode, await stderr);
            throw new InvalidOperationException("FFmpeg не смог обработать запись. Подробности в диагностике.");
        }
    }
}
