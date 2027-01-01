using System.Text.Json.Serialization;
using FlagService.Api.Auth;
using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.Api.Observability;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=fickle;Username=fickle;Password=fickle_dev_password";

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions.TryAdd("traceId", context.HttpContext.TraceIdentifier);
    };
});

builder.Services.AddHttpLogging(options =>
{
    options.LoggingFields =
        HttpLoggingFields.RequestMethod |
        HttpLoggingFields.RequestPath |
        HttpLoggingFields.RequestQuery |
        HttpLoggingFields.ResponseStatusCode |
        HttpLoggingFields.Duration;

    // Never log sensitive headers (X-Api-Key, Cookie, Authorization, X-CSRF-Token, Set-Cookie) or bodies.
    options.RequestHeaders.Clear();
    options.RequestHeaders.Add("Accept");
    options.RequestHeaders.Add("Content-Type");
    options.RequestHeaders.Add("If-None-Match");
    options.RequestHeaders.Add("User-Agent");

    options.ResponseHeaders.Clear();
    options.ResponseHeaders.Add("Content-Type");
    options.ResponseHeaders.Add("ETag");
    options.ResponseHeaders.Add("Cache-Control");
});

builder.Services.AddDbContext<ConfigDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddScoped<SnapshotBuilder>();
builder.Services.AddSingleton<SnapshotCache>();
builder.Services.AddSingleton<ApiKeyCache>();
builder.Services.AddSingleton<ApiKeyUsageFlusher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ApiKeyUsageFlusher>());

builder.Services.AddSingleton<SnapshotInvalidationListener>();
if (builder.Configuration.GetValue(ListenerHealthCheck.ListenerEnabledConfigKey, true))
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SnapshotInvalidationListener>());
}

builder.Services.AddMetrics();
builder.Services.AddSingleton<FlagServiceMetrics>();

builder.Services.AddHealthChecks()
    .AddCheck<ListenerHealthCheck>("ready", failureStatus: HealthStatus.Unhealthy, tags: ["ready"]);

builder.Services.AddRateLimiter(options =>
    RateLimitPolicies.Configure(options, builder.Configuration));

var isDevelopment = builder.Environment.IsDevelopment();
var cookieSecurePolicy = isDevelopment
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = CsrfValidationFilter.CsrfHeaderName;
    options.Cookie.Name = "fickle.csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "fickle.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = cookieSecurePolicy;
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);

        options.Events.OnRedirectToLogin = async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await Results.Problem(
                    title: "Unauthorized",
                    detail: "Authentication is required to access this endpoint.",
                    statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context.HttpContext);
                return;
            }

            context.Response.Redirect(context.RedirectUri);
        };

        options.Events.OnRedirectToAccessDenied = async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await Results.Problem(
                    title: "Forbidden",
                    detail: "You do not have permission to perform this action.",
                    statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context.HttpContext);
                return;
            }

            context.Response.Redirect(context.RedirectUri);
        };
    });

builder.Services.AddAuthorization(RolePolicies.Configure);

var app = builder.Build();

var authDisabled = BffAuthEndpoints.IsAuthDisabled(app.Configuration);
var configuredLocalEmail = app.Configuration[BffAuthEndpoints.DefaultLocalEmailConfigKey]?.Trim();
var localEmail = string.IsNullOrWhiteSpace(configuredLocalEmail) ? "local@fickle.local" : configuredLocalEmail;
var configuredLocalRole = app.Configuration[BffAuthEndpoints.DefaultLocalRoleConfigKey];
var localRole = RolePolicies.TryNormalizeRole(configuredLocalRole);
if (localRole is null)
{
    if (!string.IsNullOrWhiteSpace(configuredLocalRole))
    {
        app.Logger.LogWarning(
            "Invalid {ConfigKey} value '{ConfiguredRole}'. Falling back to '{FallbackRole}'.",
            BffAuthEndpoints.DefaultLocalRoleConfigKey,
            configuredLocalRole,
            RolePolicies.Admin);
    }

    localRole = RolePolicies.Admin;
}

if (authDisabled)
{
    app.Logger.LogWarning(
        "{ConfigKey} is enabled. All unauthenticated requests run as '{Email}' with role '{Role}' without OIDC/cookie authentication or CSRF validation. Do not enable this in untrusted environments.",
        BffAuthEndpoints.DisableAuthConfigKey,
        localEmail,
        localRole);
}

var oidcAuthority = app.Configuration[BffAuthEndpoints.OidcAuthorityConfigKey];
if (!string.IsNullOrWhiteSpace(oidcAuthority))
{
    app.Logger.LogInformation(
        "Auth:Oidc:Authority is configured ({Authority}). Ensure an '{Scheme}' authentication scheme handler is registered.",
        oidcAuthority,
        BffAuthEndpoints.OidcSchemeName);
}

app.UseExceptionHandler(exceptionApp =>
{
    exceptionApp.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var exception = feature?.Error;

        var (statusCode, title, detail) = exception switch
        {
            DbUpdateConcurrencyException => (
                StatusCodes.Status409Conflict,
                "Concurrency conflict",
                "The resource was modified by another request. Reload the latest state and retry."),
            BadHttpRequestException badRequest => (
                badRequest.StatusCode,
                "Bad Request",
                badRequest.Message),
            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                app.Environment.IsDevelopment() && exception is not null
                    ? exception.Message
                    : "An unexpected error occurred.")
        };

        context.Response.StatusCode = statusCode;
        await Results.Problem(title: title, detail: detail, statusCode: statusCode).ExecuteAsync(context);
    });
});

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseHttpLogging();

var webRootPath = app.Environment.WebRootPath
    ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
var spaIndexPath = Path.Combine(webRootPath, "index.html");
var hasSpaBuild = File.Exists(spaIndexPath);

if (hasSpaBuild)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.UseStatusCodePages(async statusCodeContext =>
{
    var httpContext = statusCodeContext.HttpContext;
    if (httpContext.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        httpContext.Response.StatusCode >= StatusCodes.Status400BadRequest &&
        !httpContext.Response.HasStarted)
    {
        await Results.Problem(
            statusCode: httpContext.Response.StatusCode).ExecuteAsync(httpContext);
    }
});

app.UseAuthentication();
if (authDisabled)
{
    app.Use(async (context, next) =>
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.User = RolePolicies.BuildPrincipal(
                $"local:{localEmail}",
                localEmail,
                "Local Admin",
                localRole,
                "OpenAccess");
        }

        await next(context);
    });
}
app.UseAuthorization();
app.UseRateLimiter();

var migrateOnStartup = app.Configuration.GetValue("Database:MigrateOnStartup", false);
var seedOnStartup = app.Configuration.GetValue("Database:SeedOnStartup", false);
if (migrateOnStartup || seedOnStartup)
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ConfigDbContext>();
    if (migrateOnStartup)
    {
        app.Logger.LogInformation("Applying pending EF Core database migrations (Database:MigrateOnStartup = true).");
        await dbContext.Database.MigrateAsync();
    }

    if (seedOnStartup)
    {
        await DatabaseSeeder.SeedAsync(dbContext, app.Configuration, app.Logger);
    }
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous();

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status200OK,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    },
    ResponseWriter = async (httpContext, report) =>
    {
        httpContext.Response.ContentType = "application/json; charset=utf-8";
        var payload = new
        {
            status = report.Status.ToString().ToLowerInvariant(),
            checks = report.Entries.ToDictionary(
                kvp => kvp.Key,
                kvp => new
                {
                    status = kvp.Value.Status.ToString().ToLowerInvariant(),
                    description = kvp.Value.Description,
                    data = kvp.Value.Data
                })
        };
        await httpContext.Response.WriteAsJsonAsync(payload, httpContext.RequestAborted);
    }
}).AllowAnonymous();

app.MapBffAuthEndpoints(app.Environment, app.Configuration);
app.MapSdkSnapshotEndpoints();

var adminGroup = app.MapGroup("/api/admin")
    .RequireAuthorization(RolePolicies.Viewer)
    .AddEndpointFilter<CsrfValidationFilter>()
    .RequireRateLimiting(RateLimitPolicies.Admin);

adminGroup.MapAdminMatrixEndpoints();
adminGroup.MapAdminEnvironmentsEndpoints();
adminGroup.MapAdminEntriesEndpoints();
adminGroup.MapAdminOverridesEndpoints();
adminGroup.MapAdminAuditEndpoints();
adminGroup.MapAdminApiKeysEndpoints();

if (hasSpaBuild)
{
    app.MapFallback(async context =>
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
            context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await Results.Problem(
                title: "Not Found",
                detail: $"Route '{context.Request.Path}' was not found.",
                statusCode: StatusCodes.Status404NotFound).ExecuteAsync(context);
            return;
        }

        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(spaIndexPath, context.RequestAborted);
    }).AllowAnonymous();
}

app.Run();

public partial class Program;
