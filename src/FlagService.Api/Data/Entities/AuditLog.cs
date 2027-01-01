using FlagService.Api.Domain;

namespace FlagService.Api.Data.Entities;

public sealed class AuditLog
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string ActorEmail { get; set; } = string.Empty;
    public Guid? EnvironmentId { get; set; }
    public string EntryKey { get; set; } = string.Empty;
    public AuditAction Action { get; set; }
    public string? PreviousValue { get; set; }
    public string? NewValue { get; set; }
    public string? Reason { get; set; }

    public ConfigEnvironment? Environment { get; set; }
}
