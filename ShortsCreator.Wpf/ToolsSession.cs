using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Diagnostics;
using ShortsCreator.Core;
using ShortsCreator.Tools;
using System.ComponentModel;
using System.IO;

namespace ShortsCreator.Wpf;

public sealed record StudioToolRow(ToolStatus ToolStatus, string State)
{
    public string Name => ToolStatus.Tool.DisplayName;
    public string? InstalledVersion => ToolStatus.InstalledVersion;
    public string? LatestVersion => ToolStatus.LatestVersion;
    public string? Diagnostic => ToolStatus.Diagnostic;
}

public sealed partial class ToolsSession : ObservableObject
{
    private readonly ToolManager _manager;
    private readonly StudioDiagnostics _diagnostics;
    private readonly IToolProcess _process;

    internal ToolsSession(ToolManager manager, StudioDiagnostics diagnostics, IToolProcess process)
    {
        _manager = manager;
        _diagnostics = diagnostics;
        _process = process;
        _items = Rows(WellKnownShortsTools.All.Select(tool => new ToolStatus(tool, ToolHealth.None, "")).ToArray());
        _selected = _items.FirstOrDefault();
        _diagnostics.Command = RefreshCommand;
    }

    [ObservableProperty] private IReadOnlyList<StudioToolRow> _items;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstall)), NotifyPropertyChangedFor(nameof(CanUpdate))]
    private StudioToolRow? _selected;
    [ObservableProperty] private string _status = "Проверьте доступность инструментов перед монтажом или нейро-нарезкой.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstall)), NotifyPropertyChangedFor(nameof(CanUpdate)),
        NotifyPropertyChangedFor(nameof(CanCheck))]
    private bool _busy;

    public bool CanInstall => !Busy && Selected is { ToolStatus.Health: not ToolHealth.Ready };
    public bool CanUpdate => !Busy && Selected is { ToolStatus.Health: ToolHealth.Ready };
    public bool CanCheck => !Busy;

    internal FfmpegTools ResolveFfmpeg() =>
        _manager.FindInstalled(WellKnownShortsTools.FFmpeg.Id) is { Companion: { } ffprobe } portable
            ? new(portable.Executable, ffprobe) : new();

    [RelayCommand]
    private void Cancel()
    {
        RefreshCommand.Cancel();
        CheckReleasesCommand.Cancel();
        InstallCommand.Cancel();
        UpdateCommand.Cancel();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private Task RefreshAsync(CancellationToken token) => CheckAsync(checkReleases: false, token);

    [RelayCommand(IncludeCancelCommand = true)]
    private Task CheckReleasesAsync(CancellationToken token) => CheckAsync(checkReleases: true, token);

    private Task CheckAsync(bool checkReleases, CancellationToken token) => RunAsync(
        checkReleases ? "Проверка обновлений инструментов" : "Проверка инструментов",
        async (progress, cancellation) =>
        {
            var result = checkReleases ? await _manager.CheckAsync(cancellation) : await _manager.GetDiagnosticsAsync(cancellation);
            await ApplyCatalogAsync(result.Tools, cancellation);
            return result.Tools.All(tool => tool.Succeeded);
        }, token);

    [RelayCommand(IncludeCancelCommand = true)]
    private Task InstallAsync(CancellationToken token) => ChangeAsync(update: false, token);

    [RelayCommand(IncludeCancelCommand = true)]
    private Task UpdateAsync(CancellationToken token) => ChangeAsync(update: true, token);

    private Task ChangeAsync(bool update, CancellationToken token)
    {
        if (Selected is not { } target || !(update ? CanUpdate : CanInstall))
            return Task.CompletedTask;
        return RunAsync(update ? $"Обновление {target.Name}" : $"Установка {target.Name}", async (progress, cancellation) =>
        {
            string id = target.ToolStatus.Tool.Id;
            var result = update ? await _manager.UpdateAsync(id, progress, cancellation)
                : await _manager.InstallAsync(id, progress, cancellation);
            var catalog = await _manager.GetDiagnosticsAsync(cancellation);
            await ApplyCatalogAsync(catalog.Tools.Select(tool => tool.Tool.Id == id ? result : tool).ToArray(), cancellation);
            return result.Succeeded;
        }, token);
    }

    private async Task RunAsync(string name, Func<IProgress<ToolPhase>, CancellationToken, Task<bool>> run,
        CancellationToken token)
    {
        if (Busy)
            return;
        Busy = true;
        var operation = _diagnostics.Start(name);
        Status = $"{name}…";
        var progress = new Progress<ToolPhase>(phase =>
        {
            if (Busy)
                Status = phase switch
                {
                    ToolPhase.CheckingRelease => "Ищу подходящую версию…",
                    ToolPhase.Downloading => "Загружаю файлы…",
                    ToolPhase.Preparing => "Распаковываю и настраиваю…",
                    ToolPhase.Verifying => "Проверяю установку…",
                    ToolPhase.Activating => "Подключаю новую версию…",
                    _ => Status,
                };
        });
        try
        {
            bool succeeded = await run(progress, token);
            Status = succeeded ? "Список инструментов обновлён." : "Часть инструментов требует внимания. Проверьте строки списка.";
            _diagnostics.Complete(operation, succeeded ? StudioOutcome.Succeeded : StudioOutcome.Failed,
                succeeded ? $"Инструментов: {Items.Count}" : "Проверьте результаты на странице «Инструменты»");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status = "Операция отменена.";
            _diagnostics.Complete(operation, StudioOutcome.Cancelled);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or Win32Exception or InvalidOperationException)
        {
            Status = "Операция не завершилась. Откройте диагностику для подробностей.";
            _diagnostics.Complete(operation, StudioOutcome.Failed, exception.GetType().Name);
        }
        finally { Busy = false; }
    }

    private async Task ApplyCatalogAsync(IReadOnlyList<ToolStatus> catalog, CancellationToken token)
    {
        string? systemFfmpeg = null;
        if (catalog.First(tool => tool.Tool == WellKnownShortsTools.FFmpeg).Health != ToolHealth.Ready)
            systemFfmpeg = await SystemFfmpegVersionAsync(token);
        string? selection = Selected?.ToolStatus.Tool.Id;
        Items = Rows(catalog, systemFfmpeg);
        Selected = Items.FirstOrDefault(item => item.ToolStatus.Tool.Id == selection) ?? Items.FirstOrDefault();
        _diagnostics.SetTools(Items.Select(item => new DiagnosticsCardRow(item.Name,
                item.InstalledVersion is { } version ? $"{item.State} · {version}" : item.State)).ToArray(),
            catalog.Any(tool => tool.Health != ToolHealth.Ready && !(tool.Tool == WellKnownShortsTools.FFmpeg && systemFfmpeg is not null)));
    }

    private async Task<string?> SystemFfmpegVersionAsync(CancellationToken token)
    {
        try
        {
            var ffmpeg = await _process.RunAsync(new("ffmpeg", ["-version"]), token);
            var ffprobe = await _process.RunAsync(new("ffprobe", ["-version"]), token);
            return ffmpeg.ExitCode == 0 && ffprobe.ExitCode == 0
                ? ffmpeg.StandardOutput.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(2).FirstOrDefault() : null;
        }
        catch (Win32Exception) { return null; }
    }

    private static IReadOnlyList<StudioToolRow> Rows(IReadOnlyList<ToolStatus> items, string? systemFfmpeg = null) =>
        items.Select(tool =>
        {
            if (tool.Tool == WellKnownShortsTools.FFmpeg && tool.Health != ToolHealth.Ready && systemFfmpeg is not null)
                return new StudioToolRow(tool with { InstalledVersion = systemFfmpeg }, "Из PATH");
            string state = tool.Health switch
            {
                ToolHealth.Ready => tool.UpdateAvailable ? "Доступно обновление" : "Установлен",
                ToolHealth.Missing => "Не установлен",
                ToolHealth.Incomplete => "Установка неполная",
                _ => "Ещё не проверялся",
            };
            return new StudioToolRow(tool, state);
        }).ToArray();
}
