using System.Security.Claims;
using FlagService.Api.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace FlagService.UnitTests.Api;

public sealed class RolePoliciesAndAuthTests
{
    [Theory]
    [InlineData("Viewer", "Viewer")]
    [InlineData("viewer", "Viewer")]
    [InlineData(" Editor ", "Editor")]
    [InlineData("ADMIN", "Admin")]
    [InlineData("SuperAdmin", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TryNormalizeRole_NormalizesKnownRoles(string? input, string? expected)
    {
        Assert.Equal(expected, RolePolicies.TryNormalizeRole(input));
    }

    [Fact]
    public void HasMinimumRole_EnforcesHierarchy()
    {
        var viewer = RolePolicies.BuildPrincipal("1", "v@example.com", "V", RolePolicies.Viewer, "test");
        var editor = RolePolicies.BuildPrincipal("2", "e@example.com", "E", RolePolicies.Editor, "test");
        var admin = RolePolicies.BuildPrincipal("3", "a@example.com", "A", RolePolicies.Admin, "test");

        Assert.True(RolePolicies.HasMinimumRole(viewer, RolePolicies.Viewer));
        Assert.False(RolePolicies.HasMinimumRole(viewer, RolePolicies.Editor));
        Assert.False(RolePolicies.HasMinimumRole(viewer, RolePolicies.Admin));

        Assert.True(RolePolicies.HasMinimumRole(editor, RolePolicies.Viewer));
        Assert.True(RolePolicies.HasMinimumRole(editor, RolePolicies.Editor));
        Assert.False(RolePolicies.HasMinimumRole(editor, RolePolicies.Admin));

        Assert.True(RolePolicies.HasMinimumRole(admin, RolePolicies.Viewer));
        Assert.True(RolePolicies.HasMinimumRole(admin, RolePolicies.Editor));
        Assert.True(RolePolicies.HasMinimumRole(admin, RolePolicies.Admin));
    }

    [Fact]
    public void ResolveHighestRole_ReadsStandardAndCustomRoleClaims()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("role", "Viewer"),
            new Claim("groups", "Admin")
        ], "test"));

        Assert.Equal(RolePolicies.Viewer, RolePolicies.ResolveHighestRole(principal));
        Assert.Equal(RolePolicies.Admin, RolePolicies.ResolveHighestRole(principal, "groups"));
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/audit?env=prod", true)]
    [InlineData("//evil.example/path", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSafeLocalReturnUrl_BlocksOpenRedirects(string? returnUrl, bool expected)
    {
        Assert.Equal(expected, BffAuthEndpoints.IsSafeLocalReturnUrl(returnUrl));
    }

    [Theory]
    [InlineData("Development", "true", true)]
    [InlineData("Development", "false", false)]
    [InlineData("Production", "true", false)]
    [InlineData("Staging", "true", false)]
    public void IsDevAuthEnabled_OnlyTrueInDevelopmentWhenConfigured(
        string envName,
        string configValue,
        bool expected)
    {
        var env = new StubHostEnvironment(envName);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [BffAuthEndpoints.UseDevPersonaConfigKey] = configValue
            })
            .Build();

        Assert.Equal(expected, BffAuthEndpoints.IsDevAuthEnabled(env, config));
    }

    [Fact]
    public void IsAuthDisabled_DefaultsFalseAndHonorsConfig()
    {
        var defaultConfig = new ConfigurationBuilder().Build();
        Assert.False(BffAuthEndpoints.IsAuthDisabled(defaultConfig));

        var disabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [BffAuthEndpoints.DisableAuthConfigKey] = "true"
            })
            .Build();
        Assert.True(BffAuthEndpoints.IsAuthDisabled(disabledConfig));

        var enabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [BffAuthEndpoints.DisableAuthConfigKey] = "false"
            })
            .Build();
        Assert.False(BffAuthEndpoints.IsAuthDisabled(enabledConfig));
    }

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "FlagService.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
