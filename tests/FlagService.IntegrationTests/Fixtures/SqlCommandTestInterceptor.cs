using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FlagService.IntegrationTests.Fixtures;

public sealed class SqlCommandTestInterceptor : DbCommandInterceptor
{
    private sealed record FaultRule(Func<string, bool> Predicate, Func<Exception> ExceptionFactory);

    private int _commandCount;
    private FaultRule? _nextFault;

    public int CommandCount => Volatile.Read(ref _commandCount);

    public void ResetCount() => Interlocked.Exchange(ref _commandCount, 0);

    public void InjectFaultOnce(Func<string, bool> commandTextPredicate, Func<Exception> exceptionFactory)
    {
        Volatile.Write(ref _nextFault, new FaultRule(commandTextPredicate, exceptionFactory));
    }

    public void ClearFault() => Volatile.Write(ref _nextFault, null);

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        OnExecuting(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        OnExecuting(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        OnExecuting(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        OnExecuting(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        OnExecuting(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        OnExecuting(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }

    private void OnExecuting(DbCommand command)
    {
        Interlocked.Increment(ref _commandCount);

        var rule = Volatile.Read(ref _nextFault);
        if (rule is not null && rule.Predicate(command.CommandText))
        {
            if (Interlocked.CompareExchange(ref _nextFault, null, rule) == rule)
            {
                throw rule.ExceptionFactory();
            }
        }
    }
}
