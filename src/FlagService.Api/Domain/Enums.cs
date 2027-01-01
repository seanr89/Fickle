namespace FlagService.Api.Domain;

public enum ConfigKind
{
    Flag,
    Config
}

public enum ConfigValueType
{
    Boolean,
    String,
    Number,
    Json
}

public enum AuditAction
{
    CREATED,
    DEFAULT_UPDATED,
    OVERRIDE_SET,
    OVERRIDE_CLEARED,
    ARCHIVED
}
