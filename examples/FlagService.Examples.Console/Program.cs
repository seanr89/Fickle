using System.Globalization;
using System.Net;
using System.Text.Json;
using FlagService.Examples.ConsoleApp;
using FlagService.Sdk;
using Microsoft.Extensions.Options;

const int ExitSuccess = 0;
const int ExitRuntimeError = 1;
const int ExitUsageError = 2;

var parseResult = CliParser.Parse(args);
if (!parseResult.IsSuccess)
{
    Console.Error.WriteLine($"Error: {parseResult.Error}");
    Console.Error.WriteLine();
    CliParser.WriteUsage(Console.Error);
    return ExitUsageError;
}

var cli = parseResult.Options!;
if (cli.Command == CliCommand.Help)
{
    CliParser.WriteUsage(Console.Out);
    return ExitSuccess;
}

try
{
    return cli.Command switch
    {
        CliCommand.Get => await RunGetAsync(cli),
        CliCommand.Snapshot => await RunSnapshotAsync(cli),
        CliCommand.Watch => await RunWatchAsync(cli),
        _ => ExitUsageError
    };
}
catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException or IOException or InvalidOperationException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return ExitRuntimeError;
}

static async Task<int> RunGetAsync(CliOptions cli)
{
    if (!string.IsNullOrWhiteSpace(cli.LocalFile))
    {
        var localLogger = new ConsoleLogger<LocalFlagClient>(cli.Verbose);
        var localClient = LocalFlagClient.FromJsonFile(cli.LocalFile, localLogger);
        var value = EvaluateFormatted(localClient, cli);
        Console.WriteLine($"source: local ({cli.LocalFile})");
        Console.WriteLine($"key:    {cli.Key}");
        Console.WriteLine($"type:   {FormatTypeName(cli.ValueType)}");
        Console.WriteLine($"value:  {value}");
        return ExitSuccess;
    }

    using var httpClient = new HttpClient();
    var options = new FlagClientOptions
    {
        BaseUrl = cli.BaseUrl,
        ApiKey = cli.ApiKey,
        StartupTimeout = cli.StartupTimeout,
        FailOpenOnStartup = cli.FailOpenOnStartup,
        PollInterval = TimeSpan.FromMinutes(10)
    };

    var logger = new ConsoleLogger<FlagClient>(cli.Verbose);
    await using var client = new FlagClient(httpClient, Options.Create(options), logger);
    await client.StartAsync(CancellationToken.None);

    try
    {
        var value = EvaluateFormatted(client, cli);
        Console.WriteLine($"source: {cli.BaseUrl}");
        Console.WriteLine($"key:    {cli.Key}");
        Console.WriteLine($"type:   {FormatTypeName(cli.ValueType)}");
        Console.WriteLine($"value:  {value}");
        return ExitSuccess;
    }
    finally
    {
        await client.StopAsync(CancellationToken.None);
    }
}

static async Task<int> RunSnapshotAsync(CliOptions cli)
{
    using var httpClient = new HttpClient();
    using var cts = new CancellationTokenSource(cli.StartupTimeout);

    var uri = new Uri($"{cli.BaseUrl}/api/sdk/snapshot", UriKind.Absolute);
    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
    request.Headers.TryAddWithoutValidation("X-Api-Key", cli.ApiKey);

    if (!string.IsNullOrWhiteSpace(cli.ETag))
    {
        request.Headers.TryAddWithoutValidation("If-None-Match", cli.ETag);
    }

    HttpResponseMessage response;
    try
    {
        response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine($"Error: Snapshot request to {cli.BaseUrl} timed out after {cli.StartupTimeout.TotalSeconds:0.###}s.");
        return ExitRuntimeError;
    }

    using (response)
    {
        var etag = response.Headers.ETag?.ToString();
        if (etag is null && response.Headers.TryGetValues("ETag", out var etagValues))
        {
            etag = etagValues.FirstOrDefault();
        }

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            Console.WriteLine($"status: 304 Not Modified");
            Console.WriteLine($"etag:   {etag ?? "(none)"}");
            return ExitSuccess;
        }

        var body = await response.Content.ReadAsStringAsync(cts.Token);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            Console.Error.WriteLine($"Error: GET /api/sdk/snapshot returned {(int)response.StatusCode} {response.StatusCode}.");
            if (!string.IsNullOrWhiteSpace(body))
            {
                var snippet = body.Length > 500 ? $"{body[..500]}..." : body;
                Console.Error.WriteLine(snippet);
            }

            return ExitRuntimeError;
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var environment = root.TryGetProperty("environment", out var envEl) ? envEl.GetString() : "(unknown)";
        var revision = root.TryGetProperty("revision", out var revEl) && revEl.TryGetInt64(out var rev)
            ? rev.ToString(CultureInfo.InvariantCulture)
            : "(unknown)";

        var entryCount = 0;
        var prettyValues = "{}";
        if (root.TryGetProperty("values", out var valuesEl) && valuesEl.ValueKind == JsonValueKind.Object)
        {
            entryCount = valuesEl.EnumerateObject().Count();
            prettyValues = JsonSerializer.Serialize(valuesEl, new JsonSerializerOptions { WriteIndented = true });
        }

        Console.WriteLine($"status:      200 OK");
        Console.WriteLine($"etag:        {etag ?? "(none)"}");
        Console.WriteLine($"environment: {environment}");
        Console.WriteLine($"revision:    {revision}");
        Console.WriteLine($"entries:     {entryCount}");
        Console.WriteLine("values:");
        Console.WriteLine(prettyValues);
        return ExitSuccess;
    }
}

static async Task<int> RunWatchAsync(CliOptions cli)
{
    using var shutdownCts = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        shutdownCts.Cancel();
    };

    Console.CancelKeyPress += handler;
    try
    {
        using var httpClient = new HttpClient();
        var options = new FlagClientOptions
        {
            BaseUrl = cli.BaseUrl,
            ApiKey = cli.ApiKey,
            StartupTimeout = cli.StartupTimeout,
            FailOpenOnStartup = cli.FailOpenOnStartup,
            PollInterval = cli.PollInterval
        };

        var logger = new ConsoleLogger<FlagClient>(cli.Verbose);
        await using var client = new FlagClient(httpClient, Options.Create(options), logger);
        await client.StartAsync(shutdownCts.Token);

        Console.WriteLine(
            $"Watching '{cli.Key}' ({FormatTypeName(cli.ValueType)}) from {cli.BaseUrl} every {cli.PollInterval.TotalSeconds:0.###}s (fail-open: {cli.FailOpenOnStartup}).");

        var readings = 0;
        string? previous = null;

        try
        {
            while (!shutdownCts.IsCancellationRequested)
            {
                readings++;
                var current = EvaluateFormatted(client, cli);
                var status = previous is null ? "initial" : (current == previous ? "unchanged" : "changed");
                Console.WriteLine($"[{DateTimeOffset.UtcNow:O}] #{readings} ({status}) {cli.Key} = {current}");
                previous = current;

                if (cli.Count.HasValue && readings >= cli.Count.Value)
                {
                    break;
                }

                await Task.Delay(cli.PollInterval, shutdownCts.Token);
            }
        }
        catch (OperationCanceledException) when (shutdownCts.IsCancellationRequested)
        {
            Console.Error.WriteLine("Watch cancelled.");
        }
        finally
        {
            await client.StopAsync(CancellationToken.None);
        }

        return ExitSuccess;
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}

static string EvaluateFormatted(IFlagClient client, CliOptions cli)
{
    var key = cli.Key!;
    switch (cli.ValueType)
    {
        case FlagValueType.Bool:
        {
            var defaultValue = cli.HasDefault && bool.Parse(cli.RawDefault!);
            return client.GetBool(key, defaultValue) ? "true" : "false";
        }
        case FlagValueType.String:
        {
            var defaultValue = cli.HasDefault ? cli.RawDefault! : string.Empty;
            return client.GetString(key, defaultValue);
        }
        case FlagValueType.Int:
        {
            var defaultValue = cli.HasDefault
                ? int.Parse(cli.RawDefault!, NumberStyles.Integer, CultureInfo.InvariantCulture)
                : 0;
            return client.GetInt(key, defaultValue).ToString(CultureInfo.InvariantCulture);
        }
        case FlagValueType.Double:
        {
            var defaultValue = cli.HasDefault
                ? double.Parse(cli.RawDefault!, NumberStyles.Float, CultureInfo.InvariantCulture)
                : 0d;
            return client.GetDouble(key, defaultValue).ToString("R", CultureInfo.InvariantCulture);
        }
        case FlagValueType.Json:
        {
            using var defaultDoc = JsonDocument.Parse(cli.HasDefault ? cli.RawDefault! : "null");
            var defaultElement = defaultDoc.RootElement.Clone();
            var value = client.GetJson(key, defaultElement);
            return value.ValueKind == JsonValueKind.Undefined
                ? "null"
                : JsonSerializer.Serialize(value);
        }
        default:
            throw new InvalidOperationException($"Unsupported value type: {cli.ValueType}");
    }
}

static string FormatTypeName(FlagValueType valueType) => valueType switch
{
    FlagValueType.Bool => "bool",
    FlagValueType.String => "string",
    FlagValueType.Int => "int",
    FlagValueType.Double => "double",
    FlagValueType.Json => "json",
    _ => "string"
};
