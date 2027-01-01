using System.Net;
using System.Net.Http.Json;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class ProtectedEnvironmentGuardrailTests(PostgresContainerFixture fixture) : IAsyncLifetime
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
    public async Task ProdOverride_EditorGets403_AdminBlankReasonGets400_AdminValidReasonSucceedsAndAudits()
    {
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor", "editor@fickle.local");
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin", "admin@fickle.local");

        await IntegrationTestHelpers.CreateEntryAsync(
            editor, "guardrail.prod_flag", ConfigKind.Flag, ConfigValueType.Boolean, "false");

        // Editor editing protected prod -> 403 Forbidden.
        using var editorResponse = await editor.PutAsJsonAsync(
            "/api/admin/environments/prod/overrides/guardrail.prod_flag",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("true"), ExpectedVersion: 0, Reason: "Please let me"),
            IntegrationTestJson.Options);
        await editorResponse.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);

        // Admin editing protected prod with blank/whitespace reason -> 400 Bad Request.
        using var blankReasonResponse = await admin.PutAsJsonAsync(
            "/api/admin/environments/prod/overrides/guardrail.prod_flag",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("true"), ExpectedVersion: 0, Reason: "   "),
            IntegrationTestJson.Options);
        await blankReasonResponse.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);

        // Admin editing protected prod with valid reason -> 200 OK and reason stored in audit_logs.
        const string expectedReason = "Incident #404 emergency mitigation";
        using var adminResponse = await admin.PutAsJsonAsync(
            "/api/admin/environments/prod/overrides/guardrail.prod_flag",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("true"), ExpectedVersion: 0, Reason: expectedReason),
            IntegrationTestJson.Options);
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);

        var mutation = await adminResponse.Content.ReadFromJsonAsync<OverrideMutationResponseDto>(IntegrationTestJson.Options);
        Assert.NotNull(mutation);
        Assert.NotNull(mutation.Override);
        Assert.True(mutation.Override.Value.GetBoolean());
        Assert.Equal(1, mutation.Override.Version);

        await using var verifyDb = fixture.CreateDbContext();
        var prod = await verifyDb.Environments.AsNoTracking().SingleAsync(e => e.Slug == "prod");
        var audit = await verifyDb.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .FirstAsync(a => a.EntryKey == "guardrail.prod_flag" && a.EnvironmentId == prod.Id);

        Assert.Equal(AuditAction.OVERRIDE_SET, audit.Action);
        Assert.Equal(expectedReason, audit.Reason);
        Assert.Equal("admin@fickle.local", audit.ActorEmail);
        Assert.Null(audit.PreviousValue);
        Assert.Equal("true", audit.NewValue);
    }

    [Fact]
    public async Task ProdEntryDefaultUpdateAndArchive_EnforceAdminAndReasonGuardrails()
    {
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor", "editor@fickle.local");
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin", "admin@fickle.local");

        await IntegrationTestHelpers.CreateEntryAsync(
            editor, "guardrail.default_change", ConfigKind.Config, ConfigValueType.Number, "10");

        // Changing default inherited by protected prod: Editor -> 403.
        using var editorPatch = await editor.PatchAsJsonAsync(
            "/api/admin/entries/guardrail.default_change",
            new UpdateEntryRequest(null, IntegrationTestHelpers.RawJson("20"), "change default"),
            IntegrationTestJson.Options);
        await editorPatch.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);

        // Admin without reason -> 400.
        using var adminPatchNoReason = await admin.PatchAsJsonAsync(
            "/api/admin/entries/guardrail.default_change",
            new UpdateEntryRequest(null, IntegrationTestHelpers.RawJson("20"), ""),
            IntegrationTestJson.Options);
        await adminPatchNoReason.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);

        // Archiving entry while protected prod exists: Editor -> 403.
        using var editorArchive = await editor.PostAsJsonAsync(
            "/api/admin/entries/guardrail.default_change/archive",
            new ArchiveEntryRequest("cleanup"),
            IntegrationTestJson.Options);
        await editorArchive.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);

        // Admin archiving without reason -> 400.
        using var adminArchiveNoReason = await admin.PostAsJsonAsync(
            "/api/admin/entries/guardrail.default_change/archive",
            new ArchiveEntryRequest(null),
            IntegrationTestJson.Options);
        await adminArchiveNoReason.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);
    }
}
