using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Diagnostics;
using KeepShell.Mcp;
using KeepShell.Services;
using KeepShell.Services.Platform;
using KeepShell.Updates;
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
            string directory = gallery?.Directory ?? DataDirectory;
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
            _services = ConfigureServices(_settings, _logging, directory, themes,
                gallery is null ? AppContext.BaseDirectory : Path.Combine(directory, "app"));
            MainWindow = _services.GetRequiredService<MainWindow>();
            _settings.WriteFailed += OnSettingsWriteFailed;
            StudioEvents.StartedApp(_services.GetRequiredService<ILogger<App>>(),
                _services.GetRequiredService<IUpdateEnvironment>().CurrentVersion.ToString());

            if (gallery is not null)
            {
                var shell = _services.GetRequiredService<StudioShell>();
                Shutdown(await GalleryRunner.RunAsync(new StudioGallery(MainWindow, shell, gallery), gallery));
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
            _services.GetRequiredService<McpPreferences>().ApplyRuntimeOverrides(allowMutations: false);
            _services.GetRequiredService<McpServerHost>().Apply();
            var updateSettings = _services.GetRequiredService<IUpdateSettings>();
            await CheckForUpdatesAsync(updater, updateSettings, _stop.Token);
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
        ThemePackLoader themes, string? applicationDirectory = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(settings);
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
            provider.GetRequiredService<IToolProcess>()));
        services.AddSingleton(provider => new NeuralSession(provider.GetRequiredService<ToolsSession>(),
            provider.GetRequiredService<IToolProcess>(),
            provider.GetRequiredService<IFilePicker>(), provider.GetRequiredService<IShellLauncher>(),
            provider.GetRequiredService<EditorSession>(), provider.GetRequiredService<StudioDiagnostics>()));
        services.AddSingleton<ThemeSelectionViewModel>();
        services.AddSingleton(themes);
        services.AddSingleton<ThemePacksViewModel>();
        services.AddSingleton<StudioSystemTheme>();
        services.AddSingleton<StudioShell>();
        services.AddSingleton<StudioSettings>();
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

    private async Task CheckForUpdatesAsync(IUpdateCoordinator coordinator, IUpdateSettings settings, CancellationToken token)
    {
        coordinator.RestorePending();
        if (!coordinator.IsUpdatable)
            return;
        while (!token.IsCancellationRequested)
        {
            if (await coordinator.CheckAsync(manual: false, token) && settings.ApplyMode == UpdateApplyMode.Automatic)
                await coordinator.DownloadAsync(token);
            await Task.Delay(settings.CheckInterval, token);
        }
    }

    private void OnSettingsWriteFailed(object? sender, SettingsWriteFailedEventArgs e)
    {
        Dispatcher.InvokeAsync(() => _services?.GetService<KeepShell.ViewModels.ToastHostViewModel>()?.Show(
            "Настройки не сохранились. Проверьте доступ к папке приложения."));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        _settings?.Close();
        if (!_gallery && _services is not null)
        {
            var environment = _services.GetRequiredService<IUpdateEnvironment>();
            if (environment.Kind == UpdateKind.SingleFile)
                UpdateApplier.TryApplyPending(environment, _services.GetRequiredService<IUpdateRelauncher>(),
                    _services.GetRequiredService<ILogger<App>>());
        }
        _services?.Dispose();
        _logging?.Dispose();
        base.OnExit(e);
    }
}
