using System.Net;
using System.Net.Http.Json;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class AuditAtomicityTests(PostgresContainerFixture fixture) : IAsyncLifetime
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
    public async Task SetOverride_WhenPgNotifyFailsMidTransaction_RollsBackOverrideRevisionAndAuditLog()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "atomicity.notify_fail", ConfigKind.Flag, ConfigValueType.Boolean, "false");

        var devBefore = await IntegrationTestHelpers.GetEnvironmentAsync(admin, "dev");
        int auditCountBefore;
        await using (var db = fixture.CreateDbContext())
        {
            auditCountBefore = await db.AuditLogs.CountAsync(a => a.EntryKey == "atomicity.notify_fail");
        }

        // Inject a failure right after override upsert, audit insert, and revision bump, before COMMIT.
        _factory.SqlInterceptor.InjectFaultOnce(
            sql => sql.Contains("pg_notify", StringComparison.OrdinalIgnoreCase),
            () => new InvalidOperationException("Simulated mid-transaction pg_notify failure."));

        using var response = await admin.PutAsJsonAsync(
            "/api/admin/environments/dev/overrides/atomicity.notify_fail",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("true"), ExpectedVersion: 0, Reason: "should rollback"),
            IntegrationTestJson.Options);

        await response.AssertProblemDetailsAsync(HttpStatusCode.InternalServerError);

        await using var verifyDb = fixture.CreateDbContext();
        var envAfter = await verifyDb.Environments.AsNoTracking().SingleAsync(e => e.Slug == "dev");
        var entry = await verifyDb.Entries.AsNoTracking().SingleAsync(e => e.Key == "atomicity.notify_fail");
        var ovAfter = await verifyDb.Overrides.AsNoTracking()
            .FirstOrDefaultAsync(o => o.EntryId == entry.Id && o.EnvironmentId == envAfter.Id);
        var auditCountAfter = await verifyDb.AuditLogs.AsNoTracking()
            .CountAsync(a => a.EntryKey == "atomicity.notify_fail");

        Assert.Null(ovAfter);
        Assert.Equal(devBefore.Revision, envAfter.Revision);
        Assert.Equal(auditCountBefore, auditCountAfter);
    }

    [Fact]
    public async Task SetOverride_WhenAuditLogInsertFailsMidTransaction_RollsBackOverrideAndRevision()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "atomicity.audit_fail", ConfigKind.Config, ConfigValueType.String, "\"baseline\"");

        var initial = await IntegrationTestHelpers.SetOverrideAsync(
            admin, "dev", "atomicity.audit_fail", "\"v1\"", expectedVersion: 0);

        var revisionBefore = initial.Revision;
        int auditCountBefore;
        await using (var db = fixture.CreateDbContext())
        {
            auditCountBefore = await db.AuditLogs.CountAsync(a => a.EntryKey == "atomicity.audit_fail");
        }

        _factory.SqlInterceptor.InjectFaultOnce(
            sql => sql.Contains("INSERT INTO audit_logs", StringComparison.OrdinalIgnoreCase),
            () => new InvalidOperationException("Simulated audit_logs insert failure."));

        using var response = await admin.PutAsJsonAsync(
            "/api/admin/environments/dev/overrides/atomicity.audit_fail",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("\"v2\""), ExpectedVersion: 1, Reason: "should rollback"),
            IntegrationTestJson.Options);

        await response.AssertProblemDetailsAsync(HttpStatusCode.InternalServerError);

        await using var verifyDb = fixture.CreateDbContext();
        var envAfter = await verifyDb.Environments.AsNoTracking().SingleAsync(e => e.Slug == "dev");
        var entry = await verifyDb.Entries.AsNoTracking().SingleAsync(e => e.Key == "atomicity.audit_fail");
        var ovAfter = await verifyDb.Overrides.AsNoTracking()
            .SingleAsync(o => o.EntryId == entry.Id && o.EnvironmentId == envAfter.Id);
        var auditCountAfter = await verifyDb.AuditLogs.AsNoTracking()
            .CountAsync(a => a.EntryKey == "atomicity.audit_fail");

        Assert.Equal(1, ovAfter.Version);
        Assert.Equal("\"v1\"", ovAfter.Value);
        Assert.Equal(revisionBefore, envAfter.Revision);
        Assert.Equal(auditCountBefore, auditCountAfter);
    }
}
