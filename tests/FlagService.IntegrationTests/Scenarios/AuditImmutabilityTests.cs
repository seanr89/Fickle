using FlagService.Api.Domain;
using FlagService.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class AuditImmutabilityTests(PostgresContainerFixture fixture) : IAsyncLifetime
{
    private FlagServiceAppFactory _factory = null!;

    public async Task InitializeAsync()
    {
        await fixture.ResetAndSeedAsync();
        _factory = new FlagServiceAppFactory(fixture.ConnectionString, listenerEnabled: true);
        await _factory.WaitForReadyAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task DirectSqlUpdateAndDeleteOnAuditLogs_AreBlockedByTrigger()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "audit.immutable_key", ConfigKind.Flag, ConfigValueType.Boolean, "true", reason: "original");

        await using var connection = await fixture.OpenRawConnectionAsync();
        long auditId;
        await using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.CommandText = "SELECT id FROM audit_logs WHERE entry_key = 'audit.immutable_key' LIMIT 1";
            var scalar = await selectCmd.ExecuteScalarAsync();
            auditId = Convert.ToInt64(scalar, System.Globalization.CultureInfo.InvariantCulture);
        }

        // Direct SQL UPDATE must fail via prevent_audit_log_mutation() trigger.
        var updateException = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var updateCmd = connection.CreateCommand();
            updateCmd.CommandText = "UPDATE audit_logs SET reason = 'tampered' WHERE id = @id";
            updateCmd.Parameters.AddWithValue("id", auditId);
            await updateCmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("append-only", updateException.MessageText, StringComparison.OrdinalIgnoreCase);

        // Direct SQL DELETE must fail via prevent_audit_log_mutation() trigger.
        var deleteException = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var deleteCmd = connection.CreateCommand();
            deleteCmd.CommandText = "DELETE FROM audit_logs WHERE id = @id";
            deleteCmd.Parameters.AddWithValue("id", auditId);
            await deleteCmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("append-only", deleteException.MessageText, StringComparison.OrdinalIgnoreCase);

        // Confirm row remains intact.
        await using var verifyDb = fixture.CreateDbContext();
        var row = await verifyDb.AuditLogs.AsNoTracking().SingleAsync(a => a.Id == auditId);
        Assert.Equal("original", row.Reason);
    }

    [Fact]
    public async Task EfCoreSaveChanges_ModifyingOrDeletingAuditLog_ThrowsInvalidOperationException()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "audit.ef_guard_key", ConfigKind.Flag, ConfigValueType.Boolean, "false", reason: "initial");

        await using (var db = fixture.CreateDbContext())
        {
            var row = await db.AuditLogs.FirstAsync(a => a.EntryKey == "audit.ef_guard_key");
            row.Reason = "tampered";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = fixture.CreateDbContext())
        {
            var row = await db.AuditLogs.FirstAsync(a => a.EntryKey == "audit.ef_guard_key");
            db.AuditLogs.Remove(row);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }
}
