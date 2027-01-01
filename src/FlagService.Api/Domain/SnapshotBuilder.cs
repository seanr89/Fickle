using System.Buffers;
using System.Text.Json;
using FlagService.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Domain;

public sealed record SnapshotEntry(string Key, string RawJsonValue);

public sealed record CachedSnapshot(
    Guid EnvironmentId,
    string EnvironmentSlug,
    long Revision,
    string ETag,
    ReadOnlyMemory<byte> Utf8JsonBytes);

public sealed record SnapshotEnvironmentRow(Guid Id, string Slug, long Revision, List<SnapshotEntry> Entries);

public sealed class SnapshotBuilder(ConfigDbContext dbContext)
{
    internal static IQueryable<SnapshotEnvironmentRow> BuildQuery(ConfigDbContext dbContext, Guid environmentId) =>
        dbContext.Environments
            .AsNoTracking()
            .Where(e => e.Id == environmentId)
            .Select(e => new SnapshotEnvironmentRow(
                e.Id,
                e.Slug,
                e.Revision,
                (
                    from entry in dbContext.Entries.AsNoTracking()
                    where entry.ArchivedAt == null
                    join ov in dbContext.Overrides.AsNoTracking().Where(o => o.EnvironmentId == e.Id)
                        on entry.Id equals ov.EntryId into ovGroup
                    from ov in ovGroup.DefaultIfEmpty()
                    orderby entry.Key
                    select new SnapshotEntry(entry.Key, ov != null ? ov.Value : entry.DefaultValue)
                ).ToList()));

    public async Task<CachedSnapshot?> BuildAsync(Guid environmentId, CancellationToken cancellationToken = default)
    {
        var data = await BuildQuery(dbContext, environmentId)
            .FirstOrDefaultAsync(cancellationToken);

        if (data is null)
        {
            return null;
        }

        return Serialize(data.Id, data.Slug, data.Revision, data.Entries);
    }

    public static CachedSnapshot Serialize(
        Guid environmentId,
        string environmentSlug,
        long revision,
        IEnumerable<SnapshotEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("environment", environmentSlug);
            writer.WriteNumber("revision", revision);
            writer.WriteStartObject("values");

            foreach (var entry in entries)
            {
                writer.WritePropertyName(entry.Key);
                writer.WriteRawValue(entry.RawJsonValue, skipInputValidation: true);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var etag = FormatETag(revision);
        return new CachedSnapshot(
            environmentId,
            environmentSlug,
            revision,
            etag,
            buffer.WrittenSpan.ToArray());
    }

    public static string FormatETag(long revision) => $"\"{revision}\"";
}
