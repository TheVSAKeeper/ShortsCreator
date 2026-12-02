using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Mcp;
using KeepShell.Services.Platform;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace ShortsCreator.Wpf;

public sealed partial class StudioMcpSettings : ObservableObject, IDisposable
{
    private const string ServerKey = "shortscreator";
    private const string TokenVariable = "SHORTSCREATOR_MCP_TOKEN";
    private readonly McpServerOptions _options;
    private readonly IClipboardService _clipboard;

    public StudioMcpSettings(McpPreferences preferences, McpServerHost host, McpServerOptions options, IClipboardService clipboard)
    {
        Preferences = preferences;
        Host = host;
        _options = options;
        _clipboard = clipboard;
        _portText = preferences.Port.ToString(CultureInfo.InvariantCulture);
        preferences.PropertyChanged += OnStateChanged;
        host.PropertyChanged += OnStateChanged;
    }

    public McpPreferences Preferences { get; }
    public McpServerHost Host { get; }
    public IReadOnlyList<string> Formats { get; } = ["JSON", "Claude Code", "Codex", "OpenCode", "Адрес и заголовок"];
    public string PortHint => $"Введите целое число от {McpPreferences.PortMin} до {McpPreferences.PortMax}.";
    public bool CanAllowMutations => !Preferences.IsElevated;
    public bool CanCopy => Host.Endpoint is not null && Preferences.EffectiveEnabled && !Preferences.TokenMissing;
    public bool CanRetry => Preferences.EffectiveEnabled && !Host.IsStarting && Host.LastError is not null;
    public string? ErrorHint => !CanRetry ? null
        : Host.LastError!.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
            ? $"Порт {Preferences.EffectivePort} уже занят. Укажите другой порт."
            : "Проверьте настройки порта и повторите запуск. Подробности в журнале студии.";
    public string Status => Host.IsStarting ? "Сервер запускается…"
        : Host.LastError is not null ? "Не удалось запустить сервер."
        : Host.Endpoint is { } address ? $"Сервер слушает {address}"
        : Preferences.EffectiveEnabled ? "Сервер пока недоступен."
        : "Сервер выключен.";

    public string Preview => Host.Endpoint is { } address && CanCopy
        ? FormatConnection(SelectedFormat, address, "MCP_TOKEN")
        : "После запуска сервера здесь появится конфигурация подключения.";

    public string ConnectionHint => SelectedFormat == 2
        ? $"Укажите токен в переменной среды {TokenVariable} для процесса Codex."
        : "При копировании конфигурации студия подставит действующий токен.";

    [ObservableProperty] private string _portText;
    [ObservableProperty] private string? _portError;
    [ObservableProperty] private string? _clipboardStatus;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Preview), nameof(ConnectionHint))] private int _selectedFormat;

    partial void OnPortTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) &&
            port is >= McpPreferences.PortMin and <= McpPreferences.PortMax)
        {
            PortError = null;
            Preferences.Port = port;
        }
        else
        {
            PortError = PortHint;
        }
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(McpPreferences.Port))
            PortText = Preferences.Port.ToString(CultureInfo.InvariantCulture);
        if (args.PropertyName is nameof(McpPreferences.EffectiveEnabled) or nameof(McpPreferences.EffectiveToken) or
            nameof(McpServerHost.Endpoint) or nameof(McpServerHost.LastError) or nameof(McpServerHost.IsStarting))
        {
            ClipboardStatus = null;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(Preview));
            OnPropertyChanged(nameof(CanCopy));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(ErrorHint));
            CopyConnectionCommand.NotifyCanExecuteChanged();
            CopyTokenCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void CopyConnection()
    {
        if (Host.Endpoint is { } address && CanCopy)
            Copy(FormatConnection(SelectedFormat, address, Preferences.EffectiveToken), "Конфигурация скопирована.");
    }

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void CopyToken()
    {
        if (CanCopy)
            Copy(Preferences.EffectiveToken, "Токен скопирован.");
    }

    [RelayCommand]
    private void RefreshToken()
    {
        Preferences.RegenerateToken();
        ClipboardStatus = "Создан новый токен. Скопируйте конфигурацию заново.";
    }

    [RelayCommand]
    private void Retry() => Host.Apply();

    private void Copy(string value, string success) => ClipboardStatus = _clipboard.TrySetText(value)
        ? success : "Буфер обмена недоступен. Попробуйте ещё раз.";

    internal void ResetPort() => PortText = _options.DefaultPort.ToString(CultureInfo.InvariantCulture);

    public void Dispose()
    {
        Preferences.PropertyChanged -= OnStateChanged;
        Host.PropertyChanged -= OnStateChanged;
    }

    internal static string FormatConnection(int format, string address, string token) => format switch
    {
        1 => $"claude mcp add --transport http {ServerKey} '{EscapePowerShell(address)}' --header 'Authorization: Bearer {EscapePowerShell(token)}'",
        2 => $"[mcp_servers.{ServerKey}]\nurl = {JsonSerializer.Serialize(address)}\nbearer_token_env_var = \"{TokenVariable}\"",
        3 => JsonSerializer.Serialize(new { mcp = new { shortscreator = new { type = "remote", enabled = true, url = address,
            headers = new { Authorization = $"Bearer {token}" } } } }, JsonFormat),
        4 => $"Адрес: {address}\nТранспорт: Streamable HTTP\nЗаголовок: Authorization: Bearer {token}",
        _ => JsonSerializer.Serialize(new { mcpServers = new { shortscreator = new { type = "http", url = address,
            headers = new { Authorization = $"Bearer {token}" } } } }, JsonFormat),
    };

    private static readonly JsonSerializerOptions JsonFormat = new() { WriteIndented = true };

    private static string EscapePowerShell(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
