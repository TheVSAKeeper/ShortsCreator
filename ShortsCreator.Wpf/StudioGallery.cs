using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using KeepShell.Views.Controls;
using ShortsCreator.Tools;
using ShortsCreator.Wpf.Views;
using System.IO;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ShortsCreator.Wpf;

internal sealed class StudioGallery(Window window, StudioShell shell, GalleryArguments arguments, TimeSpan mcpDispatchTimeout) : IGalleryHost
{
    private static readonly string[] Pages =
        ["editor-empty", "editor", "editor-caption", "editor-profile", "settings", "settings-startup", "settings-editor",
            "settings-neural", "settings-tools", "settings-storage", "settings-storage-paths", "settings-search", "settings-updates",
            "settings-access", "settings-access-connection", "settings-access-error", "settings-dialog", "neural", "neural-results",
            "tools", "tools-progress", "diagnostics", "logs"];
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
                "settings-startup" => "startup",
                "settings-editor" or "settings-search" => "editor",
                "settings-neural" => "neural",
                "settings-tools" => "tools",
                "settings-storage" => "storage",
                "settings-storage-paths" => "storage/paths",
                "settings-access" or "settings-access-error" => "access",
                "settings-access-connection" => "access/connection",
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
        if (item.Name is "settings-access-connection" or "settings-access-error")
            return await CaptureMcpAsync(context, item.Name, item.Name == "settings-access-error");
        if (item.Name == "settings-search")
        {
            var sections = shell.Settings.Sections;
            if (ViewCapture.Find(window, "SettingsNavigation") is not SettingsRail rail)
                throw new InvalidOperationException("Поиск настроек не найден.");
            rail.SearchText = "Папка экспорта";
            try
            {
                if (sections.SelectedPath != "editor/export")
                    throw new InvalidOperationException("Поиск не нашёл папку экспорта.");
                await context.SettleAsync();
                await ScrollSettingsAsync();
                return context.Save(item.Name);
            }
            finally { rail.SearchText = ""; }
        }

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
        if (item.Name == "settings-storage-paths")
            await ScrollSettingsAsync();
        return context.Save(item.Name);
    }

    private async Task ScrollSettingsAsync()
    {
        DependencyObject? current = ViewCapture.Find(window, "SettingsNavigation");
        while (current is not null and not StudioSettingsView)
            current = VisualTreeHelper.GetParent(current);
        if (current is not StudioSettingsView settings)
            throw new InvalidOperationException("Страница настроек не найдена.");
        settings.ScrollToSelection();
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
    }

    private async Task<GalleryShot> CaptureMcpAsync(GalleryContext context, string name, bool occupyPort)
    {
        var mcp = shell.Settings.Mcp;
        var preferences = mcp.Preferences;
        var host = mcp.Host;
        int previousPort = preferences.Port;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        preferences.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (!occupyPort)
            listener.Stop();
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object? sender, PropertyChangedEventArgs args)
        {
            if (!host.IsStarting && (host.Endpoint is not null || host.LastError is not null))
                applied.TrySetResult();
        }
        host.PropertyChanged += Observe;
        try
        {
            preferences.Enabled = true;
            await applied.Task.WaitAsync(mcpDispatchTimeout);
            if (occupyPort != (host.LastError is not null))
                throw new InvalidOperationException("Сервер MCP пришёл в неожиданное состояние.");
            if (host.Endpoint is { } address)
                await VerifyMcpAsync(mcp, address);
            await context.SettleAsync();
            using var timeout = new CancellationTokenSource(mcpDispatchTimeout);
            while (host.IsStarting || (occupyPort ? host.LastError is null : host.Endpoint is null))
            {
                timeout.Token.ThrowIfCancellationRequested();
                await context.SettleAsync();
            }
            if (!occupyPort)
                await ScrollSettingsAsync();
            return context.Save(name);
        }
        finally
        {
            host.PropertyChanged -= Observe;
            preferences.Enabled = false;
            await host.StopAsync();
            preferences.Port = previousPort;
        }
    }

    private static async Task VerifyMcpAsync(StudioMcpSettings mcp, string address)
    {
        string previous = mcp.Preferences.EffectiveToken;
        mcp.Preferences.RegenerateToken();
        string token = mcp.Preferences.EffectiveToken;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var rejected = await InitializeAsync(previous);
        using var accepted = await InitializeAsync(token);
        if (rejected.StatusCode != HttpStatusCode.Unauthorized || !accepted.IsSuccessStatusCode ||
            token.Length == 0 || mcp.Preview.Contains(token, StringComparison.Ordinal))
            throw new InvalidOperationException("Не прошла проверка авторизации или скрытия токена MCP.");

        async Task<HttpResponseMessage> InitializeAsync(string bearer)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            request.Content = new StringContent("""
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"gallery","version":"1.0"}}}
                """, Encoding.UTF8, "application/json");
            return await client.SendAsync(request);
        }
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
