using Microsoft.Extensions.Logging;

namespace FlagService.Examples.ConsoleApp;

internal sealed class ConsoleLogger<T>(bool verbose) : ILogger<T>
{
    private readonly LogLevel _minLevel = verbose ? LogLevel.Debug : LogLevel.Warning;

    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= _minLevel && logLevel != LogLevel.None;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var message = formatter(state, exception);
        var label = logLevel switch
        {
            LogLevel.Trace => "TRCE",
            LogLevel.Debug => "DBUG",
            LogLevel.Information => "INFO",
            LogLevel.Warning => "WARN",
            LogLevel.Error => "FAIL",
            LogLevel.Critical => "CRIT",
            _ => "LOG "
        };

        Console.Error.WriteLine($"[{label}] {message}");
        if (exception is not null)
        {
            Console.Error.WriteLine($"       {exception.GetType().Name}: {exception.Message}");
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose() { }
    }
}
