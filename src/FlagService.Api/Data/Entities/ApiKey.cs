namespace FlagService.Api.Data.Entities;

public sealed class ApiKey
{
    public Guid Id { get; set; }
    public Guid EnvironmentId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string KeyPrefix { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ConfigEnvironment Environment { get; set; } = null!;
}
