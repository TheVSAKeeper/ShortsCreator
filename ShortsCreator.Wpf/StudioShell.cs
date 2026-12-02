using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Mcp;
using KeepShell.Services.Platform;
using KeepShell.Updates;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;
using ShortsCreator.Wpf.Scenes;

namespace ShortsCreator.Wpf;

public sealed class StudioShell : ShellViewModelBase
{
    private readonly NavigationItem _settings;

    public StudioShell(ModalHostViewModel modal, EditorSession editor, StudioSettings settings,
        StudioUpdateBanner updates, ToastHostViewModel toasts, DiagnosticsViewModel diagnostics, LogsViewModel logs,
        IUpdateEnvironment environment, ToolsSession tools, NeuralSession neural)
        : base(modal)
    {
        Editor = editor;
        Updates = updates;
        Toasts = toasts;
        Settings = settings;
        CurrentVersion = $"v{environment.CurrentVersion}";
        Tools = tools;
        Neural = neural;
        Sections.Add(new("Редактор", PackIconLucideKind.Clapperboard, editor, key: "editor") { KeepAlive = true });
        Sections.Add(new("Нейро-нарезка", PackIconLucideKind.Sparkles, neural, key: "neural") { KeepAlive = true });
        Sections.Add(new("Инструменты", PackIconLucideKind.Wrench, tools, key: "tools") { KeepAlive = true });
        Sections.Add(new("Диагностика", PackIconLucideKind.Gauge, diagnostics, key: "diagnostics") { StartsGroup = true });
        Sections.Add(new("Журнал", PackIconLucideKind.ScrollText, logs, key: "logs"));
        _settings = new("Настройки", PackIconLucideKind.Settings, settings, key: "settings");
        Selected = Sections[0];
        neural.EditorRequested += (_, _) => NavigateByKey("editor");
    }

    public EditorSession Editor { get; }
    public StudioUpdateBanner Updates { get; }
    public StudioSettings Settings { get; }
    public ToastHostViewModel Toasts { get; }
    public string CurrentVersion { get; }
    public ToolsSession Tools { get; }
    public NeuralSession Neural { get; }

    protected override IEnumerable<NavigationItem> GetExtraNavigationItems() => [_settings];
    protected override void NavigateToSettings() => Selected = _settings;
}

public sealed partial class StudioSettings : ObservableObject, IDisposable
{
    internal const string FontScaleKey = "wpf.shell.font_scale";
    private const string SectionKey = "wpf.settings.section";
    private readonly ISettingsStore _settings;
    private readonly IClipboardService _clipboard;

    public StudioSettings(ISettingsStore settings, StudioUpdateSettings updates, StudioUpdateBanner banner,
        McpPreferences mcp, ThemeSelectionViewModel theme, ThemePacksViewModel themePacks, IClipboardService clipboard)
    {
        _settings = settings;
        Updates = updates;
        UpdateActions = banner;
        Mcp = mcp;
        Theme = theme;
        ThemePacks = themePacks;
        _clipboard = clipboard;
        Sections.Restore(settings.GetStringValue(SectionKey));
        Sections.PropertyChanged += OnSectionChanged;
        FontScaleManager.Changed += OnScaleChanged;
    }

    public SettingsSectionList Sections { get; } = new(
        new("appearance", "Оформление", PackIconLucideKind.Palette, "темы палитра масштаб шрифт"),
        new("updates", "Обновления", PackIconLucideKind.Download, "версия релиз загрузка установка"),
        new("access", "Доступ для агентов", PackIconLucideKind.Plug, "MCP сервер токен порт"));
    public StudioUpdateSettings Updates { get; }
    public StudioUpdateBanner UpdateActions { get; }
    public McpPreferences Mcp { get; }
    public ThemeSelectionViewModel Theme { get; }
    public ThemePacksViewModel ThemePacks { get; }

    public double FontScale
    {
        get => FontScaleManager.Current;
        set
        {
            FontScaleManager.Apply(value);
            _settings.SetDouble(FontScaleKey, FontScaleManager.Current);
        }
    }

    private void OnScaleChanged(object? sender, double scale) => OnPropertyChanged(nameof(FontScale));

    private void OnSectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsSectionList.SelectedPath) && Sections.Selected is not null &&
            string.IsNullOrEmpty(Sections.Query))
            _settings.SetValue(SectionKey, Sections.SelectedPath);
    }

    public void Dispose()
    {
        Sections.PropertyChanged -= OnSectionChanged;
        FontScaleManager.Changed -= OnScaleChanged;
    }

    [RelayCommand]
    private void ResetAppearance()
    {
        Theme.Select(StudioSystemTheme.Key);
        FontScale = FontScaleManager.DefaultScale;
    }

    [RelayCommand]
    private void CopyMcpToken()
    {
        if (Mcp.EffectiveEnabled && !Mcp.TokenMissing)
            _clipboard.TrySetText(Mcp.EffectiveToken);
    }
}
