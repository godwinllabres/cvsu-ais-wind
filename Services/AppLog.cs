using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// App-wide verbose logger. Every error path in the desktop MUST flow through here (see
/// AGENTS.md §"Error logging"). It writes to BOTH the debugger Output window and a rolling
/// file under <c>AppDataDirectory/logs/</c>, so failures are diagnosable after the fact — not
/// just while a debugger is attached.
///
/// It is a static facade (initialised once from <c>MauiProgram</c>) because error handling
/// happens in places that don't all receive an injected <c>ILogger</c> — including bare
/// <c>catch { }</c> blocks in helpers and static contexts. The facade keeps a single call shape
/// (<see cref="Error(System.Exception,string,string)"/>) usable from anywhere.
///
/// Verbose by design: full exception (type + message + stack) plus the caller member name and
/// an operation label, so a log line points straight at what failed and where.
/// </summary>
public static class AppLog
{
    private static ILogger _logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    private static string? _logFilePath;
    private static readonly object FileLock = new();

    /// <summary>The current rolling log file's full path (for "open log folder" UX / support).</summary>
    public static string? LogFilePath => _logFilePath;

    /// <summary>Called once at startup from <c>MauiProgram</c> after the logging provider is built.</summary>
    public static void Init(ILoggerFactory factory)
    {
        _logger = factory.CreateLogger("CvSU.Ais.Desktop");
        try
        {
            var dir = Path.Combine(FileSystem.AppDataDirectory, "logs");
            Directory.CreateDirectory(dir);
            // One file per launch day; small, greppable, survives the session.
            _logFilePath = Path.Combine(dir, $"desktop-{DateTime.Now:yyyyMMdd}.log");
        }
        catch
        {
            // If the log directory can't be created, the Debug sink still works.
            _logFilePath = null;
        }
    }

    /// <summary>Log a handled error with its full exception and the operation that failed.
    /// Use this in EVERY catch block — never swallow an exception silently.</summary>
    public static void Error(Exception ex, string operation, [CallerMemberName] string caller = "")
    {
        _logger.LogError(ex, "ERROR during {Operation} (in {Caller})", operation, caller);
        WriteFile("ERROR", $"{operation} (in {caller}) :: {ex.GetType().Name}: {ex.Message}\n{ex}");
    }

    /// <summary>Log an error described by a message only (no exception object available).</summary>
    public static void Error(string message, [CallerMemberName] string caller = "")
    {
        _logger.LogError("ERROR: {Message} (in {Caller})", message, caller);
        WriteFile("ERROR", $"{message} (in {caller})");
    }

    public static void Warn(string message, [CallerMemberName] string caller = "")
    {
        _logger.LogWarning("{Message} (in {Caller})", message, caller);
        WriteFile("WARN", $"{message} (in {caller})");
    }

    public static void Info(string message, [CallerMemberName] string caller = "")
    {
        _logger.LogInformation("{Message} (in {Caller})", message, caller);
        WriteFile("INFO", $"{message} (in {caller})");
    }

    public static void Debug(string message, [CallerMemberName] string caller = "")
    {
        _logger.LogDebug("{Message} (in {Caller})", message, caller);
        WriteFile("DEBUG", $"{message} (in {caller})");
    }

    private static void WriteFile(string level, string line)
    {
        var path = _logFilePath;
        if (path is null) return;
        try
        {
            var stamped = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {line}{Environment.NewLine}";
            lock (FileLock)
                File.AppendAllText(path, stamped, System.Text.Encoding.UTF8);
        }
        catch
        {
            // Logging must never throw into the caller's error path.
        }
    }
}
