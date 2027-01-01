namespace FlagService.Api.Data.Entities;

public sealed class ConfigEnvironment
{
    public Guid Id { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsProtected { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<ConfigOverride> Overrides { get; set; } = new List<ConfigOverride>();
    public ICollection<ApiKey> ApiKeys { get; set; } = new List<ApiKey>();
    public ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
}
