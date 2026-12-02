using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Services;
using KeepShell.Services.Platform;
using KeepShell.ViewModels;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media;

namespace ShortsCreator.Wpf.Scenes;

public sealed partial class EditorSession : ObservableObject
{
    private const string PreparingPlayback = "Готовлю совместимый предпросмотр. Пробел отменяет подготовку.";
    private readonly SceneLibrary _library;
    private readonly ILogger<EditorSession> _logger;
    private readonly IFilePicker _files;
    private readonly IDialogService _dialogs;
    private readonly ToolsSession? _tools;
    private readonly StudioDiagnostics? _diagnostics;
    private readonly IToolProcess? _process;
    private readonly StudioPreferences? _preferences;
    private readonly Stack<ShortsProfile> _undo = new();
    private readonly Stack<ShortsProfile> _redo = new();
    private SourceVideo? _source;
    private CancellationTokenSource? _seek;
    private CancellationTokenSource? _playback;
    private bool _restoring, _settingPlaybackPosition;
    private ShortsProfile _saved;
    private string? _libraryName;
    private IReadOnlyList<ShortsProfile> _localScenes = [];
    private IReadOnlyList<ShortsProfile> _legacyScenes = [];
    private double _zoom;

    internal EditorSession(SceneLibrary library, ILogger<EditorSession> logger,
        IFilePicker? files = null, IDialogService? dialogs = null,
        ToolsSession? tools = null, StudioDiagnostics? diagnostics = null, IToolProcess? process = null,
        StudioPreferences? preferences = null)
    {
        _library = library;
        _logger = logger;
        _files = files ?? new FilePicker();
        _dialogs = dialogs ?? new DialogService(new ModalHostViewModel());
        _tools = tools;
        _diagnostics = diagnostics;
        _process = process;
        _preferences = preferences;
        _profile = _saved = CreateDefaultScene();
        _layerNames = _profile.Layers.Select(layer => layer.Name).ToArray();
    }

    [ObservableProperty] private ShortsProfile _profile;
    [ObservableProperty] private int _selectedLayer;
    [ObservableProperty] private IReadOnlyList<string> _layerNames;
    [ObservableProperty] private string _caption = "";
    [ObservableProperty] private string _status = "Откройте видео или выберите сохранённую сцену.";
    [ObservableProperty] private ImageSource? _frame;
    [ObservableProperty] private ImageSource? _playingFrame;
    [ObservableProperty] private string _sourceName = "Видео не открыто";
    [ObservableProperty] private int _sourceWidth = 1920;
    [ObservableProperty] private int _sourceHeight = 1080;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditTimeline))] private bool _hasVideo;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditTimeline))] private bool _busy;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _duration = 1;
    [ObservableProperty] private double _position;
    [ObservableProperty] private double _zoomStart;
    [ObservableProperty] private double _zoomEnd = 1;
    [ObservableProperty] private string _positionLabel = Stamp(0);
    [ObservableProperty] private string _clipStart = Stamp(0);
    [ObservableProperty] private string _clipEnd = Stamp(0);
    [ObservableProperty] private string _clipDuration = "";
    [ObservableProperty] private IReadOnlyList<ShortsProfile> _savedScenes = [];
    [ObservableProperty] private ShortsProfile? _selectedScene;

    internal bool IsDirty => !ReferenceEquals(_saved, Profile) || !string.IsNullOrEmpty(Caption);
    internal bool IsMoving { get; set; }
    internal bool IsGallery { get; private set; }
    internal ImageSource? PreviewFrame => PlayingFrame ?? Frame;
    public bool CanEditTimeline => HasVideo && !Busy;

    partial void OnProfileChanged(ShortsProfile value)
    {
        var names = value.Layers.Select(layer => layer.Name).ToArray();
        if (!LayerNames.SequenceEqual(names))
            LayerNames = names;
    }

    internal void Update(ShortsProfile profile, int? selected = null)
    {
        ProfileFiles.Validate(profile);
        Commit(profile, selected);
    }

    internal void PreviewLayer(SceneBox layout, SceneBox? crop = null)
    {
        if (SelectedLayer < 0 || SelectedLayer >= Profile.Layers.Count)
            return;
        var layers = Profile.Layers.ToArray();
        var layer = layers[SelectedLayer];
        layers[SelectedLayer] = layer with { Layout = layout, Crop = crop ?? layer.Crop };
        Profile = Profile with { Layers = layers };
    }

    internal void DragFinished(ShortsProfile original, bool commit)
    {
        var current = Profile;
        Profile = original;
        if (commit && (current.Caption != original.Caption ||
            SelectedLayer >= 0 && current.Layers[SelectedLayer] != original.Layers[SelectedLayer]))
            Update(current);
    }

    private void Commit(ShortsProfile profile, int? selected = null)
    {
        int selection = selected ?? Math.Clamp(SelectedLayer, 0, profile.Layers.Count - 1);
        _undo.Push(Profile);
        _redo.Clear();
        Profile = profile;
        SelectedLayer = selection;
    }

    [RelayCommand]
    private void Undo()
    {
        if (IsMoving || !_undo.TryPop(out var previous))
            return;
        int selection = Math.Clamp(SelectedLayer, 0, previous.Layers.Count - 1);
        _redo.Push(Profile);
        Profile = previous;
        SelectedLayer = selection;
    }

    [RelayCommand]
    private void Redo()
    {
        if (IsMoving || !_redo.TryPop(out var next))
            return;
        int selection = Math.Clamp(SelectedLayer, 0, next.Layers.Count - 1);
        _undo.Push(Profile);
        Profile = next;
        SelectedLayer = selection;
    }

    internal void ReadLibrary()
    {
        if (IsGallery)
            return;
        Try(() =>
        {
            _localScenes = _library.Read(out int unreadable);
            SavedScenes = [.. _localScenes, .. _legacyScenes];
            if (unreadable > 0)
                Status = $"Не удалось прочитать профилей из библиотеки: {unreadable}. Остальные сцены доступны.";
        });
    }

    internal void LoadSample(bool populated)
    {
        IsGallery = true;
        SetProfile(StudioProfiles.Default(populated ? "Момент из записи" : "Новая сцена"));
        SavedScenes = populated ? [Profile] : [];
        SelectedScene = SavedScenes.FirstOrDefault();
        HasVideo = populated;
        SourceName = populated ? "Матч · 1920 × 1080" : "Видео не открыто";
        Frame = populated ? StudioGallery.DemoFrame() : null;
        Caption = populated ? "До выхода осталось 30 секунд" : "";
        _restoring = true;
        Duration = populated ? 188 : 1;
        Position = populated ? 78.25 : 0;
        ClipStart = Stamp(populated ? 72 : 0);
        ClipEnd = Stamp(populated ? 91 : 0);
        _restoring = false;
        SetZoom(populated ? 30 : 0);
        Status = populated ? "Выберите слой на кадре или в списке справа." : "Откройте видео или выберите сохранённую сцену.";
    }

    private void SetProfile(ShortsProfile profile)
    {
        _undo.Clear();
        _redo.Clear();
        _libraryName = null;
        _saved = profile;
        Profile = profile;
        SelectedLayer = 0;
    }

    internal bool ConfirmDiscard() => !IsDirty || _dialogs.ConfirmWarning("Сменить сцену",
        "Несохранённые правки текущей сцены будут потеряны. Продолжить?");

    internal bool ConfirmClose()
    {
        if (Busy)
        {
            _dialogs.Info("Операция ещё идёт", "Дождитесь завершения операции или отмените её в нижней панели.");
            return false;
        }
        return !IsDirty || _dialogs.ConfirmWarning("Закрыть студию",
            "Несохранённые правки сцены будут потеряны. Продолжить?");
    }

    [RelayCommand]
    private void LoadScene()
    {
        if (SelectedScene is { } scene && ConfirmDiscard())
        {
            SetProfile(scene);
            _libraryName = _localScenes.Any(saved => ReferenceEquals(saved, scene)) ? scene.Name : null;
            Caption = "";
            Status = $"Открыта сцена «{scene.Name}».";
        }
    }

    [RelayCommand]
    private void NewScene()
    {
        if (ConfirmDiscard())
        {
            SetProfile(CreateDefaultScene());
            Caption = "";
            Status = "Создана новая сцена.";
        }
    }

    private ShortsProfile CreateDefaultScene() =>
        _preferences?.DefaultScene is { Length: > 0 } name
            ? _library.Read(out _).FirstOrDefault(scene => scene.Name == name) ?? StudioProfiles.Default()
            : StudioProfiles.Default();

    internal IEnumerable<string> ReadSavedSceneNames() => _library.Read(out _).Select(scene => scene.Name);

    [RelayCommand]
    private void SaveScene()
    {
        Try(() =>
        {
            bool exists = _library.Contains(Profile.Name);
            bool editing = string.Equals(_libraryName, Profile.Name, StringComparison.OrdinalIgnoreCase);
            if (exists && !editing &&
                !_dialogs.ConfirmWarning("Заменить сохранённую сцену", $"Профиль «{Profile.Name}» уже есть в библиотеке. Заменить его?"))
                return;
            _library.Save(Profile, overwrite: exists);
            _saved = Profile;
            _libraryName = Profile.Name;
            ReadLibrary();
            Status = $"Сцена «{Profile.Name}» сохранена в студии. Текст клипа хранится в текущем сеансе.";
        });
    }

    [RelayCommand]
    private void ImportProfile()
    {
        if (_files.PickFile(new("Открыть профиль", "Профили Shorts (*.json)|*.json")) is { } path)
        {
            Try(() =>
            {
                var profile = ProfileFiles.Read(path);
                if (!ConfirmDiscard())
                    return;
                SetProfile(profile);
                Caption = "";
                Status = $"Открыт профиль «{Profile.Name}».";
            });
        }
    }

    [RelayCommand]
    private void ImportLegacy()
    {
        var path = _files.PickFile(new("Импорт из старой студии", "Файл со сценами (*.json)|*.json")
        {
            FileName = "scenes.json",
            InitialDirectory = File.Exists(ProfileFiles.LegacyPath) ? Path.GetDirectoryName(ProfileFiles.LegacyPath) : null,
        });
        if (path is null)
            return;

        Try(() =>
        {
            var legacy = ProfileFiles.ReadLegacy(path);
            _legacyScenes = legacy;
            SavedScenes = [.. _localScenes, .. _legacyScenes];
            SelectedScene = legacy.FirstOrDefault();
            Status = legacy.Length == 0 ? "В файле нет сцен." :
                $"Найдено сцен: {legacy.Length}. Откройте нужную и сохраните её в библиотеку.";
        });
    }

    [RelayCommand]
    private void ExportProfile()
    {
        Try(() =>
        {
            ProfileFiles.Validate(Profile);
            var path = _files.SaveFile(new("Сохранить профиль", "Профиль Shorts (*.shorts-profile.json)|*.shorts-profile.json")
            {
                FileName = "scene.shorts-profile.json",
                DefaultExtension = ".shorts-profile.json",
            });
            if (path is null)
                return;
            ProfileFiles.Save(path, Profile);
            Status = "Профиль v1 записан. Он содержит оформление, геометрию слоёв и стиль подписи.";
        });
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task OpenVideoAsync(CancellationToken token)
    {
        if (Busy)
            return;
        var path = _files.PickFile(new("Открыть видео", "Видео|*.mp4;*.mkv;*.mov;*.webm;*.avi|Все файлы|*.*"));
        if (path is not null)
            await OpenVideoFileAsync(path, token);
    }

    internal async Task<bool> OpenVideoFileAsync(string path, CancellationToken token)
    {
        if (Busy)
            return false;
        Busy = true;
        StopMedia();
        var operation = _diagnostics?.Start("Открытие записи");
        Status = "Читаю сведения о видео и первый кадр…";
        try
        {
            var tools = _tools?.ResolveFfmpeg();
            var source = await VideoSource.InspectAsync(path, token, tools, _process);
            var frame = await VideoSource.FrameAsync(source, 0, token, tools, _diagnostics);
            _source = source;
            _restoring = true;
            Duration = source.Duration;
            Position = 0;
            ClipStart = Stamp(0);
            ClipEnd = Stamp(Math.Min(30, source.Duration));
            SetZoom(0);
            _restoring = false;
            SourceName = $"{Path.GetFileName(source.Path)} · {source.Width} × {source.Height}";
            SourceWidth = source.Width;
            SourceHeight = source.Height;
            Frame = frame;
            HasVideo = true;
            Status = "Видео готово. Отметьте границы клипа на таймлайне.";
            Complete(operation, StudioOutcome.Succeeded, $"{source.Width} × {source.Height} · {Stamp(source.Duration)}");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status = "Открытие записи отменено.";
            Complete(operation, StudioOutcome.Cancelled);
            return false;
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            Status = "Установите FFmpeg на странице «Инструменты» и откройте запись снова.";
            Complete(operation, StudioOutcome.Failed, "Не найден ffprobe");
            return false;
        }
        catch (Exception exception) when (IsOperationError(exception))
        {
            Complete(operation, StudioOutcome.Failed, exception.GetType().Name);
            Status = "Не удалось открыть запись. Проверьте формат и доступ к файлу.";
            return false;
        }
        finally { Busy = false; }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ExportVideoAsync(CancellationToken token)
    {
        if (Busy || _source is not { } source)
            return;
        Busy = true;
        StopMedia();
        var operation = _diagnostics?.Start("Экспорт клипа");
        try
        {
            if (!TryGetClip(out double start, out double end))
                throw new InvalidDataException("Проверьте границы клипа. Конец должен быть позже начала и внутри видео.");
            var path = _files.SaveFile(new("Экспорт клипа", "Видео MP4 (*.mp4)|*.mp4")
            {
                FileName = "short.mp4",
                DefaultExtension = ".mp4",
                InitialDirectory = Directory.Exists(_preferences?.ExportDirectory) ? _preferences.ExportDirectory : null,
            });
            if (path is null)
            {
                Complete(operation, StudioOutcome.Cancelled);
                return;
            }
            if (string.Equals(path, source.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите отдельный файл для клипа, чтобы сохранить исходное видео.");
            Status = "Экспортирую клип…";
            await VideoSource.ExportAsync(source, Profile, Caption, start, end, path, token,
                _tools?.ResolveFfmpeg(), _diagnostics);
            Status = $"Готово · {Path.GetFileName(path)}";
            Complete(operation, StudioOutcome.Succeeded, $"{Profile.OutputWidth} × {Profile.OutputHeight} · {Stamp(end - start)}");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status = "Экспорт отменён.";
            Complete(operation, StudioOutcome.Cancelled);
        }
        catch (Exception exception) when (IsOperationError(exception))
        {
            ShowError(exception, "Не удалось записать клип.");
            Complete(operation, StudioOutcome.Failed, exception.GetType().Name);
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void TogglePlayback()
    {
        if (IsPlaying)
        {
            StopMedia();
            RequestFrame();
            return;
        }
        if (Busy || _source is not { } source)
            return;

        double start = Position >= source.Duration - 0.05 ? 0 : Position;
        _ = PlayAsync(source, start, source.Duration);
    }

    [RelayCommand]
    private void PlayClip()
    {
        if (Busy || _source is not { } source)
            return;
        if (!TryGetClip(out double start, out double end))
        {
            Status = "Укажите начало и конец фрагмента внутри записи.";
            return;
        }
        StopMedia();
        Position = start;
        _ = PlayAsync(source, start, end);
    }

    private async Task PlayAsync(SourceVideo source, double start, double end)
    {
        _seek?.Cancel();
        using var request = new CancellationTokenSource();
        _playback = request;
        IsPlaying = true;
        string previousStatus = Status;
        try
        {
            await MediaPlayback.RunAsync(source, start, end, (frame, time) =>
            {
                if (request.IsCancellationRequested)
                    return;
                PlayingFrame = frame;
                _settingPlaybackPosition = true;
                Position = time;
                _settingPlaybackPosition = false;
            }, request.Token, _tools?.ResolveFfmpeg(), _diagnostics, preparing =>
            {
                if (!ReferenceEquals(_playback, request))
                    return;
                if (preparing)
                {
                    PlayingFrame = null;
                    Status = PreparingPlayback;
                }
                else if (Status == PreparingPlayback)
                    Status = previousStatus;
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (IsOperationError(exception))
        {
            if (!request.IsCancellationRequested)
                ShowError(exception, "Предпросмотр остановлен.");
        }
        finally
        {
            if (ReferenceEquals(_playback, request))
            {
                _playback = null;
                IsPlaying = false;
                PlayingFrame = null;
                RequestFrame();
            }
        }
    }

    partial void OnPositionChanged(double value)
    {
        PositionLabel = Stamp(value);
        if (_zoom > 0 && (value < ZoomStart || value > ZoomEnd))
            SetZoom(_zoom);
        if (!_restoring && !_settingPlaybackPosition && !Busy)
        {
            StopMedia();
            RequestFrame();
        }
    }

    internal void StopMedia()
    {
        _seek?.Cancel();
        var playback = _playback;
        _playback = null;
        playback?.Cancel();
        IsPlaying = false;
        PlayingFrame = null;
        if (Status == PreparingPlayback)
            Status = "Подготовка предпросмотра остановлена.";
    }

    private void RequestFrame()
    {
        if (_source is { } source)
            _ = SeekAsync(source, Math.Clamp(Position, 0, Math.Max(0, source.Duration - 0.04)));
    }

    private async Task SeekAsync(SourceVideo source, double position)
    {
        _seek?.Cancel();
        using var request = new CancellationTokenSource();
        _seek = request;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(90), request.Token);
            Frame = await VideoSource.FrameAsync(source, position, request.Token, _tools?.ResolveFfmpeg(), _diagnostics);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (IsOperationError(exception))
        {
            ShowError(exception, "Не удалось показать кадр.");
        }
        finally
        {
            if (ReferenceEquals(_seek, request))
                _seek = null;
        }
    }

    internal void SetZoom(double seconds)
    {
        _zoom = seconds;
        double span = seconds == 0 ? Duration : Math.Min(seconds, Duration);
        double start = Math.Clamp(Position - span / 2, 0, Duration - span);
        if (start > ZoomEnd)
            ZoomEnd = start + span;
        ZoomStart = start;
        ZoomEnd = start + span;
    }

    [RelayCommand] private void MarkStart()
    {
        if (Position < Duration)
            SetClip(Position, TryGetClip(out _, out double end) && end > Position ? end : Duration);
    }

    [RelayCommand] private void MarkEnd()
    {
        if (Position > 0)
            SetClip(TryGetClip(out double start, out _) && start < Position ? start : 0, Position);
    }

    [RelayCommand] private void SelectWholeRecording() => SetClip(0, Duration);

    internal void SetClip(double start, double end)
    {
        ClipStart = Stamp(Math.Clamp(start, 0, Duration));
        ClipEnd = Stamp(Math.Clamp(end, 0, Duration));
    }

    internal bool TryGetClip(out double start, out double end)
    {
        start = end = 0;
        try
        {
            start = ParseTime(ClipStart);
            end = ParseTime(ClipEnd);
            if (end > Duration + 0.0005)
                return false;
            end = Math.Min(end, Duration);
            return start < end;
        }
        catch (FormatException) { return false; }
    }

    partial void OnClipStartChanged(string value) => RefreshClipDuration();
    partial void OnClipEndChanged(string value) => RefreshClipDuration();
    partial void OnDurationChanged(double value) => RefreshClipDuration();

    private void RefreshClipDuration() =>
        ClipDuration = TryGetClip(out double start, out double end) ? $"Длина {Stamp(end - start)}" : "";

    internal static string Stamp(double seconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
        return FormattableString.Invariant($"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}");
    }

    internal static double ParseTime(string value)
    {
        double seconds = 0;
        var fields = value.Trim().Replace(',', '.').Split(':');
        if (fields.Length > 3)
            throw new FormatException("Введите секунды или время ЧЧ:ММ:СС.мс.");
        foreach (var field in fields)
        {
            if (!double.TryParse(field, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double part))
                throw new FormatException("Введите секунды или время ЧЧ:ММ:СС.мс.");
            seconds = seconds * 60 + part;
        }
        return double.IsFinite(seconds) ? seconds : throw new FormatException("Проверьте время клипа.");
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception exception) when (IsOperationError(exception)) { ShowError(exception); }
    }

    private void ShowError(Exception exception, string prefix = "Действие не выполнено.")
    {
        StudioEvents.ActionFailed(_logger, prefix, exception.GetType().Name);
        Status = exception is InvalidDataException or FormatException or InvalidOperationException
            ? $"{prefix} {exception.Message}" : $"{prefix} Проверьте формат файла и доступ к нему.";
    }

    private void Complete(StudioOperation? operation, StudioOutcome outcome, string? context = null)
    {
        if (operation is { } current)
            _diagnostics?.Complete(current, outcome, context);
    }

    private static bool IsOperationError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or
            InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or ArgumentException or
            KeyNotFoundException or OverflowException;
}
