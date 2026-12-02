using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Bootstrap;
using KeepShell.Services;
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
        Selected = Sections.FirstOrDefault(item => item.Key == settings.Preferences.StartupPage) ?? Sections[0];
        neural.EditorRequested += (_, _) => NavigateByKey("editor");
        settings.NavigateRequested += (_, page) => NavigateByKey(page);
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
        StudioMcpSettings mcp, ThemeSelectionViewModel theme, ThemePacksViewModel themePacks, IClipboardService clipboard,
        StudioPreferences preferences, StudioStorage storage, EditorSession editor, NeuralSession neural,
        ToolsSession tools, IShellLauncher launcher, IFilePicker files, IDialogService dialogs)
    {
        _settings = settings;
        Updates = updates;
        UpdateActions = banner;
        Mcp = mcp;
        Theme = theme;
        ThemePacks = themePacks;
        _clipboard = clipboard;
        Preferences = preferences;
        Storage = storage;
        _editor = editor;
        Neural = neural;
        Tools = tools;
        _launcher = launcher;
        _files = files;
        _dialogs = dialogs;
        Sections.Restore(settings.GetStringValue(SectionKey));
        Sections.PropertyChanged += OnSectionChanged;
        FontScaleManager.Changed += OnScaleChanged;
    }

    public SettingsSectionList Sections { get; } = new(
        new("appearance", "Оформление", PackIconLucideKind.Palette, "палитра темы каталог zip масштаб шрифт уведомления",
            [new("themes", "Темы и каталог"), new("interface", "Масштаб и уведомления")]),
        new("startup", "Запуск", PackIconLucideKind.Play, "стартовая страница открывать после запуска"),
        new("editor", "Редактор и экспорт", PackIconLucideKind.Clapperboard, "профиль сцена экспорт папка клипа mp4",
            [new("scene", "Стартовая сцена"), new("export", "Папка экспорта")]),
        new("neural", "Нейро-нарезка", PackIconLucideKind.Sparkles, "провайдер модель папка клипов llm deepseek openai cli",
            [new("providers", "Провайдер и модель"), new("clips", "Папка клипов")]),
        new("tools", "Инструменты", PackIconLucideKind.Wrench, "ffmpeg vlc uv gigaam диагностика зависимости автопоиск"),
        new("updates", "Обновления", PackIconLucideKind.Download, "версия релиз загрузка установка github репозиторий интервал .net",
            [new("update-status", "Версия и состояние"), new("update-policy", "Проверка и источник")]),
        new("storage", "Файлы и хранение", PackIconLucideKind.Folder, "файл settings.toml логи сцены appdata portable перенос",
            [new("location", "Расположение данных"), new("paths", "Пути к файлам")]),
        new("access", "Доступ для агентов", PackIconLucideKind.Plug, "mcp сервер токен порт кодекс claude opencode управление",
            [new("server", "Сервер и разрешения"), new("connection", "Подключение клиента")]));
    public StudioUpdateSettings Updates { get; }
    public StudioUpdateBanner UpdateActions { get; }
    public StudioMcpSettings Mcp { get; }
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

    private void OnScaleChanged(object? sender, double scale)
    {
        OnPropertyChanged(nameof(FontScale));
        OnPropertyChanged(nameof(NavigationWidth));
    }

    private void OnSectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsSectionList.NoMatches) && Sections.Selected is { } section)
        {
            var terms = SettingsSection.ParseQuery(Sections.Query);
            if (terms.Length > 0 && section.Children.FirstOrDefault(child =>
                terms.All(term => child.Title.Contains(term, StringComparison.OrdinalIgnoreCase))) is { } match)
                Sections.SelectedChild = match;
        }
        if (args.PropertyName == nameof(SettingsSectionList.SelectedPath) && Sections.Selected is not null &&
            string.IsNullOrEmpty(Sections.Query))
            _settings.SetValue(SectionKey, Sections.SelectedPath);
    }

    public void Dispose()
    {
        Sections.PropertyChanged -= OnSectionChanged;
        FontScaleManager.Changed -= OnScaleChanged;
    }

}
