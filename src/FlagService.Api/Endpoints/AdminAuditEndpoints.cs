using FlagService.Api.Data;
using FlagService.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Endpoints;

public static class AdminAuditEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static RouteGroupBuilder MapAdminAuditEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/audit", async (
            string? env,
            string? key,
            string? actor,
            string? action,
            long? cursor,
            int? limit,
            ConfigDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            AuditAction? parsedAction = null;
            if (!string.IsNullOrWhiteSpace(action))
            {
                if (!Enum.TryParse<AuditAction>(action.Trim(), ignoreCase: true, out var a))
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: $"Invalid action filter '{action}'.",
                        statusCode: StatusCodes.Status400BadRequest);
                }
                parsedAction = a;
            }

            var pageSize = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

            var query = dbContext.AuditLogs
                .AsNoTracking()
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(env))
            {
                var slug = env.Trim();
                var envId = await dbContext.Environments
                    .AsNoTracking()
                    .Where(e => e.Slug == slug)
                    .Select(e => (Guid?)e.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (envId is null)
                {
                    return Results.Ok(new AuditResponseDto([], null));
                }

                query = query.Where(a => a.EnvironmentId == envId.Value);
            }

            if (!string.IsNullOrWhiteSpace(key))
            {
                var trimmedKey = key.Trim();
                query = query.Where(a => a.EntryKey.StartsWith(trimmedKey));
            }

            if (!string.IsNullOrWhiteSpace(actor))
            {
                var term = actor.Trim();
                var pattern = $"%{AdminMatrixEndpoints.EscapeLikePattern(term)}%";
                query = query.Where(a =>
                    EF.Functions.ILike(a.ActorEmail, pattern, "\\") ||
                    EF.Functions.ILike(a.ActorId, pattern, "\\"));
            }

            if (parsedAction.HasValue)
            {
                query = query.Where(a => a.Action == parsedAction.Value);
            }

            if (cursor.HasValue)
            {
                query = query.Where(a => a.Id < cursor.Value);
            }

            var rows = await query
                .OrderByDescending(a => a.Id)
                .Take(pageSize + 1)
                .Select(a => new
                {
                    a.Id,
                    a.OccurredAt,
                    a.ActorId,
                    a.ActorEmail,
                    a.EnvironmentId,
                    EnvironmentSlug = a.Environment != null ? a.Environment.Slug : null,
                    a.EntryKey,
                    a.Action,
                    a.PreviousValue,
                    a.NewValue,
                    a.Reason
                })
                .ToListAsync(cancellationToken);

            long? nextCursor = null;
            if (rows.Count > pageSize)
            {
                rows.RemoveAt(pageSize);
                nextCursor = rows[^1].Id;
            }

            var items = rows
                .Select(r => new AuditLogDto(
                    r.Id,
                    r.OccurredAt,
                    r.ActorId,
                    r.ActorEmail,
                    r.EnvironmentId,
                    r.EnvironmentSlug,
                    r.EntryKey,
                    r.Action,
                    JsonElementHelper.ParseRawNullable(r.PreviousValue),
                    JsonElementHelper.ParseRawNullable(r.NewValue),
                    r.Reason))
                .ToList();

            return Results.Ok(new AuditResponseDto(items, nextCursor));
        });

        return group;
    }
}
