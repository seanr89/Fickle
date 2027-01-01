using FlagService.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Data;

public sealed class ConfigDbContext(DbContextOptions<ConfigDbContext> options) : DbContext(options)
{
    public DbSet<ConfigEnvironment> Environments => Set<ConfigEnvironment>();
    public DbSet<ConfigEntry> Entries => Set<ConfigEntry>();
    public DbSet<ConfigOverride> Overrides => Set<ConfigOverride>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ConfigEnvironment>(entity =>
        {
            entity.ToTable("environments");
            entity.HasKey(x => x.Id).HasName("pk_environments");
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Slug).HasColumnName("slug").IsRequired();
            entity.Property(x => x.Name).HasColumnName("name").IsRequired();
            entity.Property(x => x.IsProtected).HasColumnName("is_protected").IsRequired();
            // Intentionally NOT a concurrency token (Section 3.1 of implementation_plan.md):
            // Revision is bumped atomically in SQL (`SET revision = revision + 1`).
            entity.Property(x => x.Revision).HasColumnName("revision").IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            entity.HasIndex(x => x.Slug)
                .IsUnique()
                .HasDatabaseName("ix_environments_slug");
        });

        modelBuilder.Entity<ConfigEntry>(entity =>
        {
            entity.ToTable("config_entries");
            entity.HasKey(x => x.Id).HasName("pk_config_entries");
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Key).HasColumnName("key").IsRequired();
            entity.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>().IsRequired();
            entity.Property(x => x.ValueType).HasColumnName("value_type").HasConversion<string>().IsRequired();
            entity.Property(x => x.DefaultValue).HasColumnName("default_value").HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.Description).HasColumnName("description").IsRequired();
            entity.Property(x => x.ArchivedAt).HasColumnName("archived_at");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            entity.HasIndex(x => x.Key)
                .IsUnique()
                .HasDatabaseName("ix_config_entries_key");
        });

        modelBuilder.Entity<ConfigOverride>(entity =>
        {
            entity.ToTable("config_overrides");
            entity.HasKey(x => new { x.EntryId, x.EnvironmentId }).HasName("pk_config_overrides");
            entity.Property(x => x.EntryId).HasColumnName("entry_id").IsRequired();
            entity.Property(x => x.EnvironmentId).HasColumnName("environment_id").IsRequired();
            entity.Property(x => x.Value).HasColumnName("value").HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().IsRequired();
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(x => x.UpdatedBy).HasColumnName("updated_by").IsRequired();

            entity.HasOne(x => x.Entry)
                .WithMany(x => x.Overrides)
                .HasForeignKey(x => x.EntryId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_config_overrides_config_entries_entry_id");

            entity.HasOne(x => x.Environment)
                .WithMany(x => x.Overrides)
                .HasForeignKey(x => x.EnvironmentId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_config_overrides_environments_environment_id");

            entity.HasIndex(x => x.EnvironmentId)
                .HasDatabaseName("ix_config_overrides_environment_id");
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(x => x.Id).HasName("pk_audit_logs");
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.OccurredAt).HasColumnName("occurred_at").IsRequired();
            entity.Property(x => x.ActorId).HasColumnName("actor_id").IsRequired();
            entity.Property(x => x.ActorEmail).HasColumnName("actor_email").IsRequired();
            entity.Property(x => x.EnvironmentId).HasColumnName("environment_id");
            entity.Property(x => x.EntryKey).HasColumnName("entry_key").IsRequired();
            entity.Property(x => x.Action).HasColumnName("action").HasConversion<string>().IsRequired();
            entity.Property(x => x.PreviousValue).HasColumnName("previous_value").HasColumnType("jsonb");
            entity.Property(x => x.NewValue).HasColumnName("new_value").HasColumnType("jsonb");
            entity.Property(x => x.Reason).HasColumnName("reason");

            entity.HasOne(x => x.Environment)
                .WithMany(x => x.AuditLogs)
                .HasForeignKey(x => x.EnvironmentId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_audit_logs_environments_environment_id");

            entity.HasIndex(x => new { x.EntryKey, x.OccurredAt })
                .IsDescending(false, true)
                .HasDatabaseName("ix_audit_logs_entry_key_occurred_at");

            entity.HasIndex(x => new { x.EnvironmentId, x.OccurredAt })
                .IsDescending(false, true)
                .HasDatabaseName("ix_audit_logs_environment_id_occurred_at");
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.ToTable("api_keys");
            entity.HasKey(x => x.Id).HasName("pk_api_keys");
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.EnvironmentId).HasColumnName("environment_id").IsRequired();
            entity.Property(x => x.Label).HasColumnName("label").IsRequired();
            entity.Property(x => x.KeyPrefix).HasColumnName("key_prefix").IsRequired();
            entity.Property(x => x.KeyHash).HasColumnName("key_hash").IsRequired();
            entity.Property(x => x.RevokedAt).HasColumnName("revoked_at");
            entity.Property(x => x.LastUsedAt).HasColumnName("last_used_at");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            entity.HasOne(x => x.Environment)
                .WithMany(x => x.ApiKeys)
                .HasForeignKey(x => x.EnvironmentId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_api_keys_environments_environment_id");

            entity.HasIndex(x => x.KeyHash)
                .IsUnique()
                .HasDatabaseName("ix_api_keys_key_hash");

            entity.HasIndex(x => x.EnvironmentId)
                .HasDatabaseName("ix_api_keys_environment_id");
        });
    }

    public override int SaveChanges()
    {
        EnsureAuditLogsAreAppendOnly();
        return base.SaveChanges();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureAuditLogsAreAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        EnsureAuditLogsAreAppendOnly();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnsureAuditLogsAreAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnsureAuditLogsAreAppendOnly()
    {
        var hasForbiddenAuditMutation = ChangeTracker.Entries<AuditLog>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);

        if (hasForbiddenAuditMutation)
        {
            throw new InvalidOperationException(
                "Audit logs are append-only and cannot be modified or deleted.");
        }
    }
}
