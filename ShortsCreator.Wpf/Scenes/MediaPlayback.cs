using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.IO;

namespace ShortsCreator.Wpf.Scenes;

internal static class MediaPlayback
{
    public static async Task RunAsync(SourceVideo source, double start, double end,
        Action<ImageSource, double> update, CancellationToken token, FfmpegTools? tools = null,
        StudioDiagnostics? diagnostics = null, Action<bool>? preparing = null)
    {
        double position = start;
        try
        {
            await RunNativeAsync(source, start, end, (frame, time) =>
            {
                position = time;
                update(frame, time);
            }, token);
            return;
        }
        catch (MediaUnavailableException) when (!token.IsCancellationRequested && position < end) { }

        string proxy = Path.Combine(Path.GetTempPath(), $"shorts-preview-{Guid.NewGuid():N}.mp4");
        try
        {
            preparing?.Invoke(true);
            try { await VideoSource.CreatePlaybackProxyAsync(source, position, end, proxy, token, tools, diagnostics); }
            finally { preparing?.Invoke(false); }

            var compatible = source with { Path = proxy, Duration = end - position };
            await RunNativeAsync(compatible, 0, compatible.Duration,
                (frame, time) => update(frame, position + time), token);
        }
        finally { File.Delete(proxy); }
    }

    private static async Task RunNativeAsync(SourceVideo source, double start, double end,
        Action<ImageSource, double> update, CancellationToken token)
    {
        var player = new MediaPlayer { ScrubbingEnabled = true };
        var frame = new DrawingImage(new VideoDrawing
        {
            Player = player,
            Rect = new Rect(0, 0, source.Width, source.Height),
        });
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        void Opened(object? sender, EventArgs args)
        {
            if (!player.HasVideo || source.HasAudio && !player.HasAudio)
            {
                completion.TrySetException(new MediaUnavailableException(null));
                return;
            }
            player.Position = TimeSpan.FromSeconds(start);
            player.Play();
            timer.Start();
        }
        void Tick(object? sender, EventArgs args)
        {
            double position = Math.Clamp(player.Position.TotalSeconds, start, end);
            if (position >= end)
                Ended(sender, args);
            else
                update(frame, position);
        }
        void Ended(object? sender, EventArgs args)
        {
            timer.Stop();
            player.Pause();
            update(frame, end);
            completion.TrySetResult();
        }
        void Failed(object? sender, ExceptionEventArgs args) =>
            completion.TrySetException(new MediaUnavailableException(args.ErrorException));

        timer.Tick += Tick;
        player.MediaOpened += Opened;
        player.MediaEnded += Ended;
        player.MediaFailed += Failed;
        try
        {
            token.ThrowIfCancellationRequested();
            player.Open(new Uri(source.Path, UriKind.Absolute));
            await completion.Task.WaitAsync(token);
        }
        finally
        {
            timer.Stop();
            player.MediaOpened -= Opened;
            player.MediaEnded -= Ended;
            player.MediaFailed -= Failed;
            player.Close();
        }
    }

    private sealed class MediaUnavailableException(Exception? cause)
        : InvalidOperationException("Windows не смог воспроизвести видео со звуком.", cause);
}
