using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Diagnostics;
using KeepShell.Services.Platform;
using ShortsCreator.Tools;
using System.ComponentModel;
using System.IO;

namespace ShortsCreator.Wpf;

public sealed partial class StudioToolRow(ToolStatus initial) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(Path), nameof(InstalledVersion), nameof(LatestVersion),
        nameof(Diagnostic), nameof(CanReveal), nameof(ActionText), nameof(VersionLabel))]
    private ToolStatus _toolStatus = initial;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(Path), nameof(InstalledVersion), nameof(Diagnostic),
        nameof(CanReveal), nameof(ActionText), nameof(VersionLabel))]
    private ToolStatus? _systemTool;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking), nameof(ProgressText), nameof(ProgressPercent), nameof(IsIndeterminate))]
    private ToolProgress? _progress;

    public ToolDescriptor Tool { get; } = initial.Tool;
    public string Name => Tool.DisplayName;
    public string Description => Tool.Id switch
    {
        "ffmpeg" => "Читает видео и звук, готовит предпросмотр и экспортирует клипы.",
        "vlc" => "Дополнительный проигрыватель для проверки видео.",
        "uv" => "Скачивает Python и пакеты для GigaAM.",
        _ => "Распознаёт речь и определяет время слов на компьютере.",
    };

    public string State => ToolStatus.Health switch
    {
        ToolHealth.Ready when ToolStatus.UpdateAvailable => "Есть обновление",
        ToolHealth.Ready when ToolStatus.LatestVersion is not null => "Актуально",
        ToolHealth.Ready => "Установлен",
        _ when SystemTool?.Health == ToolHealth.Ready => "Найден в системе",
        ToolHealth.Incomplete => "Нужна переустановка",
        ToolHealth.Missing => "Не установлен",
        _ => "Ожидает проверки",
    };

    public string ActionText => ToolStatus.Health switch
    {
        ToolHealth.Ready => "Обновить",
        ToolHealth.Incomplete => "Переустановить",
        _ when SystemTool?.Health == ToolHealth.Ready => "Установить копию",
        _ => "Установить",
    };

    public string? InstalledVersion => ToolStatus.InstalledVersion ?? SystemTool?.InstalledVersion;
    public string? LatestVersion => ToolStatus.LatestVersion;
    public string VersionLabel => SystemTool?.Health == ToolHealth.Ready ? "Системная версия" : "Установлено";
    public string? Path => ToolStatus.ExecutablePath ?? SystemTool?.ExecutablePath;
    public bool CanReveal => Path is not null;
    public string? Diagnostic => ToolStatus.Diagnostic ?? SystemTool?.Diagnostic;

    public bool IsWorking => Progress is not null;
    public bool IsIndeterminate => Progress?.DownloadPercent is null;
    public int ProgressPercent => Progress?.DownloadPercent ?? 0;
    public string ProgressText => Progress?.Phase switch
    {
        ToolPhase.Downloading when !IsIndeterminate => $"Скачивание · {ProgressPercent} %",
        ToolPhase.Downloading => "Скачивание…",
        ToolPhase.VerifyingArchive => "Проверка контрольной суммы…",
        ToolPhase.Preparing => "Распаковка архива…",
        ToolPhase.PreparingPython => "Скачивание и установка Python…",
        ToolPhase.InstallingPackages => "Скачивание и установка пакетов Python…",
        ToolPhase.Verifying => "Проверка установленной версии…",
        ToolPhase.Activating => "Подключение новой версии…",
        _ => "Поиск выпуска…",
    };
}

public sealed partial class ToolsSession : ObservableObject
{
    internal const string LocationKey = "tools.location";
    internal const string PortableLocation = "portable";

    private readonly ToolManager _automaticManager;
    private readonly ToolManager _portableManager;
    private readonly ISettingsStore _settings;
    private readonly StudioDiagnostics _diagnostics;
    private readonly IShellLauncher _launcher;
    private readonly IClipboardService _clipboard;
    private CancellationTokenSource? _operation;

    internal ToolsSession(ToolManager automaticManager, ToolManager portableManager, ISettingsStore settings,
        StudioDiagnostics diagnostics, IShellLauncher launcher, IClipboardService clipboard)
    {
        _automaticManager = automaticManager;
        _portableManager = portableManager;
        _settings = settings;
        _diagnostics = diagnostics;
        _launcher = launcher;
        _clipboard = clipboard;
        _portable = settings.GetStringValue(LocationKey) == PortableLocation;
        Items = WellKnownShortsTools.All.Select(tool =>
            new StudioToolRow(new(tool, ToolHealth.None, Path.Combine(ToolsDirectory, tool.Id)))).ToArray();
        _diagnostics.Command = RefreshCommand;
    }

    public IReadOnlyList<StudioToolRow> Items { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Automatic), nameof(ToolsDirectory))]
    private bool _portable;
    [ObservableProperty] private string _status = "Проверка инструментов начнётся при открытии страницы.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCheck))] private bool _busy;
    public bool CanCheck => !Busy;
    public bool Automatic => !Portable;
    public string ToolsDirectory => Manager.ToolsDirectory;
    internal ToolManager Manager => Portable ? _portableManager : _automaticManager;

    internal FfmpegTools ResolveFfmpeg()
    {
        var tool = WellKnownShortsTools.FFmpeg;
        var found = Manager.FindInstalled(tool.Id) ?? (Automatic ? Manager.FindSystemTool(tool.Id) : null);
        if (found is { Companion: { } ffprobe } ffmpeg)
            return new(ffmpeg.Executable, ffprobe);
        string bin = Path.Combine(ToolsDirectory, tool.Id, "bin");
        return new(Path.Combine(bin, "ffmpeg.exe"), Path.Combine(bin, "ffprobe.exe"));
    }

    [RelayCommand]
    private void Cancel() => _operation?.Cancel();

    [RelayCommand]
    private Task UseAutomaticAsync() => ChangeLocationAsync(portable: false);

    [RelayCommand]
    private Task UsePortableAsync() => ChangeLocationAsync(portable: true);

    private Task ChangeLocationAsync(bool portable)
    {
        if (Busy || portable == Portable)
            return Task.CompletedTask;
        Portable = portable;
        _settings.SetValue(LocationKey, portable ? PortableLocation : "automatic");
        foreach (var row in Items)
        {
            row.ToolStatus = new(row.Tool, ToolHealth.None, Path.Combine(ToolsDirectory, row.Tool.Id));
            row.SystemTool = null;
        }
        return RefreshAsync();
    }

    [RelayCommand]
    private void OpenToolsDirectory()
    {
        try
        {
            Directory.CreateDirectory(ToolsDirectory);
            if (_launcher.Reveal(ToolsDirectory))
                return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = "Не удалось создать папку инструментов. Проверьте права на запись.";
            return;
        }
        Status = "Не удалось открыть папку инструментов.";
    }

    [RelayCommand]
    private void OpenPath(StudioToolRow? row)
    {
        if (row?.Path is { } path && !_launcher.Reveal(path))
            Status = "Не удалось открыть папку инструмента.";
    }

    [RelayCommand]
    private void CopyPath(StudioToolRow? row)
    {
        if (row?.Path is { } path)
            Status = _clipboard.TrySetText(path) ? "Путь скопирован." : "Не удалось скопировать путь.";
    }

    [RelayCommand]
    private Task RefreshAsync() => CheckAsync(checkReleases: false);

    [RelayCommand]
    private Task CheckReleasesAsync() => CheckAsync(checkReleases: true);

    private Task CheckAsync(bool checkReleases) => RunAsync(
        checkReleases ? "Проверка обновлений" : "Проверка установок",
        async token =>
        {
            var result = checkReleases ? await Manager.CheckAsync(token) : await Manager.GetDiagnosticsAsync(token);
            await ApplyCatalogAsync(result.Tools, token);
            return Items.All(row => row.Diagnostic is null);
        });

    [RelayCommand]
    private Task MaintainToolAsync(StudioToolRow? row) =>
        row is null ? Task.CompletedTask : MaintainAsync([row]);

    [RelayCommand]
    private Task MaintainAllAsync() => MaintainAsync(Items);

    private Task MaintainAsync(IReadOnlyList<StudioToolRow> rows) => RunAsync(
        rows.Count == 1 ? $"Подготовка {rows[0].Name}" : "Установка и обновление инструментов",
        async token =>
        {
            var results = new Dictionary<ToolDescriptor, ToolStatus>();
            try
            {
                foreach (var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    var progress = new Progress<ToolProgress>(value =>
                    {
                        if (_operation?.Token != token || token.IsCancellationRequested || results.ContainsKey(row.Tool))
                            return;
                        ShowProgress(value);
                    });
                    ShowProgress(new(row.Tool, ToolPhase.CheckingRelease));
                    var result = row.ToolStatus.Health == ToolHealth.Ready
                        ? await Manager.UpdateAsync(row.Tool.Id, progress, token)
                        : await Manager.InstallAsync(row.Tool.Id, progress, token);
                    results.Add(row.Tool, result);
                    row.ToolStatus = result;
                    if (result.Health == ToolHealth.Ready)
                        row.SystemTool = null;
                    foreach (var item in Items)
                        item.Progress = null;
                    Status = "Проверка результата…";
                    PublishDiagnostics();
                }
                await ReconcileAsync(results, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                foreach (var row in Items)
                    row.Progress = null;
                await ReconcileAsync(results, CancellationToken.None);
                throw;
            }
            return rows.All(row => row.Diagnostic is null && row.ToolStatus.Health == ToolHealth.Ready);
        });

    private async Task ReconcileAsync(IReadOnlyDictionary<ToolDescriptor, ToolStatus> results, CancellationToken token)
    {
        var catalog = await Manager.GetDiagnosticsAsync(token);
        await ApplyCatalogAsync(catalog.Tools.Select(tool =>
            results.TryGetValue(tool.Tool, out var result) && result.Health == tool.Health
                && result.InstalledVersion == tool.InstalledVersion ? result : tool), token);
    }

    private void ShowProgress(ToolProgress progress)
    {
        foreach (var row in Items)
        {
            if (row.Tool == progress.Tool)
            {
                row.Progress = progress;
                Status = $"{row.Name} · {row.ProgressText}";
            }
            else
                row.Progress = null;
        }
    }

    private async Task RunAsync(string name, Func<CancellationToken, Task<bool>> run)
    {
        if (Busy)
            return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        Busy = true;
        var operation = _diagnostics.Start(name);
        Status = $"{name}…";
        try
        {
            bool succeeded = await run(cancellation.Token);
            Status = succeeded ? "Состояние инструментов обновлено." : "Подробности операции указаны на карточках.";
            _diagnostics.Complete(operation, succeeded ? StudioOutcome.Succeeded : StudioOutcome.Failed, Status);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Status = "Операция отменена.";
            _diagnostics.Complete(operation, StudioOutcome.Cancelled);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or Win32Exception or InvalidOperationException)
        {
            Status = "Операция не завершилась. Проверьте доступ к папке инструментов и откройте диагностику.";
            _diagnostics.Complete(operation, StudioOutcome.Failed, exception.GetType().Name);
        }
        finally
        {
            _operation = null;
            foreach (var row in Items)
                row.Progress = null;
            Busy = false;
        }
    }

    private async Task ApplyCatalogAsync(IEnumerable<ToolStatus> catalog, CancellationToken token)
    {
        var statuses = await Task.WhenAll(catalog.Select(async managed =>
            (Managed: managed, System: Automatic ? await Manager.InspectSystemToolAsync(managed, token) : null)));
        foreach (var (managed, system) in statuses)
        {
            var row = Items.Single(item => item.Tool == managed.Tool);
            row.ToolStatus = managed;
            row.SystemTool = system;
        }
        PublishDiagnostics();
    }

    private void PublishDiagnostics() => _diagnostics.SetTools(Items.Select(row => new DiagnosticsCardRow(row.Name,
        row.InstalledVersion is { } version ? $"{row.State} · {version}" : row.State)).ToArray(),
        Items.Any(row => row.ToolStatus.Health != ToolHealth.Ready && row.SystemTool?.Health != ToolHealth.Ready));
}
