using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Services;
using KeepShell.Services.Platform;
using ShortsCreator.Wpf.Scenes;
using ShortsCreator.Wpf.Views;
using System.IO;
using System.Windows;

namespace ShortsCreator.Wpf;

public sealed record StudioSettingChoice(string Key, string Name);

public sealed partial class StudioSettings
{
    private readonly IShellLauncher _launcher;
    private readonly IFilePicker _files;
    private readonly IDialogService _dialogs;
    private readonly EditorSession _editor;

    public StudioPreferences Preferences { get; }
    public StudioStorage Storage { get; }
    public NeuralSession Neural { get; }
    public ToolsSession Tools { get; }
    public string SettingsFilePath => _settings.FilePath;
    public string OtherStorage => Storage.UseAppData ? "Рядом с приложением" : "В профиле Windows";
    public string StorageMode => Storage.UseAppData ? "В профиле Windows" : "Рядом с приложением";
    public string OtherDirectory => Storage.DirectoryFor(!Storage.UseAppData);
    public double NavigationWidth => 220 + 80 * Math.Max(0, FontScale - 1);
    public IReadOnlyList<StudioSettingChoice> DataPaths =>
        [new(Storage.DataDirectory, "Каталог данных"), new(SettingsFilePath, "Файл настроек"),
         new(Storage.ScenesDirectory, "Библиотека сцен"), new(Storage.LogsDirectory, "Журналы")];
    public IReadOnlyList<StudioSettingChoice> StartPages { get; } =
        [new("editor", "Редактор"), new("neural", "Нейро-нарезка"), new("tools", "Инструменты"),
         new("diagnostics", "Диагностика"), new("logs", "Журнал")];

    [ObservableProperty] private IReadOnlyList<StudioSettingChoice> _scenes = [];

    public string SceneKey
    {
        get => Preferences.DefaultScene;
        set
        {
            if (value is not null)
                Preferences.DefaultScene = value;
        }
    }

    internal event EventHandler<string>? NavigateRequested;

    internal void RefreshScenes()
    {
        var choices = new List<StudioSettingChoice> { new("", "Стандартная сцена") };
        choices.AddRange(_editor.ReadSavedSceneNames().Select(name => new StudioSettingChoice(name, name)));
        if (SceneKey.Length > 0 && !choices.Any(item => item.Key == SceneKey))
            choices.Add(new(SceneKey, $"{SceneKey} (недоступна)"));
        Scenes = choices;
        OnPropertyChanged(nameof(SceneKey));
    }

    [RelayCommand]
    private void Navigate(string page) => NavigateRequested?.Invoke(this, page);

    [RelayCommand]
    private void PickDirectory(string field)
    {
        bool export = field == "editor-export";
        string current = export ? Preferences.ExportDirectory : Neural.OutputDirectory;
        if (_files.PickFolder(export ? "Папка для экспорта видео" : "Папка для клипов", current) is not { } path)
            return;
        if (export)
            Preferences.ExportDirectory = path;
        else
            Neural.OutputDirectory = path;
    }

    [RelayCommand]
    private void CopyPath(string path)
    {
        if (!_clipboard.TrySetText(path))
            _dialogs.Info("Копирование пути", "Буфер обмена недоступен. Попробуйте ещё раз.");
    }

    [RelayCommand]
    private void OpenPath(string path)
    {
        try
        {
            if (path == SettingsFilePath)
                _settings.Flush();
            bool opened = Directory.Exists(path) ? _launcher.Open(path)
                : File.Exists(path) && (_launcher.Open(path) || _launcher.Reveal(path));
            if (!opened)
                _dialogs.Info("Открытие папки", "Путь пока недоступен. Файл или папка появятся после использования соответствующей функции.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _dialogs.Error("Открытие папки", "Не удалось открыть путь. Проверьте права доступа.");
        }
    }

    [RelayCommand]
    private async Task ChangeStorageAsync(string? mode)
    {
        bool copy = mode == "copy";
        string detail = copy
            ? "Студия скопирует настройки, сцены, темы и логи. Исходные файлы сохранятся. При конфликте студия откроется с прежним расположением."
            : "Студия будет использовать данные в выбранной папке. Текущие файлы останутся на прежнем месте.";
        if (await _dialogs.ShowAsync(new StudioPrompt("Расположение данных",
                $"Следующее расположение\n{OtherDirectory}\n\n{detail}\n\nСтудия перезапустится.", "Перезапустить", "Отмена")) &&
            Application.Current is App app)
            app.RequestRestart(new StudioStorageChange(!Storage.UseAppData, copy));
    }

    [RelayCommand]
    private void ResetSection(string section)
    {
        string[] fields = section switch
        {
            "appearance" => ["theme", "theme-updates", "font", "toasts", "headings"],
            "startup" => ["start"],
            "editor" => ["editor-scene", "editor-export"],
            "neural" => ["provider", "model", "clips"],
            "updates" => ["update-auto", "update-interval", "update-mode", "update-runtime", "update-repository", "update-skipped"],
            "access" => ["mcp-enabled", "mcp-actions", "mcp-port"],
            _ => [],
        };
        foreach (string field in fields)
            ResetField(field);
    }

    [RelayCommand]
    private void ResetField(string field)
    {
        switch (field)
        {
            case "theme": Theme.Select(StudioSystemTheme.Key); break;
            case "theme-updates": ThemePacks.AutoDownloadUpdates = false; break;
            case "font": FontScale = FontScaleManager.DefaultScale; break;
            case "toasts": Preferences.ShowToasts = true; break;
            case "headings": Preferences.ShowPageHeading = true; break;
            case "start": Preferences.StartupPage = StudioPreferences.EditorPage; break;
            case "editor-scene": SceneKey = ""; OnPropertyChanged(nameof(SceneKey)); break;
            case "editor-export": Preferences.ExportDirectory = ""; break;
            case "provider": Neural.ResetProviderPreference(); break;
            case "model": Neural.Model = ""; break;
            case "clips": Neural.OutputDirectory = ""; break;
            case "mcp-enabled": Mcp.Preferences.Enabled = false; break;
            case "mcp-actions": Mcp.Preferences.AllowMutations = false; break;
            case "mcp-port": Mcp.ResetPort(); break;
            default: Updates.ResetField(field); break;
        }
    }
}
