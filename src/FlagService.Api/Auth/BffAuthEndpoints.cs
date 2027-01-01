using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace FlagService.Api.Auth;

public sealed record AuthUserDto(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    string CsrfToken,
    bool DevAuthEnabled,
    bool AuthDisabled = false);

public sealed record DevLoginRequest(string? Email, string? Role);

public static class BffAuthEndpoints
{
    public const string UseDevPersonaConfigKey = "Auth:UseDevPersona";
    public const string DisableAuthConfigKey = "Auth:DisableAuth";
    public const string DefaultLocalEmailConfigKey = "Auth:DefaultLocalEmail";
    public const string DefaultLocalRoleConfigKey = "Auth:DefaultLocalRole";
    public const string OidcAuthorityConfigKey = "Auth:Oidc:Authority";
    public const string OidcSchemeName = "oidc";

    public static bool IsDevAuthEnabled(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue(UseDevPersonaConfigKey, false);

    public static bool IsAuthDisabled(IConfiguration configuration) =>
        configuration.GetValue(DisableAuthConfigKey, false);

    public static bool IsSafeLocalReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) &&
        returnUrl.StartsWith('/') &&
        !returnUrl.StartsWith("//", StringComparison.Ordinal) &&
        !returnUrl.StartsWith("/\\", StringComparison.Ordinal);

    public static IEndpointRouteBuilder MapBffAuthEndpoints(
        this IEndpointRouteBuilder app,
        IHostEnvironment environment,
        IConfiguration configuration)
    {
        var devAuthEnabled = IsDevAuthEnabled(environment, configuration);
        var authDisabled = IsAuthDisabled(configuration);
        var group = app.MapGroup("/api/auth")
            .RequireRateLimiting(Observability.RateLimitPolicies.Auth);

        group.MapGet("/me", (HttpContext httpContext, IAntiforgery antiforgery) =>
        {
            var actor = RolePolicies.GetActor(httpContext.User);
            var tokens = antiforgery.GetAndStoreTokens(httpContext);
            return Results.Ok(new AuthUserDto(
                actor.Id,
                actor.Email,
                actor.DisplayName,
                actor.Role,
                tokens.RequestToken ?? string.Empty,
                devAuthEnabled,
                AuthDisabled: authDisabled));
        })
        .RequireAuthorization(RolePolicies.Viewer);

        group.MapGet("/login", async (
            string? returnUrl,
            IAuthenticationSchemeProvider schemeProvider,
            IConfiguration config) =>
        {
            var safeReturnUrl = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
            var oidcAuthority = config[OidcAuthorityConfigKey];

            if (!string.IsNullOrWhiteSpace(oidcAuthority))
            {
                var oidcScheme = await schemeProvider.GetSchemeAsync(OidcSchemeName);
                if (oidcScheme is not null)
                {
                    return Results.Challenge(
                        new AuthenticationProperties { RedirectUri = safeReturnUrl },
                        [OidcSchemeName]);
                }

                return Results.Problem(
                    title: "OIDC handler not registered",
                    detail: "Auth:Oidc:Authority is configured, but no 'oidc' authentication scheme handler is registered.",
                    statusCode: StatusCodes.Status501NotImplemented);
            }

            if (devAuthEnabled)
            {
                return Results.Problem(
                    title: "Development auth mode",
                    detail: "External OIDC is not configured. Use POST /api/auth/dev-login with { email, role } in Development.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Problem(
                title: "Authentication not configured",
                detail: "OIDC authentication (Auth:Oidc:Authority) is not configured for this environment.",
                statusCode: StatusCodes.Status401Unauthorized);
        })
        .AllowAnonymous();

        group.MapPost("/logout", async (HttpContext httpContext) =>
        {
            await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        })
        .RequireAuthorization(RolePolicies.Viewer)
        .AddEndpointFilter<CsrfValidationFilter>();

        if (devAuthEnabled)
        {
            group.MapPost("/dev-login", async (
                DevLoginRequest request,
                HttpContext httpContext,
                IAntiforgery antiforgery) =>
            {
                var email = request.Email?.Trim();
                if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !email.Contains('@'))
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: "A valid email address is required.",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                var normalizedRole = RolePolicies.TryNormalizeRole(request.Role);
                if (normalizedRole is null)
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: "Role must be one of: Viewer, Editor, Admin.",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                var normalizedEmail = email.ToLowerInvariant();
                var localPart = normalizedEmail.Split('@')[0];
                var id = $"dev:{normalizedEmail}";
                var displayName = string.IsNullOrWhiteSpace(localPart) ? normalizedEmail : localPart;

                var principal = RolePolicies.BuildPrincipal(
                    id,
                    normalizedEmail,
                    displayName,
                    normalizedRole,
                    CookieAuthenticationDefaults.AuthenticationScheme);

                await httpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    principal,
                    new AuthenticationProperties
                    {
                        IsPersistent = false,
                        IssuedUtc = DateTimeOffset.UtcNow
                    });

                // Bind freshly minted CSRF token to the newly signed-in principal.
                httpContext.User = principal;
                var tokens = antiforgery.GetAndStoreTokens(httpContext);

                return Results.Ok(new AuthUserDto(
                    id,
                    normalizedEmail,
                    displayName,
                    normalizedRole,
                    tokens.RequestToken ?? string.Empty,
                    DevAuthEnabled: true,
                    AuthDisabled: authDisabled));
            })
            .AllowAnonymous();
        }

        return app;
    }
}
