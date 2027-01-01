using FlagService.Api.Domain;

namespace FlagService.Api.Data.Entities;

public sealed class ConfigEntry
{
    public Guid Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public ConfigKind Kind { get; set; }
    public ConfigValueType ValueType { get; set; }
    public string DefaultValue { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<ConfigOverride> Overrides { get; set; } = new List<ConfigOverride>();
}
