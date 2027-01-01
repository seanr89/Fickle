using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FlagService.Api.Auth;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class EndToEndApiTests(PostgresContainerFixture fixture) : IAsyncLifetime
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
    public async Task HealthProbes_LiveAndReady_Return200()
    {
        using var client = _factory.CreateAnonymousClient();

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        var liveJson = await live.ReadJsonElementAsync();
        Assert.Equal("ok", liveJson.GetProperty("status").GetString());

        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var readyJson = await ready.ReadJsonElementAsync();
        Assert.Equal("healthy", readyJson.GetProperty("status").GetString());
    }

    [Fact]
    public async Task MatrixEndpoint_SupportsFiltersAndReturnsRawNonDoubleSerializedJson()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");

        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "matrix.flag_bool", ConfigKind.Flag, ConfigValueType.Boolean, "true", "Checkout toggle");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "matrix.cfg_json", ConfigKind.Config, ConfigValueType.Json, """{"retries":3,"tags":["a","b"]}""", "Retry policy");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "matrix.cfg_archived", ConfigKind.Config, ConfigValueType.Number, "42", "Legacy limit");

        await IntegrationTestHelpers.SetOverrideAsync(
            admin, "dev", "matrix.cfg_json", """{"retries":5,"tags":["x"]}""", expectedVersion: 0);

        using (var archiveResp = await admin.PostAsJsonAsync(
            "/api/admin/entries/matrix.cfg_archived/archive",
            new ArchiveEntryRequest("retire legacy"),
            IntegrationTestJson.Options))
        {
            Assert.Equal(HttpStatusCode.OK, archiveResp.StatusCode);
        }

        // Default matrix excludes archived and returns raw JSON types (not escaped strings).
        var matrix = await admin.GetFromJsonAsync<MatrixResponseDto>(
            "/api/admin/matrix",
            IntegrationTestJson.Options);
        Assert.NotNull(matrix);
        Assert.Equal(3, matrix.Environments.Count);
        Assert.Equal(2, matrix.Entries.Count);

        var boolEntry = matrix.Entries.Single(e => e.Key == "matrix.flag_bool");
        Assert.Equal(JsonValueKind.True, boolEntry.DefaultValue.ValueKind);
        Assert.Null(boolEntry.Overrides["dev"]);

        var jsonEntry = matrix.Entries.Single(e => e.Key == "matrix.cfg_json");
        Assert.Equal(JsonValueKind.Object, jsonEntry.DefaultValue.ValueKind);
        Assert.Equal(3, jsonEntry.DefaultValue.GetProperty("retries").GetInt32());
        Assert.NotNull(jsonEntry.Overrides["dev"]);
        Assert.Equal(JsonValueKind.Object, jsonEntry.Overrides["dev"]!.Value.ValueKind);
        Assert.Equal(5, jsonEntry.Overrides["dev"]!.Value.GetProperty("retries").GetInt32());

        // includeArchived=true includes archived entry.
        var withArchived = await admin.GetFromJsonAsync<MatrixResponseDto>(
            "/api/admin/matrix?includeArchived=true",
            IntegrationTestJson.Options);
        Assert.NotNull(withArchived);
        Assert.Equal(3, withArchived.Entries.Count);

        // Filters: kind, valueType, search.
        var flagOnly = await admin.GetFromJsonAsync<MatrixResponseDto>(
            "/api/admin/matrix?kind=Flag&valueType=Boolean&search=checkout",
            IntegrationTestJson.Options);
        Assert.NotNull(flagOnly);
        Assert.Single(flagOnly.Entries);
        Assert.Equal("matrix.flag_bool", flagOnly.Entries[0].Key);
    }

    [Fact]
    public async Task PatchEntry_JsonWhitespaceAndKeyOrderEquivalent_IsNoOpWithoutAuditOrRevisionBump()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");

        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "entry.json_equiv", ConfigKind.Config, ConfigValueType.Json, """{"a":1,"b":{"x":true,"y":2}}""");

        var devBefore = await IntegrationTestHelpers.GetEnvironmentAsync(admin, "dev");
        var prodBefore = await IntegrationTestHelpers.GetEnvironmentAsync(admin, "prod");

        int auditCountBefore;
        await using (var db = fixture.CreateDbContext())
        {
            auditCountBefore = await db.AuditLogs.CountAsync(a => a.EntryKey == "entry.json_equiv");
        }

        // Reordered keys + extra whitespace, no reason provided (would fail prod guardrail if treated as changed).
        using var patchResp = await admin.PatchAsJsonAsync(
            "/api/admin/entries/entry.json_equiv",
            new UpdateEntryRequest(
                Description: "Updated description only",
                DefaultValue: IntegrationTestHelpers.RawJson("{\n  \"b\": { \"y\": 2, \"x\": true },\n  \"a\": 1\n}"),
                Reason: null),
            IntegrationTestJson.Options);

        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);

        var updated = await patchResp.Content.ReadFromJsonAsync<MatrixEntryDto>(IntegrationTestJson.Options);
        Assert.NotNull(updated);
        Assert.Equal("Updated description only", updated.Description);

        var devAfter = await IntegrationTestHelpers.GetEnvironmentAsync(admin, "dev");
        var prodAfter = await IntegrationTestHelpers.GetEnvironmentAsync(admin, "prod");
        Assert.Equal(devBefore.Revision, devAfter.Revision);
        Assert.Equal(prodBefore.Revision, prodAfter.Revision);

        await using var verifyDb = fixture.CreateDbContext();
        var auditCountAfter = await verifyDb.AuditLogs.CountAsync(a => a.EntryKey == "entry.json_equiv");
        Assert.Equal(auditCountBefore, auditCountAfter);
    }

    [Fact]
    public async Task Rollback_RestoresPreviousValue_AndNullPreviousValueRevertsToDefault()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");

        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "rollback.color", ConfigKind.Config, ConfigValueType.String, "\"blue\"");

        // Initial override: null -> "green" (v1).
        await IntegrationTestHelpers.SetOverrideAsync(
            admin, "dev", "rollback.color", "\"green\"", expectedVersion: 0, reason: "first override");

        // Second override: "green" -> "red" (v2).
        await IntegrationTestHelpers.SetOverrideAsync(
            admin, "dev", "rollback.color", "\"red\"", expectedVersion: 1, reason: "second override");

        var audit = await admin.GetFromJsonAsync<AuditResponseDto>(
            "/api/admin/audit?env=dev&key=rollback.color",
            IntegrationTestJson.Options);
        Assert.NotNull(audit);
        Assert.Equal(2, audit.Items.Count);

        var secondAudit = audit.Items[0]; // previousValue = "green"
        var firstAudit = audit.Items[1];  // previousValue = null

        // Rollback second mutation -> restores "green" (OVERRIDE_SET, v3).
        using (var rb1 = await admin.PostAsJsonAsync(
            "/api/admin/environments/dev/overrides/rollback.color/rollback",
            new RollbackOverrideRequest(secondAudit.Id, ExpectedVersion: 2, Reason: "revert red"),
            IntegrationTestJson.Options))
        {
            Assert.Equal(HttpStatusCode.OK, rb1.StatusCode);
            var dto = await rb1.Content.ReadFromJsonAsync<OverrideMutationResponseDto>(IntegrationTestJson.Options);
            Assert.NotNull(dto);
            Assert.NotNull(dto.Override);
            Assert.Equal("green", dto.Override.Value.GetString());
            Assert.Equal(3, dto.Override.Version);
        }

        // Rollback initial mutation (previousValue == null) -> deletes override (OVERRIDE_CLEARED).
        using (var rb2 = await admin.PostAsJsonAsync(
            "/api/admin/environments/dev/overrides/rollback.color/rollback",
            new RollbackOverrideRequest(firstAudit.Id, ExpectedVersion: 3, Reason: "back to default"),
            IntegrationTestJson.Options))
        {
            Assert.Equal(HttpStatusCode.OK, rb2.StatusCode);
            var dto = await rb2.Content.ReadFromJsonAsync<OverrideMutationResponseDto>(IntegrationTestJson.Options);
            Assert.NotNull(dto);
            Assert.Null(dto.Override);
        }

        await using var verifyDb = fixture.CreateDbContext();
        var latestAudit = await verifyDb.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .FirstAsync(a => a.EntryKey == "rollback.color");
        Assert.Equal(AuditAction.OVERRIDE_CLEARED, latestAudit.Action);
        Assert.Null(latestAudit.NewValue);
    }

    [Fact]
    public async Task AuditEndpoint_CursorPaginationAndFilters_ReturnsDeterministicDescendingPages()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin", "auditor@fickle.local");

        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "audit.paged", ConfigKind.Config, ConfigValueType.Number, "0");

        for (var i = 1; i <= 5; i++)
        {
            await IntegrationTestHelpers.SetOverrideAsync(
                admin, "dev", "audit.paged", i.ToString(System.Globalization.CultureInfo.InvariantCulture), expectedVersion: i - 1);
        }

        var collectedIds = new List<long>();
        long? cursor = null;
        var pages = 0;

        do
        {
            var url = cursor.HasValue
                ? $"/api/admin/audit?env=dev&key=audit.paged&actor=auditor&action=OVERRIDE_SET&limit=2&cursor={cursor.Value}"
                : "/api/admin/audit?env=dev&key=audit.paged&actor=auditor&action=OVERRIDE_SET&limit=2";

            var page = await admin.GetFromJsonAsync<AuditResponseDto>(url, IntegrationTestJson.Options);
            Assert.NotNull(page);
            pages++;
            collectedIds.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
        }
        while (cursor.HasValue);

        Assert.Equal(3, pages);
        Assert.Equal(5, collectedIds.Count);
        Assert.Equal(collectedIds.OrderByDescending(id => id), collectedIds);
        Assert.Equal(collectedIds.Count, collectedIds.Distinct().Count());
    }

    [Fact]
    public async Task ApiKeyLifecycle_SupportsMultipleActiveKeysAndHidesKeyHash()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        using var sdkClient = _factory.CreateAnonymousClient();

        var key1 = await IntegrationTestHelpers.CreateApiKeyAsync(admin, "dev", "primary");
        var key2 = await IntegrationTestHelpers.CreateApiKeyAsync(admin, "dev", "rotation-secondary");

        // Both active keys work simultaneously for zero-downtime rotation.
        using (var r1 = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, key1.RawKey))
        {
            Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        }
        using (var r2 = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, key2.RawKey))
        {
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        }

        // Listing metadata must never expose KeyHash or RawKey.
        using (var listResponse = await admin.GetAsync("/api/admin/api-keys?env=dev"))
        {
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            var rawBody = await listResponse.ReadJsonElementAsync();
            Assert.Equal(2, rawBody.GetArrayLength());

            foreach (var item in rawBody.EnumerateArray())
            {
                Assert.False(item.TryGetProperty("keyHash", out _));
                Assert.False(item.TryGetProperty("rawKey", out _));
                Assert.True(item.TryGetProperty("keyPrefix", out _));
            }
        }

        // Revoking key1 rejects key1 while sibling key2 remains active.
        using (var revokeResp = await admin.DeleteAsync($"/api/admin/api-keys/{key1.Id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, revokeResp.StatusCode);
        }

        using (var revokedCall = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, key1.RawKey))
        {
            await revokedCall.AssertProblemDetailsAsync(HttpStatusCode.Unauthorized);
        }
        using (var activeSiblingCall = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, key2.RawKey))
        {
            Assert.Equal(HttpStatusCode.OK, activeSiblingCall.StatusCode);
        }
    }

    [Fact]
    public async Task CsrfAndRbacAndAnonymousAuth_EnforceSecurityBoundaries()
    {
        using var anonymous = _factory.CreateAnonymousClient();
        using var viewer = await _factory.CreateAuthenticatedClientAsync("Viewer");
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor");

        // Unauthenticated requests -> 401 ProblemDetails.
        using (var unauthAdmin = await anonymous.GetAsync("/api/admin/matrix"))
        {
            await unauthAdmin.AssertProblemDetailsAsync(HttpStatusCode.Unauthorized);
        }
        using (var unauthSdk = await anonymous.GetAsync("/api/sdk/snapshot"))
        {
            await unauthSdk.AssertProblemDetailsAsync(HttpStatusCode.Unauthorized);
        }

        // Missing or invalid CSRF token on mutating admin request -> 403 ProblemDetails.
        using var noCsrfClient = await _factory.CreateAuthenticatedClientAsync("Editor", "nocsrf@fickle.local", attachCsrfHeader: false);
        using (var missingCsrfResp = await noCsrfClient.PostAsJsonAsync(
            "/api/admin/entries",
            new CreateEntryRequest("csrf.test_key", ConfigKind.Flag, ConfigValueType.Boolean, IntegrationTestHelpers.RawJson("true"), "test", null),
            IntegrationTestJson.Options))
        {
            await missingCsrfResp.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);
        }

        noCsrfClient.DefaultRequestHeaders.Add("X-CSRF-Token", "invalid-csrf-token");
        using (var invalidCsrfResp = await noCsrfClient.PostAsJsonAsync(
            "/api/admin/entries",
            new CreateEntryRequest("csrf.test_key", ConfigKind.Flag, ConfigValueType.Boolean, IntegrationTestHelpers.RawJson("true"), "test", null),
            IntegrationTestJson.Options))
        {
            await invalidCsrfResp.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);
        }

        // Viewer cannot mutate entries or view API keys.
        using (var viewerCreate = await viewer.PostAsJsonAsync(
            "/api/admin/entries",
            new CreateEntryRequest("rbac.viewer_try", ConfigKind.Flag, ConfigValueType.Boolean, IntegrationTestHelpers.RawJson("true"), "test", null),
            IntegrationTestJson.Options))
        {
            await viewerCreate.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);
        }
        using (var viewerKeys = await viewer.GetAsync("/api/admin/api-keys"))
        {
            await viewerKeys.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);
        }

        // Editor cannot manage API keys or create environments.
        using (var editorKeys = await editor.GetAsync("/api/admin/api-keys"))
        {
            await editorKeys.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);
        }
        using (var editorEnv = await editor.PostAsJsonAsync(
            "/api/admin/environments",
            new CreateEnvironmentRequest("qa", "QA", false),
            IntegrationTestJson.Options))
        {
            await editorEnv.AssertProblemDetailsAsync(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task DisableAuthMode_AllowsAnonymousAdminReadsAndWritesWithoutCookieOrCsrf()
    {
        await using var openFactory = new FlagServiceAppFactory(
            fixture.ConnectionString,
            listenerEnabled: true,
            disableAuth: true);
        await openFactory.WaitForReadyAsync();

        using var anonymous = openFactory.CreateAnonymousClient();

        using (var meResp = await anonymous.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);
            var me = await meResp.Content.ReadFromJsonAsync<AuthUserDto>(IntegrationTestJson.Options);
            Assert.NotNull(me);
            Assert.True(me.AuthDisabled);
            Assert.Equal(RolePolicies.Admin, me.Role);
        }

        using (var matrixResp = await anonymous.GetAsync("/api/admin/matrix"))
        {
            Assert.Equal(HttpStatusCode.OK, matrixResp.StatusCode);
        }

        using (var createResp = await anonymous.PostAsJsonAsync(
            "/api/admin/entries",
            new CreateEntryRequest(
                "openaccess.test_flag",
                ConfigKind.Flag,
                ConfigValueType.Boolean,
                IntegrationTestHelpers.RawJson("true"),
                "Created in open-access mode",
                null),
            IntegrationTestJson.Options))
        {
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        }
    }
}
