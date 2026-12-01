using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Mcp;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;
using ShortsCreator.Wpf.Scenes;
using System.Windows;

namespace ShortsCreator.Wpf;

public sealed class StudioShell : ShellViewModelBase
{
    private readonly NavigationItem _settings;

    public StudioShell(ModalHostViewModel modal, EditorSession editor, StudioSettings settings,
        StudioUpdateBanner updates, ToastHostViewModel toasts, DiagnosticsViewModel diagnostics, LogsViewModel logs)
        : base(modal)
    {
        Editor = editor;
        Updates = updates;
        Toasts = toasts;
        Sections.Add(new("Редактор", PackIconLucideKind.Clapperboard, editor, key: "editor") { KeepAlive = true });
        Sections.Add(new("Нейро-нарезка", PackIconLucideKind.Sparkles, new StudioSlot("Нейро-нарезка появится после подключения модуля."), key: "neural"));
        Sections.Add(new("Инструменты", PackIconLucideKind.Wrench, new StudioSlot("Инструменты появятся после подключения модуля."), key: "tools"));
        Sections.Add(new("Диагностика", PackIconLucideKind.Gauge, diagnostics, key: "diagnostics") { StartsGroup = true });
        Sections.Add(new("Журнал", PackIconLucideKind.ScrollText, logs, key: "logs"));
        _settings = new("Настройки", PackIconLucideKind.Settings, settings, key: "settings");
        Selected = Sections[0];
    }

    public EditorSession Editor { get; }
    public StudioUpdateBanner Updates { get; }
    public ToastHostViewModel Toasts { get; }

    protected override IEnumerable<NavigationItem> GetExtraNavigationItems() => [_settings];
    protected override void NavigateToSettings() => Selected = _settings;
}

public sealed class StudioSlot(string message) : ObservableObject
{
    public string Message { get; } = message;
}

public sealed partial class StudioSettings : ObservableObject, IDisposable
{
    private readonly ISettingsStore _settings;

    public StudioSettings(ISettingsStore settings, StudioUpdateSettings updates, McpPreferences mcp)
    {
        _settings = settings;
        Updates = updates;
        Mcp = mcp;
        ThemeManager.Changed += OnThemeChanged;
    }

    public StudioUpdateSettings Updates { get; }
    public McpPreferences Mcp { get; }
    public IReadOnlyCollection<ThemeDefinition> Themes => ThemeManager.Themes;

    public ThemeDefinition Theme
    {
        get => ThemeManager.Current ?? ThemeManager.DefaultDark;
        set
        {
            if (value is null || value == ThemeManager.Current)
                return;
            ThemeManager.Apply(value.Key);
            _settings.SetValue(ThemeManager.SettingsKeyName, value.Key);
        }
    }

    private void OnThemeChanged(object? sender, ThemeDefinition theme) => OnPropertyChanged(nameof(Theme));

    public void Dispose() => ThemeManager.Changed -= OnThemeChanged;

    [RelayCommand]
    private void CopyMcpToken()
    {
        if (Mcp.EffectiveEnabled && !Mcp.TokenMissing)
            Clipboard.SetText(Mcp.EffectiveToken);
    }
}
