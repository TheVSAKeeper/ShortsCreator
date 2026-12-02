using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Services.Platform;
using ShortsCreator.Core;
using ShortsCreator.Tools;
using ShortsCreator.Wpf.Scenes;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ShortsCreator.Wpf;

public sealed record NeuralProvider(string Name, HighlightCliInstallation? Cli = null, bool IsOpenAi = false)
{
    public bool UsesApi => Cli is null;
    public string Key => Cli is { } cli ? $"cli:{cli.Kind}" : IsOpenAi ? "openai" : "deepseek";
}

public sealed record NeuralClip(string Source, RenderedHighlight Result)
{
    public string Title => Result.Clip.Title;
    public string Range => $"{EditorSession.Stamp(Result.Clip.Start)} – {EditorSession.Stamp(Result.Clip.End)}";
}

public sealed partial class NeuralSession : ObservableObject
{
    private static readonly HttpClient Http = new();
    private readonly ToolsSession _tools;
    private readonly IToolProcess _process;
    private readonly IFilePicker _files;
    private readonly IShellLauncher _launcher;
    private readonly EditorSession _editor;
    private readonly StudioDiagnostics _diagnostics;
    private readonly StudioPreferences _preferences;
    private bool _restoringProvider;

    internal NeuralSession(ToolsSession tools, IToolProcess process,
        IFilePicker files, IShellLauncher launcher, EditorSession editor, StudioDiagnostics diagnostics,
        StudioPreferences preferences)
    {
        _tools = tools;
        _process = process;
        _files = files;
        _launcher = launcher;
        _editor = editor;
        _diagnostics = diagnostics;
        _preferences = preferences;
        _model = preferences.NeuralModel;
        _outputDirectory = preferences.NeuralOutputDirectory;
        RefreshProviders();
    }

    [ObservableProperty] private IReadOnlyList<NeuralProvider> _providers = [];
    [ObservableProperty] private NeuralProvider? _provider;
    [ObservableProperty] private string _model = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRun))] private string _inputPath = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRun))] private string _outputDirectory = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasClips))] private IReadOnlyList<NeuralClip> _clips = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] private NeuralClip? _selected;
    [ObservableProperty] private string _status = "Выберите запись, провайдера и папку для клипов.";
    [ObservableProperty] private bool _showInputs = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRun)), NotifyPropertyChangedFor(nameof(IsIdle))] private bool _busy;

    public bool CanRun => !Busy && !string.IsNullOrWhiteSpace(InputPath) && !string.IsNullOrWhiteSpace(OutputDirectory);
    public bool IsIdle => !Busy;
    public bool HasClips => Clips.Count > 0;
    public bool HasSelection => Selected is not null;
    internal event EventHandler? EditorRequested;

    public string? ProviderStatus => _preferences.NeuralProvider is { Length: > 0 } key && Provider?.Key != key
        ? $"Сохранённый провайдер недоступен. Сейчас выбран {Provider?.Name}." : null;

    partial void OnProviderChanged(NeuralProvider? value)
    {
        if (!_restoringProvider && value is not null)
        {
            _preferences.NeuralProvider = value.Key;
            OnPropertyChanged(nameof(ProviderStatus));
        }
    }

    partial void OnModelChanged(string value) => _preferences.NeuralModel = value;

    partial void OnOutputDirectoryChanged(string value) => _preferences.NeuralOutputDirectory = value;

    internal void ResetProviderPreference()
    {
        _preferences.NeuralProvider = "";
        RefreshProviders();
    }

    internal void LoadSample()
    {
        Clips =
        [
            new("match.mp4", new(new(72, 91, "Выход за 30 секунд"), "clip-01.mp4")),
            new("match.mp4", new(new(126, 151, "Последний бой"), "clip-02.mp4")),
        ];
        Selected = Clips[0];
        Status = "Клипов сохранено: 2.";
        ShowInputs = false;
    }

    [RelayCommand]
    private void PickInput()
    {
        if (_files.PickFile(new("Выбрать запись", "Видео|*.mp4;*.mkv;*.mov;*.webm;*.avi|Все файлы|*.*")) is { } path)
            InputPath = path;
    }

    [RelayCommand]
    private void PickOutput()
    {
        if (_files.PickFolder("Папка для клипов", OutputDirectory.Length == 0 ? null : OutputDirectory) is { } directory)
            OutputDirectory = directory;
    }

    [RelayCommand]
    private void RefreshProviders()
    {
        _restoringProvider = true;
        try
        {
            Providers = [
                .. CliLlmHighlightProvider.DetectAvailable().Select(cli => new NeuralProvider(cli.Kind.ToString(), cli)),
                new("DeepSeek API"),
                new("OpenAI API", IsOpenAi: true),
            ];
            Provider = Providers.FirstOrDefault(item => item.Key == _preferences.NeuralProvider) ?? Providers[0];
        }
        finally { _restoringProvider = false; }
        OnPropertyChanged(nameof(ProviderStatus));
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RunAsync(string? apiKey, CancellationToken token)
    {
        if (!CanRun || Provider is not { } provider)
            return;
        if (provider.UsesApi && (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(Model)))
        {
            Status = "Укажите модель и API-ключ выбранного провайдера.";
            return;
        }

        Busy = true;
        var operation = _diagnostics.Start("Нейро-нарезка");
        string source = InputPath;
        try
        {
            var ffmpeg = _tools.ResolveFfmpeg();
            var manager = _tools.Manager;
            var uv = manager.FindInstalled(WellKnownShortsTools.Uv.Id)
                ?? (_tools.Automatic ? manager.FindSystemTool(WellKnownShortsTools.Uv.Id) : null);
            var python = manager.FindInstalled(WellKnownShortsTools.GigaAm.Id);
            if (uv is null || python is null || !File.Exists(ffmpeg.Ffmpeg) || !File.Exists(ffmpeg.Ffprobe))
            {
                Status = "Подготовьте FFmpeg, GigaAM и uv на странице «Инструменты».";
                _diagnostics.Complete(operation, StudioOutcome.Failed, "Инструменты нейро-нарезки недоступны");
                return;
            }
            ILlmHighlightProvider runner = provider.Cli is { } cli
                ? new CliLlmHighlightProvider(cli, _process)
                : provider.IsOpenAi
                    ? new OpenAiCompatibleLlmProvider(Http, new Uri("https://api.openai.com/v1/chat/completions"), Model.Trim(), apiKey!)
                    : OpenAiCompatibleLlmProvider.DeepSeek(Http, apiKey!, Model.Trim());
            var transcriber = new GigaAmTranscriber(new(uv.Value.Executable, python.Value.Executable,
                ModelDirectory: _tools.Portable ? Path.Combine(manager.ToolsDirectory, "models") : null), ffmpeg, _process);
            var pipeline = new NeuralShortsPipeline(runner, ffmpeg, transcriber, _process);
            var progress = new Progress<NeuralPhase>(phase =>
            {
                if (Busy)
                    Status = phase switch
                    {
                        NeuralPhase.Probing => "Проверяю запись…",
                        NeuralPhase.Transcribing => "Распознаю речь локально…",
                        NeuralPhase.DetectingAudioPeaks => "Ищу пики звука…",
                        NeuralPhase.Selecting => "Провайдер выбирает фрагменты…",
                        NeuralPhase.Rendering => "Сохраняю вертикальные клипы…",
                        _ => Status,
                    };
            });
            Status = "Проверяю запись…";
            var result = await pipeline.RunAsync(source, OutputDirectory, _editor.Profile, cancellationToken: token, progress: progress);
            Clips = result.Select(item => new NeuralClip(source, item)).ToArray();
            Selected = Clips.FirstOrDefault();
            ShowInputs = Clips.Count == 0;
            Status = Clips.Count == 0 ? "Подходящих фрагментов не найдено. Проверьте звуковую дорожку записи." :
                $"Клипов сохранено: {Clips.Count}.";
            _diagnostics.Complete(operation, StudioOutcome.Succeeded, $"Клипов: {Clips.Count}");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status = "Нейро-нарезка отменена.";
            _diagnostics.Complete(operation, StudioOutcome.Cancelled);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException or HttpRequestException or JsonException or ArgumentException or OperationCanceledException)
        {
            Status = exception is HttpRequestException ? "Провайдер не ответил. Проверьте ключ, модель и подключение." :
                "Не удалось подготовить клипы. Проверьте исходную запись, инструменты и доступ к папке.";
            _diagnostics.Complete(operation, StudioOutcome.Failed, exception.GetType().Name);
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void Watch()
    {
        if (Selected is { } item && !_launcher.Open(item.Result.VideoPath))
            Status = "Не удалось открыть сохранённый клип.";
    }

    [RelayCommand]
    private void Reveal()
    {
        if (Selected is { } item)
            _launcher.Reveal(item.Result.VideoPath);
    }

    [RelayCommand]
    private async Task OpenInEditorAsync()
    {
        if (Selected is not { } item)
            return;
        if (await _editor.OpenVideoFileAsync(item.Source, CancellationToken.None))
        {
            _editor.SetClip(item.Result.Clip.Start, item.Result.Clip.End);
            _editor.Position = item.Result.Clip.Start;
            _editor.SetZoom(30);
            EditorRequested?.Invoke(this, EventArgs.Empty);
        }
        else
            Status = _editor.Status;
    }
}
