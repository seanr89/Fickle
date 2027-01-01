namespace FlagService.Api.Data.Entities;

public sealed class ConfigOverride
{
    public Guid EntryId { get; set; }
    public Guid EnvironmentId { get; set; }
    public string Value { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;

    public ConfigEntry Entry { get; set; } = null!;
    public ConfigEnvironment Environment { get; set; } = null!;
}
