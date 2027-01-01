using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;

namespace FlagService.Api.Auth;

public sealed record ActorInfo(string Id, string Email, string DisplayName, string Role);

public static class RolePolicies
{
    public const string Viewer = "Viewer";
    public const string Editor = "Editor";
    public const string Admin = "Admin";

    public static readonly string[] ValidRoles = [Viewer, Editor, Admin];

    public static void Configure(AuthorizationOptions options)
    {
        options.AddPolicy(Viewer, policy =>
            policy.RequireAuthenticatedUser()
                .RequireRole(Viewer, Editor, Admin));

        options.AddPolicy(Editor, policy =>
            policy.RequireAuthenticatedUser()
                .RequireRole(Editor, Admin));

        options.AddPolicy(Admin, policy =>
            policy.RequireAuthenticatedUser()
                .RequireRole(Admin));
    }

    public static string? TryNormalizeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return null;
        }

        var trimmed = role.Trim();
        if (string.Equals(trimmed, Admin, StringComparison.OrdinalIgnoreCase))
        {
            return Admin;
        }

        if (string.Equals(trimmed, Editor, StringComparison.OrdinalIgnoreCase))
        {
            return Editor;
        }

        if (string.Equals(trimmed, Viewer, StringComparison.OrdinalIgnoreCase))
        {
            return Viewer;
        }

        return null;
    }

    public static string ResolveHighestRole(ClaimsPrincipal user, string? customRoleClaimType = null)
    {
        var candidates = new List<string>();
        foreach (var claim in user.Claims)
        {
            if (claim.Type == ClaimTypes.Role ||
                string.Equals(claim.Type, "role", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(claim.Type, "roles", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(customRoleClaimType) &&
                 string.Equals(claim.Type, customRoleClaimType, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(claim.Value);
            }
        }

        if (candidates.Any(r => string.Equals(r, Admin, StringComparison.OrdinalIgnoreCase)))
        {
            return Admin;
        }

        if (candidates.Any(r => string.Equals(r, Editor, StringComparison.OrdinalIgnoreCase)))
        {
            return Editor;
        }

        return Viewer;
    }

    public static bool IsAdmin(ClaimsPrincipal user) =>
        user.IsInRole(Admin);

    public static bool HasMinimumRole(ClaimsPrincipal user, string minimumRole) =>
        minimumRole switch
        {
            Admin => user.IsInRole(Admin),
            Editor => user.IsInRole(Editor) || user.IsInRole(Admin),
            Viewer => user.IsInRole(Viewer) || user.IsInRole(Editor) || user.IsInRole(Admin),
            _ => false
        };

    public static ActorInfo GetActor(ClaimsPrincipal user)
    {
        var email = user.FindFirstValue(ClaimTypes.Email)
            ?? user.FindFirstValue("email")
            ?? user.Identity?.Name
            ?? "unknown@local";

        var id = user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.FindFirstValue("sub")
            ?? email;

        var displayName = user.FindFirstValue(ClaimTypes.Name)
            ?? user.FindFirstValue("name")
            ?? email;

        var role = ResolveHighestRole(user);
        return new ActorInfo(id, email, displayName, role);
    }

    public static ClaimsPrincipal BuildPrincipal(
        string id,
        string email,
        string displayName,
        string role,
        string authenticationType)
    {
        var normalizedRole = TryNormalizeRole(role)
            ?? throw new ArgumentException($"Unsupported role '{role}'.", nameof(role));

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Name, displayName),
            new(ClaimTypes.Role, normalizedRole)
        };

        var identity = new ClaimsIdentity(claims, authenticationType);
        return new ClaimsPrincipal(identity);
    }
}

public sealed class CsrfValidationFilter(IAntiforgery antiforgery, IConfiguration configuration) : IEndpointFilter
{
    public const string CsrfHeaderName = "X-CSRF-Token";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        if (BffAuthEndpoints.IsAuthDisabled(configuration))
        {
            return await next(context);
        }

        var httpContext = context.HttpContext;
        var method = httpContext.Request.Method;
        if (HttpMethods.IsGet(method) ||
            HttpMethods.IsHead(method) ||
            HttpMethods.IsOptions(method) ||
            HttpMethods.IsTrace(method))
        {
            return await next(context);
        }

        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem(
                title: "Forbidden",
                detail: $"Missing or invalid {CsrfHeaderName} header.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        return await next(context);
    }
}
