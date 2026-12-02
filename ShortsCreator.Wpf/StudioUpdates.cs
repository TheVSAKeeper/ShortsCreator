using KeepShell.Services.Platform;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Services;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using Microsoft.Extensions.DependencyInjection;
using ShortsCreator.Wpf.Views;

namespace ShortsCreator.Wpf;

internal static class StudioUpdates
{
    private static readonly TimeSpan MaximumTimerPeriod = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    internal static TimeSpan TimerPeriod(TimeSpan interval) =>
        interval > MaximumTimerPeriod ? MaximumTimerPeriod : interval;

    internal static UpdateOptions Options() => new()
    {
        RepositorySlug = UpdateEnvironment.ResolveRepositorySlug("TheVSAKeeper/ShortsCreator", typeof(App).Assembly),
        UserAgent = App.Product,
        Check = new()
        {
            AssetNaming = new()
            {
                ProductPrefix = "ShortsCreator-v",
                IncludeArchitecture = true,
                Extensions = [".exe", ".zip"],
            },
            ChecksumsAssetName = "SHA256SUMS.txt",
        },
    };

    internal static void Register(IServiceCollection services, IUpdateEnvironment environment)
    {
        services.AddKeepShellUpdates(environment, Options(), UpdateDeliveryMode.SingleFileSwap);
        services.AddKeepShellUpdateSettings();
        services.AddSingleton<StudioUpdateBanner>();
        services.AddSingleton<StudioUpdateSettings>();
    }
}

public sealed partial class StudioUpdateBanner : UpdateBannerViewModelBase
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IShellLauncher _launcher;
    private readonly IDialogService _dialogs;

    public StudioUpdateBanner(IUpdateCoordinator coordinator, IUiDispatcher dispatcher, IShellLauncher launcher,
        IDialogService dialogs) : base(coordinator, dispatcher, launcher)
    {
        _dispatcher = dispatcher;
        _launcher = launcher;
        _dialogs = dialogs;
    }

    protected override bool SupportsApplyNow => true;
    internal event EventHandler? RestartRequested;

    protected override async Task<bool> ConfirmApplyAsync(PendingUpdate pending, CancellationToken cancellationToken)
    {
        bool confirmed = await _dialogs.ShowAsync(new StudioPrompt("Установка обновления",
            $"Версия {pending.Version} готова. Студия закроется, установит обновление и откроется снова.",
            "Перезапустить", "Позже"));
        if (confirmed && !cancellationToken.IsCancellationRequested)
            _dispatcher.Invoke(() => RestartRequested?.Invoke(this, EventArgs.Empty));
        return confirmed;
    }

    protected override async Task ShowNotesAsync(UpdateCandidate candidate, CancellationToken cancellationToken)
    {
        string notes = string.IsNullOrWhiteSpace(candidate.Notes) ? "Описание выпуска доступно на GitHub." : candidate.Notes;
        if (await _dialogs.ShowAsync(new StudioPrompt($"Что изменилось в версии {candidate.Version}",
            notes, "Открыть выпуск", "Закрыть")) && !cancellationToken.IsCancellationRequested)
            _launcher.Open(candidate.NotesUrl);
    }

    [RelayCommand]
    private void CancelLoading() => CancelDownload();
}

public sealed class StudioUpdateSettings(
    IUpdateSettings settings, IUpdateCoordinator coordinator, UpdateOptions options,
    IUpdateEnvironment environment, IUiDispatcher dispatcher)
    : UpdateSettingsSectionViewModelBase(settings, coordinator, options, environment, dispatcher)
{
    private readonly UpdateOptions _defaults = options;

    public Version CurrentVersion => Environment.CurrentVersion;
    public bool CanCheck => IsUpdatable && !IsChecking && !IsDownloading;

    internal void ResetField(string field)
    {
        switch (field)
        {
            case "update-auto": AutomaticCheckEnabled = _defaults.AutomaticCheckEnabled; break;
            case "update-interval": CheckIntervalHours = _defaults.CheckInterval.TotalHours; break;
            case "update-mode": ApplyMode = _defaults.ApplyMode; break;
            case "update-runtime": AllowFrameworkDependentUpdate = _defaults.AllowFrameworkDependentUpdate; break;
            case "update-repository": RepositoryOverride = ""; break;
            case "update-skipped": ResetSkippedCommand.Execute(null); break;
        }
    }

    public string StatusText => !IsUpdatable ? IsFrameworkDependentBuild
        ? "Разрешите обновления для сборок с установленной средой .NET."
        : "Проверка обновлений доступна в однофайловой сборке." : Stage switch
    {
        UpdateStage.Checking => "Проверяем наличие новой версии…",
        UpdateStage.Available => $"Доступна версия {Candidate?.Version}.",
        UpdateStage.Downloading => $"Загружается версия {Candidate?.Version} · {Progress}%",
        UpdateStage.ReadyToApply => $"Версия {Pending?.Version} готова к установке при закрытии.",
        UpdateStage.Failed => "Не удалось обновить студию.",
        _ => Settings.LastCheckUtc is null ? "Проверьте наличие новой версии." :
            "Нет обновлений, требующих действий.",
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Stage) or nameof(Candidate) or nameof(Pending) or nameof(Progress) or
            nameof(LastCheckText) or nameof(IsUpdatable))
            OnPropertyChanged(nameof(StatusText));
        if (e.PropertyName is nameof(IsChecking) or nameof(IsDownloading) or nameof(IsUpdatable))
            OnPropertyChanged(nameof(CanCheck));
    }
}
