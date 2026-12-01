using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShortsCreator.Wpf.Scenes;

internal sealed record SourceVideo(string Path, double Duration, int Width, int Height);

internal static class VideoSource
{
    public static async Task<SourceVideo> InspectAsync(string path, CancellationToken token)
    {
        using var output = new MemoryStream();
        await RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries",
            "stream=width,height:format=duration", "-of", "json", "-i", path], output, token);
        using var json = JsonDocument.Parse(output.ToArray());
        var root = json.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0 ||
            !root.TryGetProperty("format", out var format) || !format.TryGetProperty("duration", out var durationValue) ||
            !double.TryParse(durationValue.GetString(), CultureInfo.InvariantCulture, out double duration) ||
            !double.IsFinite(duration) || duration <= 0 || duration >= TimeSpan.MaxValue.TotalSeconds ||
            !streams[0].TryGetProperty("width", out var width) || !streams[0].TryGetProperty("height", out var height) ||
            width.GetInt32() < 2 || height.GetInt32() < 2)
            throw new InvalidDataException("Выберите видео с известной длительностью и размером кадра.");
        return new(path, duration, width.GetInt32(), height.GetInt32());
    }

    public static async Task<BitmapSource> FrameAsync(SourceVideo source, double position, CancellationToken token)
    {
        using var output = new MemoryStream();
        await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-ss", Number(position), "-noautorotate", "-i", source.Path,
            "-map", "0:v:0", "-frames:v", "1", "-f", "image2pipe", "-c:v", "png", "pipe:1"], output, token);
        if (output.Length == 0)
            throw new InvalidDataException("В этой позиции нет кадра. Передвиньте курсор ближе к началу.");
        output.Position = 0;
        var bitmap = BitmapFrame.Create(output, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return bitmap;
    }

    public static Task PlayAsync(SourceVideo source, double position, Action<BitmapSource, double> next, CancellationToken token)
    {
        const int framesPerSecond = 15;
        const int previewWidth = 960;
        int width = Math.Min(previewWidth, source.Width);
        int height = Math.Max(2, (int)Math.Round(source.Height * (double)width / source.Width));
        int stride = width * 4;
        return RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-ss", Number(position), "-re", "-noautorotate", "-i", source.Path,
            "-map", "0:v:0", "-an", "-vf", $"fps={framesPerSecond},scale={width}:{height}",
            "-f", "rawvideo", "-pix_fmt", "bgra", "-threads", "1", "pipe:1"], async output =>
        {
            var pixels = new byte[checked(stride * height)];
            int frame = 0;
            while (await output.ReadAtLeastAsync(pixels, pixels.Length, false, token) == pixels.Length)
            {
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
                bitmap.Freeze();
                next(bitmap, Math.Min(source.Duration, position + frame++ / (double)framesPerSecond));
            }
        }, token);
    }

    public static async Task ExportAsync(SourceVideo source, ShortsProfile profile, string caption,
        double start, double end, string destination, CancellationToken token)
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
            var arguments = new List<string> { "-nostdin", "-v", "error", "-ss", Number(start), "-noautorotate", "-i", source.Path };
            if (hasCaption)
            {
                SaveCaptionOverlay(profile, caption, overlay);
                arguments.AddRange(["-i", overlay]);
            }
            arguments.AddRange(["-filter_complex", Filter(source, profile, hasCaption), "-map", "[out]",
                "-map", "0:a:0?", "-t", Number(end - start), "-r", "60", "-c:v", "libx264",
                "-pix_fmt", "yuv420p", "-preset", "fast", "-c:a", "aac", "-movflags", "+faststart", temporary]);
            await RunAsync("ffmpeg", arguments, Stream.Null, token);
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
            $"[0:v]format=yuv444p,split={layers.Length + 1}[base]" +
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

    private static Task RunAsync(string executable, IEnumerable<string> arguments, Stream output, CancellationToken token) =>
        RunAsync(executable, arguments, input => input.CopyToAsync(output), token);

    private static async Task RunAsync(string executable, IEnumerable<string> arguments, Func<Stream, Task> read, CancellationToken token)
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
            throw new InvalidOperationException($"Установите FFmpeg и добавьте {executable} в PATH.", exception);
        }

        using var cancellation = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { }
        });
        var stderr = process.StandardError.ReadToEndAsync();
        var consume = read(process.StandardOutput.BaseStream);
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
            throw new InvalidOperationException((await stderr).Trim());
    }
}
