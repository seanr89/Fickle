using System.Text.Json;
using FlagService.Api.Auth;
using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Domain;
using FlagService.Api.Observability;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Endpoints;

public static class AdminEntriesEndpoints
{
    public static RouteGroupBuilder MapAdminEntriesEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/entries", async (
            CreateEntryRequest request,
            HttpContext httpContext,
            ConfigDbContext dbContext,
            SnapshotCache snapshotCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var key = request.Key?.Trim();
            if (!KeyValidator.IsValidEntryKey(key))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "Entry key must match ^[a-z0-9][a-z0-9._-]{2,99}$.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            if (!request.Kind.HasValue)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "Kind is required (Flag or Config).",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            if (!request.ValueType.HasValue)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "ValueType is required (Boolean, String, Number, or Json).",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var validation = ValueTypeValidator.Validate(request.ValueType.Value, request.DefaultValue);
            if (!validation.IsValid)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: validation.Error,
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var exists = await dbContext.Entries
                .AsNoTracking()
                .AnyAsync(e => e.Key == key, cancellationToken);

            if (exists)
            {
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Entry '{key}' already exists.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            var actor = RolePolicies.GetActor(httpContext.User);
            var now = DateTimeOffset.UtcNow;
            var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();

            var entry = new ConfigEntry
            {
                Id = Guid.NewGuid(),
                Key = key!,
                Kind = request.Kind.Value,
                ValueType = request.ValueType.Value,
                DefaultValue = validation.CanonicalJson!,
                Description = request.Description?.Trim() ?? string.Empty,
                CreatedAt = now
            };

            var audit = new AuditLog
            {
                OccurredAt = now,
                ActorId = actor.Id,
                ActorEmail = actor.Email,
                EnvironmentId = null,
                EntryKey = entry.Key,
                Action = AuditAction.CREATED,
                PreviousValue = null,
                NewValue = entry.DefaultValue,
                Reason = reason
            };

            var environments = await dbContext.Environments
                .AsNoTracking()
                .OrderBy(e => e.CreatedAt)
                .ThenBy(e => e.Slug)
                .ToListAsync(cancellationToken);

            List<Guid> bumpedEnvIds;
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                dbContext.Entries.Add(entry);
                dbContext.AuditLogs.Add(audit);
                await dbContext.SaveChangesAsync(cancellationToken);

                var envIds = environments.Select(e => e.Id).ToList();
                bumpedEnvIds = await AdminDatabaseHelpers.BumpEnvironmentsRevisionsAsync(
                    dbContext, envIds, cancellationToken);

                await AdminDatabaseHelpers.NotifyEnvironmentsChangedAsync(
                    dbContext, bumpedEnvIds, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (AdminDatabaseHelpers.IsUniqueViolation(ex))
            {
                await transaction.RollbackAsync(cancellationToken);
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Entry '{key}' already exists.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            foreach (var envId in bumpedEnvIds)
            {
                snapshotCache.Evict(envId);
            }

            metrics.RecordAdminMutation(nameof(AuditAction.CREATED), "global");

            var dto = AdminDatabaseHelpers.ToMatrixEntryDto(entry, environments, []);
            return Results.Created($"/api/admin/entries/{entry.Key}", dto);
        })
        .RequireAuthorization(RolePolicies.Editor);

        group.MapPatch("/entries/{key}", async (
            string key,
            UpdateEntryRequest request,
            HttpContext httpContext,
            ConfigDbContext dbContext,
            SnapshotCache snapshotCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var entry = await dbContext.Entries
                .Include(e => e.Overrides)
                .FirstOrDefaultAsync(e => e.Key == key, cancellationToken);

            if (entry is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Entry '{key}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var environments = await dbContext.Environments
                .AsNoTracking()
                .OrderBy(e => e.CreatedAt)
                .ThenBy(e => e.Slug)
                .ToListAsync(cancellationToken);

            var hasDefaultUpdate = request.DefaultValue.ValueKind != JsonValueKind.Undefined;
            string? canonicalNewDefault = null;

            if (hasDefaultUpdate)
            {
                if (entry.ArchivedAt.HasValue)
                {
                    return Results.Problem(
                        title: "Conflict",
                        detail: $"Entry '{key}' is archived and its default value cannot be updated.",
                        statusCode: StatusCodes.Status409Conflict);
                }

                var validation = ValueTypeValidator.Validate(entry.ValueType, request.DefaultValue);
                if (!validation.IsValid)
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: validation.Error,
                        statusCode: StatusCodes.Status400BadRequest);
                }

                canonicalNewDefault = validation.CanonicalJson!;
            }

            var defaultValueChanged = hasDefaultUpdate &&
                !string.Equals(canonicalNewDefault, entry.DefaultValue, StringComparison.Ordinal);

            if (!defaultValueChanged)
            {
                if (request.Description is not null)
                {
                    entry.Description = request.Description.Trim();
                    await dbContext.SaveChangesAsync(cancellationToken);
                }

                return Results.Ok(AdminDatabaseHelpers.ToMatrixEntryDto(entry, environments, entry.Overrides));
            }

            var overriddenEnvIds = entry.Overrides.Select(o => o.EnvironmentId).ToHashSet();
            var inheritingEnvs = environments.Where(e => !overriddenEnvIds.Contains(e.Id)).ToList();
            var affectsProtected = inheritingEnvs.Any(e => e.IsProtected);

            string? reason;
            if (affectsProtected)
            {
                var guardrailError = AdminDatabaseHelpers.ValidateProtectedEnvironmentGuardrail(
                    httpContext.User,
                    request.Reason,
                    "default value inherited by a protected environment",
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

            var actor = RolePolicies.GetActor(httpContext.User);
            var previousDefault = entry.DefaultValue;
            var now = DateTimeOffset.UtcNow;

            List<Guid> bumpedEnvIds;
            await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
            {
                entry.DefaultValue = canonicalNewDefault!;
                if (request.Description is not null)
                {
                    entry.Description = request.Description.Trim();
                }

                dbContext.AuditLogs.Add(new AuditLog
                {
                    OccurredAt = now,
                    ActorId = actor.Id,
                    ActorEmail = actor.Email,
                    EnvironmentId = null,
                    EntryKey = entry.Key,
                    Action = AuditAction.DEFAULT_UPDATED,
                    PreviousValue = previousDefault,
                    NewValue = canonicalNewDefault,
                    Reason = reason
                });

                await dbContext.SaveChangesAsync(cancellationToken);

                var inheritingIds = inheritingEnvs.Select(e => e.Id).ToList();
                bumpedEnvIds = await AdminDatabaseHelpers.BumpEnvironmentsRevisionsAsync(
                    dbContext, inheritingIds, cancellationToken);

                await AdminDatabaseHelpers.NotifyEnvironmentsChangedAsync(
                    dbContext, bumpedEnvIds, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }

            foreach (var envId in bumpedEnvIds)
            {
                snapshotCache.Evict(envId);
            }

            metrics.RecordAdminMutation(nameof(AuditAction.DEFAULT_UPDATED), "global");

            return Results.Ok(AdminDatabaseHelpers.ToMatrixEntryDto(entry, environments, entry.Overrides));
        })
        .RequireAuthorization(RolePolicies.Editor);

        group.MapPost("/entries/{key}/archive", async (
            string key,
            ArchiveEntryRequest? request,
            HttpContext httpContext,
            ConfigDbContext dbContext,
            SnapshotCache snapshotCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var entry = await dbContext.Entries
                .Include(e => e.Overrides)
                .FirstOrDefaultAsync(e => e.Key == key, cancellationToken);

            if (entry is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Entry '{key}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var environments = await dbContext.Environments
                .AsNoTracking()
                .OrderBy(e => e.CreatedAt)
                .ThenBy(e => e.Slug)
                .ToListAsync(cancellationToken);

            if (entry.ArchivedAt.HasValue)
            {
                return Results.Ok(AdminDatabaseHelpers.ToMatrixEntryDto(entry, environments, entry.Overrides));
            }

            var hasProtectedEnv = environments.Any(e => e.IsProtected);
            string? reason;
            if (hasProtectedEnv)
            {
                var guardrailError = AdminDatabaseHelpers.ValidateProtectedEnvironmentGuardrail(
                    httpContext.User,
                    request?.Reason,
                    "entry archival while a protected environment exists",
                    out reason);

                if (guardrailError is not null)
                {
                    return guardrailError;
                }
            }
            else
            {
                reason = string.IsNullOrWhiteSpace(request?.Reason) ? null : request.Reason.Trim();
            }

            var actor = RolePolicies.GetActor(httpContext.User);
            var now = DateTimeOffset.UtcNow;

            List<Guid> bumpedEnvIds;
            await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
            {
                entry.ArchivedAt = now;

                dbContext.AuditLogs.Add(new AuditLog
                {
                    OccurredAt = now,
                    ActorId = actor.Id,
                    ActorEmail = actor.Email,
                    EnvironmentId = null,
                    EntryKey = entry.Key,
                    Action = AuditAction.ARCHIVED,
                    PreviousValue = entry.DefaultValue,
                    NewValue = null,
                    Reason = reason
                });

                await dbContext.SaveChangesAsync(cancellationToken);

                var envIds = environments.Select(e => e.Id).ToList();
                bumpedEnvIds = await AdminDatabaseHelpers.BumpEnvironmentsRevisionsAsync(
                    dbContext, envIds, cancellationToken);

                await AdminDatabaseHelpers.NotifyEnvironmentsChangedAsync(
                    dbContext, bumpedEnvIds, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }

            foreach (var envId in bumpedEnvIds)
            {
                snapshotCache.Evict(envId);
            }

            metrics.RecordAdminMutation(nameof(AuditAction.ARCHIVED), "global");

            return Results.Ok(AdminDatabaseHelpers.ToMatrixEntryDto(entry, environments, entry.Overrides));
        })
        .RequireAuthorization(RolePolicies.Editor);

        return group;
    }
}
