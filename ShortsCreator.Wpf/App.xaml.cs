using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Diagnostics;
using KeepShell.Mcp;
using KeepShell.Services;
using KeepShell.Services.Platform;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using KeepShell.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShortsCreator.Wpf.Scenes;
using ShortsCreator.Wpf.Views;
using ShortsCreator.Tools;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ShortsCreator.Wpf;

public partial class App : Application
{
    internal const string Product = "ShortsCreator";
    internal static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Product);

    private readonly CancellationTokenSource _stop = new();
    private ServiceProvider? _services;
    private KeepShellLogging? _logging;
    private ISettingsStore? _settings;
    private StudioStorage? _storage;
    private StudioStorageChange? _storageChange;
    private bool _restart;
    private bool _gallery;

    protected override async void OnStartup(StartupEventArgs e)
    {
        long startup = Stopwatch.GetTimestamp();
        base.OnStartup(e);
        _gallery = e.Args.FirstOrDefault() == "--gallery";
        ShutdownMode = _gallery ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnMainWindowClose;
        try
        {
            RegisterThemes();
            var gallery = _gallery ? StudioGallery.Parse(e.Args.Skip(1)) : null;
            string appDirectory = gallery is null
                ? StudioStorage.ExecutableDirectory(Environment.ProcessPath, AppContext.BaseDirectory)
                : Path.Combine(gallery.Directory, "app");
            _storage = new StudioStorage(gallery?.Directory ?? DataDirectory, appDirectory);
            string directory = gallery?.Directory ?? _storage.DataDirectory;
            Directory.CreateDirectory(directory);
            _logging = KeepShellLogging.Bootstrap(new()
            {
                LogsDirectory = Path.Combine(directory, "logs"),
                FileNamePrefix = "studio-",
            });
            _settings = new SettingsStore(Path.Combine(directory, TomlSettingsFile.PrimaryFileName));

            var themes = new ThemePackLoader(Path.Combine(directory, "themes"), (_, error) =>
                StudioEvents.ActionFailed(_logging.LoggerFactory.CreateLogger<App>(), "Пакет темы пропущен", error.GetType().Name));
            InitializeAppearance(gallery is null ? themes.Restore(_settings) : "dark",
                gallery?.FontScale ?? _settings.GetDouble(StudioSettings.FontScaleKey, FontScaleManager.DefaultScale));
            _services = ConfigureServices(_settings, _logging, directory, themes, appDirectory, _storage);
            MainWindow = _services.GetRequiredService<MainWindow>();
            _settings.WriteFailed += OnSettingsWriteFailed;
            StudioEvents.StartedApp(_services.GetRequiredService<ILogger<App>>(),
                _services.GetRequiredService<IUpdateEnvironment>().CurrentVersion.ToString());

            if (gallery is not null)
            {
                var shell = _services.GetRequiredService<StudioShell>();
                var options = _services.GetRequiredService<McpServerOptions>();
                Shutdown(await GalleryRunner.RunAsync(new StudioGallery(MainWindow, shell, gallery, options.DispatchTimeout), gallery));
                return;
            }

            var updater = _services.GetRequiredService<IUpdateCoordinator>();
            var updateEnvironment = _services.GetRequiredService<IUpdateEnvironment>();
            if (e.Args.Contains(UpdateApplier.FinalizeArgument) && updateEnvironment.Kind == UpdateKind.SingleFile)
                UpdateFinalizer.Run(updateEnvironment.StagingDirectory, updateEnvironment.ExecutablePath,
                    _services.GetRequiredService<ILogger<App>>());

            var monitor = _services.GetRequiredService<PerformanceMonitor>();
            var collector = _services.GetRequiredService<DiagnosticsCollector>();
            void FirstFrame(object? sender, EventArgs args)
            {
                MainWindow.ContentRendered -= FirstFrame;
                monitor.ReportStartup(Stopwatch.GetElapsedTime(startup));
                collector.CaptureMachine(MainWindow);
            }
            MainWindow.ContentRendered += FirstFrame;
            MainWindow.Show();
            _services.GetRequiredService<StudioSystemTheme>();
            _services.GetRequiredService<McpServerHost>().Apply();
            _ = CheckThemesAsync(_services.GetRequiredService<ThemePackUpdateService>(),
                _services.GetRequiredService<ToastHostViewModel>(), _stop.Token);
            var updateSettings = _services.GetRequiredService<IUpdateSettings>();
            await CheckForUpdatesAsync(updater, updateSettings, _settings,
                _services.GetRequiredService<UpdateSettingsKeys>(), _stop.Token);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (_logging is { } logging)
                StudioEvents.StartupFailed(logging.LoggerFactory.CreateLogger<App>(), exception.GetType().Name);
            Console.Error.WriteLine(exception);
            if (!_gallery)
            {
                try { StyledMessageBox.Show("Не удалось запустить студию. Подробности в журнале приложения.", Product); }
                catch (Exception dialogError)
                {
                    Console.Error.WriteLine(dialogError);
                }
            }
            Shutdown(1);
        }
    }

    internal static void InitializeAppearance(string? theme, double fontScale = FontScaleManager.DefaultScale)
    {
        ThemeManager.Apply(ThemeManager.Find(theme) is not null ? theme! : ThemeManager.DefaultDark.Key);
        FontScaleManager.Initialize(fontScale);
        ViewLocator.InstallIntoApplication();
    }

    internal static void RegisterThemes()
    {
        ThemeManager.Register(ThemeManager.DefaultLight);
        ThemeManager.Register(ThemeManager.DefaultDark);
        StudioSystemTheme.Register();
        ThemeManager.RegisterModules(typeof(App).Assembly);
    }

    internal static ServiceProvider ConfigureServices(ISettingsStore settings, KeepShellLogging logging, string directory,
        ThemePackLoader themes, string? applicationDirectory = null, StudioStorage? storage = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton<StudioPreferences>();
        services.AddSingleton(storage ?? new StudioStorage(directory, applicationDirectory ?? AppContext.BaseDirectory));
        services.AddKeepShellLogging(logging);
        services.AddKeepShell();
        services.AddKeepShellToasts();
        services.AddKeepShellDiagnostics(new DiagnosticsOptions { DataDirectory = directory });
        services.AddSingleton<StudioDiagnostics>();
        services.AddSingleton<IDiagnosticsCard>(provider => provider.GetRequiredService<StudioDiagnostics>());
        services.AddSingleton<IDiagnosticsBundleSource>(provider => provider.GetRequiredService<StudioDiagnostics>());
        services.AddSingleton<IDiagnosticsSecretSource, StudioDiagnosticSecrets>();
        services.AddSingleton<IToolProcess, StudioToolProcess>();
        services.AddSingleton(provider => new ToolsSession(new ToolManager(directory),
            new ToolManager(applicationDirectory ?? AppContext.BaseDirectory), settings,
            provider.GetRequiredService<StudioDiagnostics>(), provider.GetRequiredService<IShellLauncher>(),
            provider.GetRequiredService<IClipboardService>()));
        services.AddSingleton(new ErrorReportOptions
        {
            IssueRepo = () => StudioUpdates.Options().RepositorySlug,
            LogFileGlobs = ["studio-*.log"],
        });
        services.AddSingleton<ErrorReportService>();
        services.AddSingleton(_ => BindingErrorSink.Attach());
        services.AddSingleton<LogsViewModel>();
        services.AddSingleton(new SceneLibrary(Path.Combine(directory, "scenes")));
        services.AddSingleton(provider => new EditorSession(
            provider.GetRequiredService<SceneLibrary>(), provider.GetRequiredService<ILogger<EditorSession>>(),
            provider.GetRequiredService<IFilePicker>(), provider.GetRequiredService<IDialogService>(),
            provider.GetRequiredService<ToolsSession>(), provider.GetRequiredService<StudioDiagnostics>(),
            provider.GetRequiredService<IToolProcess>(), provider.GetRequiredService<StudioPreferences>()));
        services.AddSingleton(provider => new NeuralSession(provider.GetRequiredService<ToolsSession>(),
            provider.GetRequiredService<IToolProcess>(),
            provider.GetRequiredService<IFilePicker>(), provider.GetRequiredService<IShellLauncher>(),
            provider.GetRequiredService<EditorSession>(), provider.GetRequiredService<StudioDiagnostics>(),
            provider.GetRequiredService<StudioPreferences>()));
        services.AddSingleton<ThemeSelectionViewModel>();
        services.AddSingleton(themes);
        services.AddSingleton(new ThemePackCatalog(new Uri(
            "https://github.com/TheVSAKeeper/KeepShell.Themes/releases/latest/download/themes.json")));
        services.AddSingleton<ThemePackUpdateService>();
        services.AddSingleton(provider => new ThemePacksViewModel(
            themes, provider.GetRequiredService<ThemeSelectionViewModel>(),
            provider.GetRequiredService<IFilePicker>(), provider.GetRequiredService<ILogger<ThemePacksViewModel>>(),
            provider.GetRequiredService<ThemePackCatalog>(), provider.GetRequiredService<IThemeCatalogWindowService>(),
            provider.GetRequiredService<IDialogService>(), provider.GetRequiredService<IClipboardService>(),
            provider.GetRequiredService<ThemePackUpdateService>(), () => Task.FromResult(
                Current is App app && app.RequestRestart())));
        services.AddSingleton<StudioSystemTheme>();
        services.AddSingleton<StudioShell>();
        services.AddSingleton<StudioSettings>();
        services.AddSingleton<StudioMcpSettings>();
        services.AddSingleton<MainWindow>();

        var version = UpdateEnvironment.ResolveCurrentVersion(typeof(App).Assembly);
        services.AddKeepShellMcp<StudioShell>(new()
        {
            AppName = Product,
            AppVersion = version.ToString(),
            ServerName = Product,
            ShotsDirectory = Path.Combine(directory, "mcp-shots"),
            DiscoveryFilePath = Path.Combine(directory, "mcp-endpoint.json"),
            DiskLogDirectory = Path.Combine(directory, "logs"),
            DiskLogGlobs = ["studio-*.log"],
        });
        StudioUpdates.Register(services, UpdateEnvironment.FromAssembly(typeof(App).Assembly));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static async Task CheckForUpdatesAsync(IUpdateCoordinator coordinator, IUpdateSettings settings,
        ISettingsStore store, UpdateSettingsKeys keys, CancellationToken token)
    {
        coordinator.RestorePending();
        using var timer = new PeriodicTimer(StudioUpdates.TimerPeriod(settings.CheckInterval));
        void ChangeInterval(object? sender, string key)
        {
            if (key == keys.CheckIntervalHours)
                timer.Period = StudioUpdates.TimerPeriod(settings.CheckInterval);
        }
        store.Changed += ChangeInterval;
        try
        {
            do
            {
                if (await coordinator.CheckAsync(manual: false, token) && settings.ApplyMode == UpdateApplyMode.Automatic)
                    await coordinator.DownloadAsync(token);
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        finally { store.Changed -= ChangeInterval; }
    }

    private static async Task CheckThemesAsync(ThemePackUpdateService updates, ToastHostViewModel toasts, CancellationToken token)
    {
        try
        {
            var result = await updates.CheckOnStartupAsync(token);
            if (result.AutoUpdated.Count > 0 && result.RestartRequired)
                toasts.Show("Темы обновлены. Перезапустите студию, чтобы их применить.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    internal bool RequestRestart(StudioStorageChange? change = null)
    {
        if (_gallery || MainWindow is not { } window)
            return false;
        bool closed = false;
        void OnClosed(object? sender, EventArgs args)
        {
            closed = true;
            _restart = true;
            _storageChange = change;
        }

        window.Closed += OnClosed;
        try { window.Close(); }
        finally { window.Closed -= OnClosed; }
        return closed;
    }

    private void OnSettingsWriteFailed(object? sender, SettingsWriteFailedEventArgs e)
    {
        Dispatcher.InvokeAsync(() => _services?.GetService<KeepShell.ViewModels.ToastHostViewModel>()?.Show(
            "Настройки не сохранились. Проверьте доступ к папке приложения."));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        bool copyReady = true;
        if (_storageChange is { Copy: true })
        {
            try { _settings?.Flush(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                copyReady = false;
                ShowStorageError(exception);
            }
        }
        _settings?.Close();
        bool relaunched = false;
        if (!_gallery && _services is not null)
        {
            var environment = _services.GetRequiredService<IUpdateEnvironment>();
            if (environment.Kind == UpdateKind.SingleFile)
            {
                if (_storageChange is null)
                    relaunched = UpdateApplier.TryApplyPending(environment,
                        _services.GetRequiredService<IUpdateRelauncher>(), _services.GetRequiredService<ILogger<App>>());
            }
        }
        _services?.Dispose();
        _logging?.Dispose();
        if (copyReady && _storageChange is { } change)
        {
            try { _storage?.Select(change.UseAppData, change.Copy); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ShowStorageError(exception);
            }
        }
        if (_restart && !relaunched)
            Restart();
        base.OnExit(e);
    }

    private static void ShowStorageError(Exception exception) => MessageBox.Show(
        $"Расположение данных не изменилось. {exception.Message}", Product, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static void Restart()
    {
        try
        {
            if (StudioStorage.RestartInfo(Environment.ProcessPath, typeof(App).Assembly.Location) is { } start)
            {
                using var process = Process.Start(start);
                if (process is not null)
                    return;
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine(exception.Message);
        }
        MessageBox.Show("Откройте студию снова вручную.", Product, MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
