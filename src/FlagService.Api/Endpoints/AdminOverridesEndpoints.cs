using FlagService.Api.Auth;
using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Domain;
using FlagService.Api.Observability;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Endpoints;

public static class AdminOverridesEndpoints
{
    public static RouteGroupBuilder MapAdminOverridesEndpoints(this RouteGroupBuilder group)
    {
        group.MapPut("/environments/{slug}/overrides/{key}", async (
            string slug,
            string key,
            SetOverrideRequest request,
            HttpContext httpContext,
            ConfigDbContext dbContext,
            SnapshotCache snapshotCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            if (request.ExpectedVersion < 0)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "expectedVersion must be greater than or equal to 0.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var env = await dbContext.Environments
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Slug == slug, cancellationToken);

            if (env is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Environment '{slug}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var entry = await dbContext.Entries
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Key == key, cancellationToken);

            if (entry is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Entry '{key}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (entry.ArchivedAt.HasValue)
            {
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Entry '{key}' is archived and cannot be overridden.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            string? reason;
            if (env.IsProtected)
            {
                var guardrailError = AdminDatabaseHelpers.ValidateProtectedEnvironmentGuardrail(
                    httpContext.User,
                    request.Reason,
                    $"protected environment '{env.Slug}'",
                    out reason);

                if (guardrailError is not null)
                {
                    return guardrailError;
                }
            }
            else
            {
                reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
            }

            var validation = ValueTypeValidator.Validate(entry.ValueType, request.Value);
            if (!validation.IsValid)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: validation.Error,
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var actor = RolePolicies.GetActor(httpContext.User);
            return await ApplyOverrideAsync(
                dbContext,
                snapshotCache,
                metrics,
                env,
                entry,
                validation.CanonicalJson!,
                request.ExpectedVersion,
                reason,
                actor,
                cancellationToken);
        })
        .RequireAuthorization(RolePolicies.Editor);

        group.MapDelete("/environments/{slug}/overrides/{key}", async (
            string slug,
            string key,
            int expectedVersion,
            string? reason,
            HttpContext httpContext,
            ConfigDbContext dbContext,
            SnapshotCache snapshotCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            if (expectedVersion < 0)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "expectedVersion must be greater than or equal to 0.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var env = await dbContext.Environments
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Slug == slug, cancellationToken);

            if (env is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Environment '{slug}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var entry = await dbContext.Entries
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Key == key, cancellationToken);

            if (entry is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Entry '{key}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (entry.ArchivedAt.HasValue)
            {
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Entry '{key}' is archived and its overrides cannot be cleared.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            string? trimmedReason;
            if (env.IsProtected)
            {
                var guardrailError = AdminDatabaseHelpers.ValidateProtectedEnvironmentGuardrail(
                    httpContext.User,
                    reason,
                    $"protected environment '{env.Slug}'",
                    out trimmedReason);

                if (guardrailError is not null)
                {
                    return guardrailError;
                }
            }
            else
            {
                trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            }

            var actor = RolePolicies.GetActor(httpContext.User);
            return await ClearOverrideAsync(
                dbContext,
                snapshotCache,
                metrics,
                env,
                entry,
                expectedVersion,
                trimmedReason,
                actor,
                cancellationToken);
        })
        .RequireAuthorization(RolePolicies.Editor);

        group.MapPost("/environments/{slug}/overrides/{key}/rollback", async (
            string slug,
            string key,
            RollbackOverrideRequest request,
            HttpContext httpContext,
            ConfigDbContext dbContext,
            SnapshotCache snapshotCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            if (request.ExpectedVersion < 0)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "expectedVersion must be greater than or equal to 0.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var env = await dbContext.Environments
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Slug == slug, cancellationToken);

            if (env is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Environment '{slug}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var entry = await dbContext.Entries
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Key == key, cancellationToken);

            if (entry is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Entry '{key}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (entry.ArchivedAt.HasValue)
            {
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Entry '{key}' is archived and cannot be rolled back.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            string? trimmedReason;
            if (env.IsProtected)
            {
                var guardrailError = AdminDatabaseHelpers.ValidateProtectedEnvironmentGuardrail(
                    httpContext.User,
                    request.Reason,
                    $"protected environment '{env.Slug}'",
                    out trimmedReason);

                if (guardrailError is not null)
                {
                    return guardrailError;
                }
            }
            else
            {
                trimmedReason = string.IsNullOrWhiteSpace(request.Reason)
                    ? $"Rollback to audit #{request.AuditLogId}"
                    : request.Reason.Trim();
            }

            var auditLog = await dbContext.AuditLogs
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == request.AuditLogId, cancellationToken);

            if (auditLog is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Audit log #{request.AuditLogId} was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (auditLog.EnvironmentId != env.Id ||
                !string.Equals(auditLog.EntryKey, entry.Key, StringComparison.Ordinal))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: $"Audit log #{request.AuditLogId} does not belong to entry '{entry.Key}' in environment '{env.Slug}'.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            if (auditLog.Action is not (AuditAction.OVERRIDE_SET or AuditAction.OVERRIDE_CLEARED))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: $"Audit log #{request.AuditLogId} ({auditLog.Action}) is not an override mutation and cannot be rolled back via this endpoint.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var actor = RolePolicies.GetActor(httpContext.User);
            if (auditLog.PreviousValue is not null)
            {
                var validation = ValueTypeValidator.Validate(entry.ValueType, auditLog.PreviousValue);
                if (!validation.IsValid)
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: validation.Error,
                        statusCode: StatusCodes.Status400BadRequest);
                }

                return await ApplyOverrideAsync(
                    dbContext,
                    snapshotCache,
                    metrics,
                    env,
                    entry,
                    validation.CanonicalJson!,
                    request.ExpectedVersion,
                    trimmedReason,
                    actor,
                    cancellationToken);
            }

            return await ClearOverrideAsync(
                dbContext,
                snapshotCache,
                metrics,
                env,
                entry,
                request.ExpectedVersion,
                trimmedReason,
                actor,
                cancellationToken);
        })
        .RequireAuthorization(RolePolicies.Editor);

        return group;
    }

    private static async Task<IResult> ApplyOverrideAsync(
        ConfigDbContext dbContext,
        SnapshotCache snapshotCache,
        FlagServiceMetrics metrics,
        ConfigEnvironment env,
        ConfigEntry entry,
        string canonicalValue,
        int expectedVersion,
        string? reason,
        ActorInfo actor,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        long newRevision;
        ConfigOverride targetOverride;

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await dbContext.Overrides
                .FirstOrDefaultAsync(
                    o => o.EntryId == entry.Id && o.EnvironmentId == env.Id,
                    cancellationToken);

            var currentVersion = existing?.Version ?? 0;
            if (expectedVersion != currentVersion)
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdminDatabaseHelpers.BuildConflictProblem(
                    existing,
                    $"Override version mismatch for '{entry.Key}' in '{env.Slug}'. Expected {expectedVersion}, current is {currentVersion}.");
            }

            var previousValue = existing?.Value;
            if (existing is null)
            {
                targetOverride = new ConfigOverride
                {
                    EntryId = entry.Id,
                    EnvironmentId = env.Id,
                    Value = canonicalValue,
                    Version = 1,
                    UpdatedAt = now,
                    UpdatedBy = actor.Email
                };
                dbContext.Overrides.Add(targetOverride);
            }
            else
            {
                existing.Value = canonicalValue;
                existing.Version += 1;
                existing.UpdatedAt = now;
                existing.UpdatedBy = actor.Email;
                targetOverride = existing;
            }

            dbContext.AuditLogs.Add(new AuditLog
            {
                OccurredAt = now,
                ActorId = actor.Id,
                ActorEmail = actor.Email,
                EnvironmentId = env.Id,
                EntryKey = entry.Key,
                Action = AuditAction.OVERRIDE_SET,
                PreviousValue = previousValue,
                NewValue = canonicalValue,
                Reason = reason
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            newRevision = await AdminDatabaseHelpers.BumpEnvironmentRevisionAsync(
                dbContext, env.Id, cancellationToken);

            await AdminDatabaseHelpers.NotifyEnvironmentChangedAsync(
                dbContext, env.Id, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || AdminDatabaseHelpers.IsUniqueViolation(ex))
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var latest = await dbContext.Overrides
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    o => o.EntryId == entry.Id && o.EnvironmentId == env.Id,
                    cancellationToken);

            return AdminDatabaseHelpers.BuildConflictProblem(
                latest,
                $"Concurrent modification detected for '{entry.Key}' in '{env.Slug}'. Reload the latest value and retry.");
        }

        snapshotCache.Evict(env.Id);
        metrics.RecordAdminMutation(nameof(AuditAction.OVERRIDE_SET), env.Slug);

        var overrideDto = new OverrideDto(
            JsonElementHelper.ParseRaw(targetOverride.Value),
            targetOverride.Version,
            targetOverride.UpdatedBy,
            targetOverride.UpdatedAt);

        return Results.Ok(new OverrideMutationResponseDto(env.Slug, entry.Key, newRevision, overrideDto));
    }

    private static async Task<IResult> ClearOverrideAsync(
        ConfigDbContext dbContext,
        SnapshotCache snapshotCache,
        FlagServiceMetrics metrics,
        ConfigEnvironment env,
        ConfigEntry entry,
        int expectedVersion,
        string? reason,
        ActorInfo actor,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        long newRevision;

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await dbContext.Overrides
                .FirstOrDefaultAsync(
                    o => o.EntryId == entry.Id && o.EnvironmentId == env.Id,
                    cancellationToken);

            if (existing is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Results.Problem(
                    title: "Not Found",
                    detail: $"No override exists for '{entry.Key}' in '{env.Slug}'.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (expectedVersion != existing.Version)
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdminDatabaseHelpers.BuildConflictProblem(
                    existing,
                    $"Override version mismatch for '{entry.Key}' in '{env.Slug}'. Expected {expectedVersion}, current is {existing.Version}.");
            }

            var previousValue = existing.Value;
            dbContext.Overrides.Remove(existing);

            dbContext.AuditLogs.Add(new AuditLog
            {
                OccurredAt = now,
                ActorId = actor.Id,
                ActorEmail = actor.Email,
                EnvironmentId = env.Id,
                EntryKey = entry.Key,
                Action = AuditAction.OVERRIDE_CLEARED,
                PreviousValue = previousValue,
                NewValue = null,
                Reason = reason
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            newRevision = await AdminDatabaseHelpers.BumpEnvironmentRevisionAsync(
                dbContext, env.Id, cancellationToken);

            await AdminDatabaseHelpers.NotifyEnvironmentChangedAsync(
                dbContext, env.Id, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var latest = await dbContext.Overrides
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    o => o.EntryId == entry.Id && o.EnvironmentId == env.Id,
                    cancellationToken);

            return AdminDatabaseHelpers.BuildConflictProblem(
                latest,
                $"Concurrent modification detected for '{entry.Key}' in '{env.Slug}'. Reload the latest value and retry.");
        }

        snapshotCache.Evict(env.Id);
        metrics.RecordAdminMutation(nameof(AuditAction.OVERRIDE_CLEARED), env.Slug);

        return Results.Ok(new OverrideMutationResponseDto(env.Slug, entry.Key, newRevision, null));
    }
}
