using FlagService.Api.Data;
using FlagService.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Endpoints;

public static class AdminMatrixEndpoints
{
    public static RouteGroupBuilder MapAdminMatrixEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/matrix", async (
            string? kind,
            string? valueType,
            string? search,
            bool? includeArchived,
            ConfigDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            ConfigKind? parsedKind = null;
            if (!string.IsNullOrWhiteSpace(kind))
            {
                if (!Enum.TryParse<ConfigKind>(kind.Trim(), ignoreCase: true, out var k))
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: $"Invalid kind filter '{kind}'. Allowed values: Flag, Config.",
                        statusCode: StatusCodes.Status400BadRequest);
                }
                parsedKind = k;
            }

            ConfigValueType? parsedValueType = null;
            if (!string.IsNullOrWhiteSpace(valueType))
            {
                if (!Enum.TryParse<ConfigValueType>(valueType.Trim(), ignoreCase: true, out var vt))
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: $"Invalid valueType filter '{valueType}'. Allowed values: Boolean, String, Number, Json.",
                        statusCode: StatusCodes.Status400BadRequest);
                }
                parsedValueType = vt;
            }

            // Query 1: All environments in deterministic display order.
            var environments = await dbContext.Environments
                .AsNoTracking()
                .OrderBy(e => e.CreatedAt)
                .ThenBy(e => e.Slug)
                .ToListAsync(cancellationToken);

            // Query 2: Filtered entries with their overrides.
            var entriesQuery = dbContext.Entries
                .AsNoTracking()
                .Include(e => e.Overrides)
                .AsQueryable();

            if (includeArchived != true)
            {
                entriesQuery = entriesQuery.Where(e => e.ArchivedAt == null);
            }

            if (parsedKind.HasValue)
            {
                entriesQuery = entriesQuery.Where(e => e.Kind == parsedKind.Value);
            }

            if (parsedValueType.HasValue)
            {
                entriesQuery = entriesQuery.Where(e => e.ValueType == parsedValueType.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                var escaped = EscapeLikePattern(term);
                var pattern = $"%{escaped}%";
                entriesQuery = entriesQuery.Where(e =>
                    EF.Functions.ILike(e.Key, pattern, "\\") ||
                    EF.Functions.ILike(e.Description, pattern, "\\"));
            }

            var entries = await entriesQuery
                .OrderBy(e => e.Key)
                .ToListAsync(cancellationToken);

            var envDtos = environments
                .Select(e => new EnvironmentDto(e.Id, e.Slug, e.Name, e.IsProtected, e.Revision, e.CreatedAt))
                .ToList();

            var entryDtos = entries
                .Select(e => AdminDatabaseHelpers.ToMatrixEntryDto(e, environments, e.Overrides))
                .ToList();

            return Results.Ok(new MatrixResponseDto(envDtos, entryDtos));
        });

        return group;
    }

    internal static string EscapeLikePattern(string input) =>
        input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
