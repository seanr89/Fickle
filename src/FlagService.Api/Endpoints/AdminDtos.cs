using System.Text.Json;
using FlagService.Api.Domain;

namespace FlagService.Api.Endpoints;

public sealed record EnvironmentDto(
    Guid Id,
    string Slug,
    string Name,
    bool IsProtected,
    long Revision,
    DateTimeOffset CreatedAt);

public sealed record OverrideDto(
    JsonElement Value,
    int Version,
    string UpdatedBy,
    DateTimeOffset UpdatedAt);

public sealed record MatrixEntryDto(
    Guid Id,
    string Key,
    ConfigKind Kind,
    ConfigValueType ValueType,
    JsonElement DefaultValue,
    string Description,
    DateTimeOffset? ArchivedAt,
    Dictionary<string, OverrideDto?> Overrides);

public sealed record MatrixResponseDto(
    List<EnvironmentDto> Environments,
    List<MatrixEntryDto> Entries);

public sealed record CreateEnvironmentRequest(
    string? Slug,
    string? Name,
    bool IsProtected);

public sealed record UpdateEnvironmentRequest(
    string? Name,
    bool? IsProtected);

public sealed record CreateEntryRequest(
    string? Key,
    ConfigKind? Kind,
    ConfigValueType? ValueType,
    JsonElement DefaultValue,
    string? Description,
    string? Reason);

public sealed record UpdateEntryRequest(
    string? Description,
    JsonElement DefaultValue,
    string? Reason);

public sealed record ArchiveEntryRequest(string? Reason);

public sealed record SetOverrideRequest(
    JsonElement Value,
    int ExpectedVersion,
    string? Reason);

public sealed record RollbackOverrideRequest(
    long AuditLogId,
    int ExpectedVersion,
    string? Reason);

public sealed record OverrideMutationResponseDto(
    string EnvironmentSlug,
    string EntryKey,
    long Revision,
    OverrideDto? Override);

public sealed record AuditLogDto(
    long Id,
    DateTimeOffset OccurredAt,
    string ActorId,
    string ActorEmail,
    Guid? EnvironmentId,
    string? EnvironmentSlug,
    string EntryKey,
    AuditAction Action,
    JsonElement? PreviousValue,
    JsonElement? NewValue,
    string? Reason);

public sealed record AuditResponseDto(
    List<AuditLogDto> Items,
    long? NextCursor);

public sealed record ApiKeyDto(
    Guid Id,
    Guid EnvironmentId,
    string EnvironmentSlug,
    string Label,
    string KeyPrefix,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt);

public sealed record CreateApiKeyRequest(
    string? EnvironmentSlug,
    string? Label);

public sealed record CreateApiKeyResponseDto(
    Guid Id,
    Guid EnvironmentId,
    string EnvironmentSlug,
    string Label,
    string KeyPrefix,
    DateTimeOffset CreatedAt,
    string RawKey);

public static class JsonElementHelper
{
    public static JsonElement ParseRaw(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static JsonElement? ParseRawNullable(string? json) =>
        json is null ? null : ParseRaw(json);

    public static bool AreJsonValuesEqual(string jsonA, string jsonB)
    {
        using var docA = JsonDocument.Parse(jsonA);
        using var docB = JsonDocument.Parse(jsonB);
        return JsonElement.DeepEquals(docA.RootElement, docB.RootElement);
    }
}
