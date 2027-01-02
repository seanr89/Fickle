using System.Globalization;
using System.Text.Json;
using FlagService.Sdk;

var builder = WebApplication.CreateBuilder(args);

var fickleSection = builder.Configuration.GetSection("Fickle");
var useLocalFlags = fickleSection.GetValue<bool>("UseLocalFlags");

if (useLocalFlags)
{
    var configuredPath = fickleSection["LocalFlagsFile"];
    var fileName = string.IsNullOrWhiteSpace(configuredPath) ? "local-flags.sample.json" : configuredPath;
    string resolvedPath;
    if (Path.IsPathRooted(fileName))
    {
        resolvedPath = fileName;
    }
    else
    {
        var contentRootCandidate = Path.Combine(builder.Environment.ContentRootPath, fileName);
        var baseDirCandidate = Path.Combine(AppContext.BaseDirectory, fileName);
        resolvedPath = File.Exists(contentRootCandidate) ? contentRootCandidate : baseDirCandidate;
    }

    builder.Services.AddSingleton<IFlagClient>(sp =>
        LocalFlagClient.FromJsonFile(resolvedPath, sp.GetService<ILogger<LocalFlagClient>>()));
}
else
{
    var baseUrl = FirstNonEmpty(
        Environment.GetEnvironmentVariable("FICKLE_BASE_URL"),
        fickleSection["BaseUrl"],
        "http://localhost:8080")!;

    var apiKey = FirstNonEmpty(
        fickleSection["ApiKey"],
        Environment.GetEnvironmentVariable("FICKLE_API_KEY")) ?? string.Empty;

    var pollInterval = fickleSection.GetValue<TimeSpan?>("PollInterval") ?? TimeSpan.FromSeconds(15);
    var startupTimeout = fickleSection.GetValue<TimeSpan?>("StartupTimeout") ?? TimeSpan.FromSeconds(2.5);
    var failOpenOnStartup = fickleSection.GetValue<bool?>("FailOpenOnStartup") ?? true;

    builder.Services.AddFlagService(options =>
    {
        options.BaseUrl = baseUrl;
        options.ApiKey = apiKey;
        options.PollInterval = pollInterval;
        options.StartupTimeout = startupTimeout;
        options.FailOpenOnStartup = failOpenOnStartup;
    });
}

var app = builder.Build();
var mode = useLocalFlags ? "local" : "sdk";
var defaultRankingWeights = new RankingWeights(1.0, 1.0, 10);

app.MapGet("/", (IFlagClient flags) => Results.Ok(new
{
    service = "FlagService.Examples.WebApi",
    mode,
    endpoints = new[]
    {
        "/features/checkout",
        "/features/banner",
        "/features/pricing?subtotal=100",
        "/features/search-weights",
        "/flags/{key}?type=bool|string|int|double|json&default=..."
    },
    flags = new
    {
        applePayEnabled = flags.GetBool("checkout.apple_pay_enabled", defaultValue: false),
        bannerText = flags.GetString("ui.banner_text", defaultValue: "Standard shipping on all orders"),
        retryLimit = flags.GetInt("billing.retry_limit", defaultValue: 3),
        taxRate = flags.GetDouble("pricing.tax_rate", defaultValue: 0.08),
        rankingWeights = flags.GetJson("search.ranking_weights", defaultRankingWeights)
    }
}));

app.MapGet("/features/checkout", (IFlagClient flags) =>
{
    var applePayEnabled = flags.GetBool("checkout.apple_pay_enabled", defaultValue: false);
    var paymentMethods = applePayEnabled ? new[] { "card", "apple_pay" } : new[] { "card" };

    return Results.Ok(new
    {
        applePayEnabled,
        paymentMethods
    });
});

app.MapGet("/features/banner", (IFlagClient flags) =>
{
    const string key = "ui.banner_text";
    var value = flags.GetString(key, defaultValue: "Standard shipping on all orders");

    return Results.Ok(new
    {
        key,
        value
    });
});

app.MapGet("/features/pricing", (IFlagClient flags, double? subtotal) =>
{
    var amount = subtotal ?? 100.0;
    if (!double.IsFinite(amount) || amount < 0d)
    {
        return Results.BadRequest(new { error = "Query parameter 'subtotal' must be a non-negative finite number." });
    }

    var retryLimit = flags.GetInt("billing.retry_limit", defaultValue: 3);
    var taxRate = flags.GetDouble("pricing.tax_rate", defaultValue: 0.08);
    var estimatedTax = Math.Round(amount * taxRate, 2, MidpointRounding.AwayFromZero);
    var estimatedTotal = Math.Round(amount + estimatedTax, 2, MidpointRounding.AwayFromZero);

    return Results.Ok(new
    {
        retryLimit,
        taxRate,
        subtotal = amount,
        estimatedTax,
        estimatedTotal
    });
});

app.MapGet("/features/search-weights", (IFlagClient flags) =>
{
    const string key = "search.ranking_weights";
    var weights = flags.GetJson(key, defaultRankingWeights);

    return Results.Ok(new
    {
        key,
        weights
    });
});

app.MapGet("/flags/{key}", (HttpRequest request, IFlagClient flags, string key) =>
{
    var type = (request.Query["type"].ToString() is { Length: > 0 } rawType ? rawType : "string")
        .Trim()
        .ToLowerInvariant();
    var hasDefault = request.Query.TryGetValue("default", out var rawDefaultValues);
    var rawDefault = hasDefault ? rawDefaultValues.ToString() : null;

    switch (type)
    {
        case "bool":
        {
            var defaultValue = false;
            if (rawDefault is not null && !bool.TryParse(rawDefault, out defaultValue))
            {
                return Results.BadRequest(new { error = $"Invalid bool default value '{rawDefault}'." });
            }

            return Results.Ok(new { key, type, value = flags.GetBool(key, defaultValue) });
        }
        case "string":
        {
            var defaultValue = rawDefault ?? string.Empty;
            return Results.Ok(new { key, type, value = flags.GetString(key, defaultValue) });
        }
        case "int":
        {
            var defaultValue = 0;
            if (rawDefault is not null &&
                !int.TryParse(rawDefault, NumberStyles.Integer, CultureInfo.InvariantCulture, out defaultValue))
            {
                return Results.BadRequest(new { error = $"Invalid int default value '{rawDefault}'." });
            }

            return Results.Ok(new { key, type, value = flags.GetInt(key, defaultValue) });
        }
        case "double":
        {
            var defaultValue = 0d;
            if (rawDefault is not null &&
                (!double.TryParse(rawDefault, NumberStyles.Float, CultureInfo.InvariantCulture, out defaultValue) ||
                 !double.IsFinite(defaultValue)))
            {
                return Results.BadRequest(new { error = $"Invalid double default value '{rawDefault}'." });
            }

            return Results.Ok(new { key, type, value = flags.GetDouble(key, defaultValue) });
        }
        case "json":
        {
            JsonElement defaultValue;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(rawDefault) ? "null" : rawDefault);
                defaultValue = doc.RootElement.Clone();
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = $"Invalid json default value: {ex.Message}" });
            }

            return Results.Ok(new { key, type, value = flags.GetJson(key, defaultValue) });
        }
        default:
            return Results.BadRequest(new
            {
                error = $"Unsupported flag type '{type}'. Expected one of: bool, string, int, double, json."
            });
    }
});

app.Run();

static string? FirstNonEmpty(params string?[] candidates)
{
    foreach (var candidate in candidates)
    {
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            return candidate.Trim();
        }
    }

    return null;
}

internal sealed record RankingWeights(double TitleBoost, double RecencyBoost, int MaxResults);
