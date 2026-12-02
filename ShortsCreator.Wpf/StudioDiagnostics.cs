using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Diagnostics;
using KeepShell.Mcp;
using Microsoft.Extensions.Logging;
using ShortsCreator.Core;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace ShortsCreator.Wpf;

internal enum StudioOutcome { None = 0, Running = 1, Succeeded = 2, Cancelled = 3, Failed = 4 }

internal readonly record struct StudioOperation(int Id, string Name, long Started);

internal sealed partial class StudioDiagnostics(ILogger<StudioDiagnostics> logger) : ObservableObject,
    IDiagnosticsCard, IDiagnosticsBundleSource
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (StudioOperation Operation, StudioOutcome Outcome, string Detail)> _results = [];
    private DiagnosticsCardRow[] _tools = [];
    private string? _processError;
    private (StudioOperation Operation, string Detail)? _lastFailure;
    private (StudioOperation Operation, string Detail)? _lastCancellation;
    private bool _missingTools;
    private int _nextId;

    public string Title => "Монтаж и инструменты";
    public ICommand? Command { get; set; }
    public string? CommandCaption => "Проверить инструменты";

    public DiagnosticsCardState State
    {
        get
        {
            lock (_gate)
            {
                if (_results.Values.Any(result => result.Outcome == StudioOutcome.Failed))
                    return DiagnosticsCardState.Error;
                if (_missingTools)
                    return DiagnosticsCardState.Warning;
                return _results.Count == 0 && _tools.Length == 0 ? DiagnosticsCardState.Unknown : DiagnosticsCardState.Ok;
            }
        }
    }

    public IReadOnlyList<DiagnosticsCardRow> Rows
    {
        get
        {
            lock (_gate)
            {
                return [
                    .. (_tools.Length == 0 ? [new DiagnosticsCardRow("Инструменты", "Ещё не проверялись")] : _tools),
                    .. _results.Values.OrderByDescending(result => result.Operation.Id)
                        .Select(result => new DiagnosticsCardRow(result.Operation.Name, result.Detail)),
                    .. PreviousOutcome(_lastFailure, "Предыдущий сбой"),
                    .. PreviousOutcome(_lastCancellation, "Предыдущая отмена"),
                    .. (_processError is null ? [] : new[] { new DiagnosticsCardRow("Последний сбой процесса", _processError) }),
                ];
            }
        }
    }

    public StudioOperation Start(string name)
    {
        var operation = new StudioOperation(Interlocked.Increment(ref _nextId), name, Stopwatch.GetTimestamp());
        StudioEvents.Started(logger, operation.Id, name);
        Publish(operation, StudioOutcome.Running, "Выполняется");
        return operation;
    }

    public void Complete(StudioOperation operation, StudioOutcome outcome, string? context = null)
    {
        var elapsed = Stopwatch.GetElapsedTime(operation.Started);
        string state = outcome switch
        {
            StudioOutcome.Succeeded => "Готово",
            StudioOutcome.Cancelled => "Отменено",
            _ => "Ошибка",
        };
        if (outcome == StudioOutcome.Failed)
            StudioEvents.Failed(logger, operation.Id, operation.Name, elapsed.TotalMilliseconds, context ?? "");
        else if (outcome == StudioOutcome.Cancelled)
            StudioEvents.Cancelled(logger, operation.Id, operation.Name, elapsed.TotalMilliseconds);
        else
            StudioEvents.Succeeded(logger, operation.Id, operation.Name, elapsed.TotalMilliseconds, context ?? "");
        string detail = string.IsNullOrEmpty(context) ? "" : $" · {context}";
        Publish(operation, outcome, $"{state} · {elapsed.TotalSeconds:0.00} с{detail}");
    }

    public void SetTools(DiagnosticsCardRow[] rows, bool missing)
    {
        lock (_gate)
        {
            _tools = rows;
            _missingTools = missing;
        }
        Notify();
    }

    public void ProcessFailed(string executable, int exitCode, string? stderr = null)
    {
        string tool = Path.GetFileNameWithoutExtension(executable);
        string output = string.Join(" · ", (stderr ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => SensitiveTrail().Replace(line.Trim(), "[скрыто]"))
            .Where(line => line.Length != 0).Take(3)
            .Select(line => line[..Math.Min(160, line.Length)]));
        StudioEvents.ProcessFailed(logger, tool, exitCode, output);
        lock (_gate)
            _processError = $"{tool} · код {exitCode}" + (output.Length > 0 ? $" · {output}" : "");
    }

    public void SetActive(bool active)
    {
        if (!active)
            return;
        bool untested;
        lock (_gate)
            untested = _tools.Length == 0;
        if (untested && Command is { } command && command.CanExecute(null))
            command.Execute(null);
        Notify();
    }

    public IEnumerable<DiagnosticsEntry> Collect() =>
        [new("studio/operations.txt", string.Join(Environment.NewLine, Rows.Select(row => $"{row.Key} – {row.Value}")))];

    private void Publish(StudioOperation operation, StudioOutcome outcome, string detail)
    {
        lock (_gate)
        {
            if (!_results.TryGetValue(operation.Name, out var previous) || previous.Operation.Id <= operation.Id)
                _results[operation.Name] = (operation, outcome, detail);
            if (outcome == StudioOutcome.Failed)
                _lastFailure = (operation, detail);
            else if (outcome == StudioOutcome.Cancelled)
                _lastCancellation = (operation, detail);
        }
        Notify();
    }

    private DiagnosticsCardRow[] PreviousOutcome((StudioOperation Operation, string Detail)? outcome, string label)
    {
        if (outcome is not { } entry || _results[entry.Operation.Name].Operation.Id == entry.Operation.Id)
            return [];
        return [new(label, $"{entry.Operation.Name} · {entry.Detail}")];
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Rows));
    }

    [GeneratedRegex(@"(?i)(?:[a-z]:[\\/]|\\\\|https?://|(?<!\w)/|(?:token|secret|password|api[_-]?key|authorization|bearer)\b).*")]
    private static partial Regex SensitiveTrail();
}

internal sealed class StudioToolProcess(StudioDiagnostics diagnostics) : IToolProcess
{
    private readonly ToolProcess _process = new();

    public async Task<ToolResult> RunAsync(ToolCommand command, CancellationToken cancellationToken)
    {
        var result = await _process.RunAsync(command, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string executable = Path.GetFileNameWithoutExtension(command.Executable).ToLowerInvariant();
            diagnostics.ProcessFailed(executable, result.ExitCode,
                executable is "ffmpeg" or "ffprobe" ? result.StandardError : null);
        }
        return result;
    }
}

internal sealed class StudioDiagnosticSecrets(McpPreferences mcp) : IDiagnosticsSecretSource
{
    public DiagnosticsSecretRules Collect() =>
        new(["OPENAI_API_KEY", "DEEPSEEK_API_KEY", "EffectiveToken"], mcp.TokenMissing ? [] : [mcp.EffectiveToken]);
}

internal static partial class StudioEvents
{
    [LoggerMessage(EventId = 100, Level = LogLevel.Information, Message = "Студия запущена · версия {Version}")]
    public static partial void StartedApp(ILogger logger, string version);

    [LoggerMessage(EventId = 101, Level = LogLevel.Error, Message = "Студия не запустилась · {Failure}")]
    public static partial void StartupFailed(ILogger logger, string failure);

    [LoggerMessage(EventId = 110, Level = LogLevel.Information, Message = "#{Id} {Operation} · начато")]
    public static partial void Started(ILogger logger, int id, string operation);

    [LoggerMessage(EventId = 111, Level = LogLevel.Information, Message = "#{Id} {Operation} · завершено за {Milliseconds:0} мс · {Result}")]
    public static partial void Succeeded(ILogger logger, int id, string operation, double milliseconds, string result);

    [LoggerMessage(EventId = 112, Level = LogLevel.Information, Message = "#{Id} {Operation} · отменено через {Milliseconds:0} мс")]
    public static partial void Cancelled(ILogger logger, int id, string operation, double milliseconds);

    [LoggerMessage(EventId = 113, Level = LogLevel.Warning, Message = "#{Id} {Operation} · сбой через {Milliseconds:0} мс · {Failure}")]
    public static partial void Failed(ILogger logger, int id, string operation, double milliseconds, string failure);

    [LoggerMessage(EventId = 114, Level = LogLevel.Warning, Message = "{Tool} · код выхода {ExitCode} · {Output}")]
    public static partial void ProcessFailed(ILogger logger, string tool, int exitCode, string output);

    [LoggerMessage(EventId = 115, Level = LogLevel.Warning, Message = "{Action} · {Failure}")]
    public static partial void ActionFailed(ILogger logger, string action, string failure);
}
