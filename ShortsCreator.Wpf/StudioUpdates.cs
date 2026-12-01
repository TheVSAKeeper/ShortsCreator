using KeepShell.Services.Platform;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using Microsoft.Extensions.DependencyInjection;
using System.Windows;

namespace ShortsCreator.Wpf;

internal static class StudioUpdates
{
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

public sealed class StudioUpdateBanner(IUpdateCoordinator coordinator, IUiDispatcher dispatcher, IShellLauncher launcher)
    : UpdateBannerViewModelBase(coordinator, dispatcher, launcher)
{
    protected override bool SupportsApplyNow => true;

    protected override Task<bool> ConfirmApplyAsync(PendingUpdate pending, CancellationToken cancellationToken)
    {
        bool confirmed = MessageBox.Show(Application.Current.MainWindow,
            "Перезапустить студию для установки обновления?", App.Product,
            MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        if (confirmed)
            Application.Current.Dispatcher.InvokeAsync(() => Application.Current.MainWindow.Close());
        return Task.FromResult(confirmed);
    }
}

public sealed class StudioUpdateSettings(
    IUpdateSettings settings, IUpdateCoordinator coordinator, UpdateOptions options,
    IUpdateEnvironment environment, IUiDispatcher dispatcher)
    : UpdateSettingsSectionViewModelBase(settings, coordinator, options, environment, dispatcher);
