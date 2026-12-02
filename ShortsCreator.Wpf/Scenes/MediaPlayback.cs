using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShortsCreator.Wpf.Scenes;

internal static class MediaPlayback
{
    public static async Task RunAsync(SourceVideo source, double start, double end,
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
            completion.TrySetException(new InvalidOperationException(
                "Windows не смог воспроизвести это видео со звуком.", args.ErrorException));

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
}
