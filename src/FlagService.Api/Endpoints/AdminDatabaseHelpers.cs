using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace FlagService.Api.Endpoints;

internal static class AdminDatabaseHelpers
{
    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    public static async Task<long> BumpEnvironmentRevisionAsync(
        ConfigDbContext dbContext,
        Guid environmentId,
        CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = "UPDATE environments SET revision = revision + 1 WHERE id = @envId RETURNING revision";

        var param = new NpgsqlParameter("envId", NpgsqlDbType.Uuid) { Value = environmentId };
        cmd.Parameters.Add(param);

        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task<List<Guid>> BumpEnvironmentsRevisionsAsync(
        ConfigDbContext dbContext,
        IReadOnlyCollection<Guid> environmentIds,
        CancellationToken cancellationToken)
    {
        if (environmentIds.Count == 0)
        {
            return [];
        }

        var connection = dbContext.Database.GetDbConnection();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = "UPDATE environments SET revision = revision + 1 WHERE id = ANY(@envIds) RETURNING id";

        var param = new NpgsqlParameter("envIds", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
        {
            Value = environmentIds.ToArray()
        };
        cmd.Parameters.Add(param);

        var updatedIds = new List<Guid>(environmentIds.Count);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            updatedIds.Add(reader.GetGuid(0));
        }

        return updatedIds;
    }

    public static async Task NotifyEnvironmentChangedAsync(
        ConfigDbContext dbContext,
        Guid environmentId,
        CancellationToken cancellationToken)
    {
        var payload = environmentId.ToString();
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_notify({SnapshotInvalidationListener.EnvChangedChannel}, {payload})",
            cancellationToken);
    }

    public static async Task NotifyEnvironmentsChangedAsync(
        ConfigDbContext dbContext,
        IEnumerable<Guid> environmentIds,
        CancellationToken cancellationToken)
    {
        foreach (var envId in environmentIds)
        {
            await NotifyEnvironmentChangedAsync(dbContext, envId, cancellationToken);
        }
    }

    public static async Task NotifyApiKeyRevokedAsync(
        ConfigDbContext dbContext,
        string keyHash,
        CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_notify({SnapshotInvalidationListener.ApiKeyRevokedChannel}, {keyHash})",
            cancellationToken);
    }

    public static MatrixEntryDto ToMatrixEntryDto(
        ConfigEntry entry,
        IReadOnlyList<ConfigEnvironment> environments,
        IEnumerable<ConfigOverride> overrides)
    {
        var overrideByEnvId = overrides.ToDictionary(o => o.EnvironmentId);
        var overrideMap = new Dictionary<string, OverrideDto?>(environments.Count, StringComparer.Ordinal);

        foreach (var env in environments)
        {
            if (overrideByEnvId.TryGetValue(env.Id, out var ov))
            {
                overrideMap[env.Slug] = new OverrideDto(
                    JsonElementHelper.ParseRaw(ov.Value),
                    ov.Version,
                    ov.UpdatedBy,
                    ov.UpdatedAt);
            }
            else
            {
                overrideMap[env.Slug] = null;
            }
        }

        return new MatrixEntryDto(
            entry.Id,
            entry.Key,
            entry.Kind,
            entry.ValueType,
            JsonElementHelper.ParseRaw(entry.DefaultValue),
            entry.Description,
            entry.ArchivedAt,
            overrideMap);
    }

    public static IResult BuildConflictProblem(ConfigOverride? latest, string detail)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["currentVersion"] = latest?.Version ?? 0,
            ["currentValue"] = latest is not null ? JsonElementHelper.ParseRaw(latest.Value) : null,
            ["currentUpdatedBy"] = latest?.UpdatedBy,
            ["currentUpdatedAt"] = latest?.UpdatedAt
        };

        return Results.Problem(
            title: "Concurrency conflict",
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            extensions: extensions);
    }

    public static IResult? ValidateProtectedEnvironmentGuardrail(
        System.Security.Claims.ClaimsPrincipal user,
        string? reason,
        string contextDescription,
        out string? trimmedReason)
    {
        trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        if (!Auth.RolePolicies.IsAdmin(user))
        {
            return Results.Problem(
                title: "Forbidden",
                detail: $"Admin role is required to modify {contextDescription}.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (!KeyValidator.IsValidReason(trimmedReason))
        {
            return Results.Problem(
                title: "Validation failed",
                detail: $"A non-empty reason is required to modify {contextDescription}.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        return null;
    }
}
