using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using ShortsCreator.Tools;
using ShortsCreator.Wpf.Views;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShortsCreator.Wpf;

internal sealed class StudioGallery(Window window, StudioShell shell, GalleryArguments arguments) : IGalleryHost
{
    private static readonly string[] Pages =
        ["editor-empty", "editor", "editor-caption", "editor-profile", "settings", "settings-updates",
            "settings-access", "settings-dialog", "neural", "neural-results", "tools", "tools-progress", "diagnostics", "logs"];
    private static readonly string[] Themes = ["dark", "light", "tarkov"];

    public string AppName => App.Product;
    public string AppVersion => typeof(App).Assembly.GetName().Version!.ToString(3);
    public Window Window => window;
    public IReadOnlyList<GalleryCase> Cases { get; } = arguments.Pages.Select(page => new GalleryCase(GalleryCase.PageKind, page)).ToArray();

    internal static GalleryArguments Parse(IEnumerable<string> args)
    {
        var settings = GalleryArguments.Parse(args, new()
        {
            Directory = Path.Combine("artifacts", "gallery"),
            Themes = Themes,
            Width = 1360,
            Height = 870,
        }, (requested, unknown) =>
        {
            foreach (var key in requested.Where(key => !Pages.Contains(key, StringComparer.OrdinalIgnoreCase)))
                unknown.Add(key);
            return requested.Count == 0 ? Pages : Pages.Where(page => requested.Contains(page, StringComparer.OrdinalIgnoreCase)).ToArray();
        });
        if (settings.Pages.Count == 0 || settings.Unknown.Count != 0)
            throw new ArgumentException($"Неизвестные параметры галереи: {string.Join(", ", settings.Unknown)}.");
        return settings;
    }

    public async Task ArrangeAsync()
    {
        foreach (var theme in arguments.Themes)
            if (ThemeManager.Find(theme) is null)
                throw new ArgumentException($"Тема «{theme}» недоступна.");
        shell.Editor.LoadSample(false);
        await shell.Tools.RefreshCommand.ExecuteAsync(null);
    }

    public async Task<GalleryShot> CaptureAsync(GalleryCase item, GalleryContext context)
    {
        string page = item.Name.StartsWith("editor", StringComparison.Ordinal) ? "editor"
            : item.Name.StartsWith("settings", StringComparison.Ordinal) ? "settings"
            : item.Name.StartsWith("neural", StringComparison.Ordinal) ? "neural"
            : item.Name.StartsWith("tools", StringComparison.Ordinal) ? "tools" : item.Name;
        if (page == "editor")
            shell.Editor.LoadSample(item.Name != "editor-empty");
        if (!shell.NavigateByKey(page))
            throw new InvalidOperationException($"Страница «{page}» недоступна.");
        if (page == "settings")
            shell.Settings.Sections.Restore(item.Name switch
            {
                "settings-updates" or "settings-dialog" => "updates",
                "settings-access" => "access",
                _ => "appearance",
            });
        if (item.Name == "neural-results")
            shell.Neural.LoadSample();
        else if (item.Name == "neural")
        {
            shell.Neural.Clips = [];
            shell.Neural.Selected = null;
            shell.Neural.ShowInputs = true;
            shell.Neural.Status = "Выберите запись, провайдера и папку для клипов.";
        }

        await context.SettleAsync();
        if (item.Name == "tools-progress")
            return await CaptureToolsProgressAsync(context, item.Name);

        if (item.Name == "settings-dialog")
        {
            var prompt = shell.Modal.ShowAsync(new StudioPrompt("Установка обновления",
                "Версия 0.2.0 готова. Студия закроется, установит обновление и откроется снова.",
                "Перезапустить", "Позже"));
            await context.SettleAsync();
            var shot = context.Save(item.Name);
            shell.Modal.RequestCancel();
            await prompt;
            return shot;
        }
        if (page == "editor" && ViewCapture.Find(window, "Preview") is FrameworkElement preview)
        {
            DependencyObject ancestor = preview;
            while (ancestor is not EditorView && VisualTreeHelper.GetParent(ancestor) is { } parent)
                ancestor = parent;
            if (ancestor is not EditorView editor)
                throw new InvalidOperationException("Панель редактора не найдена.");
            editor.SelectInspectorTab(item.Name switch { "editor-caption" => 1, "editor-profile" => 2, _ => 0 });
            await context.SettleAsync();
        }
        return context.Save(item.Name);
    }

    private async Task<GalleryShot> CaptureToolsProgressAsync(GalleryContext context, string name)
    {
        var tools = shell.Tools;
        bool wasPortable = tools.Portable;
        string previousStatus = tools.Status;
        await tools.UsePortableCommand.ExecuteAsync(null);
        var ffmpeg = tools.Items[0];
        var vlc = tools.Items[1];
        var ffmpegStatus = ffmpeg.ToolStatus;
        var vlcStatus = vlc.ToolStatus;
        try
        {
            ffmpeg.ToolStatus = ffmpegStatus with
            {
                Health = ToolHealth.Ready,
                InstalledVersion = "7.1.1",
                LatestVersion = "8.0.1",
                UpdateAvailable = true,
                ExecutablePath = Path.Combine(ffmpegStatus.InstallationDirectory, "bin", "ffmpeg.exe"),
            };
            ffmpeg.Progress = new(ffmpeg.Tool, ToolPhase.Downloading, 42);
            vlc.ToolStatus = vlcStatus with
            {
                Health = ToolHealth.Incomplete,
                Diagnostic = "Не найдены библиотеки VLC. Переустановите инструмент.",
            };
            tools.Busy = true;
            tools.Status = $"{ffmpeg.Name} · {ffmpeg.ProgressText}";
            await context.SettleAsync();
            return context.Save(name);
        }
        finally
        {
            ffmpeg.Progress = null;
            ffmpeg.ToolStatus = ffmpegStatus;
            vlc.ToolStatus = vlcStatus;
            tools.Busy = false;
            if (!wasPortable)
                await tools.UseAutomaticCommand.ExecuteAsync(null);
            tools.Status = previousStatus;
        }
    }

    internal static BitmapSource DemoFrame()
    {
        const int width = 560, height = 315;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(92, 111, 125), Color.FromRgb(20, 33, 40), 85),
                null, new(0, 0, width, height));
            for (int i = 0; i < 13; i++)
            {
                double x = i * 44;
                var building = new Rect(x, 100 + (i * 13) % 70, 38, 158 - (i * 13) % 70);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)(34 + i * 3), (byte)(48 + i * 3), 59)),
                    null, building);
                for (int row = 0; row < 6; row++)
                    dc.DrawRectangle(Brushes.DarkSlateGray, null, new(x + 7, building.Y + 5 + row * 11, 24, 4));
            }
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(41, 47, 42), Color.FromRgb(65, 75, 54), 45),
                null, new(0, 248, width, 67));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(110, 82, 67)), null, new(14, 183, 64, 53));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(219, 174, 133)), null, new(46, 202), 13, 15);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(54, 53, 65)), null, new(46, 230), 22, 14);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(41, 52, 48)), null, new(166, 0, 263, 29));
            for (int i = 0; i < 10; i++)
                dc.DrawRectangle(null, new Pen(Brushes.SlateGray, 1), new(172 + 24 * i, 3, 21, 21));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }
}
