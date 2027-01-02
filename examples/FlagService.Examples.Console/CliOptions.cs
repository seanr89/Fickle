using System.Globalization;
using System.Text.Json;

namespace FlagService.Examples.ConsoleApp;

internal enum CliCommand
{
    Help,
    Get,
    Snapshot,
    Watch
}

internal enum FlagValueType
{
    Bool,
    String,
    Int,
    Double,
    Json
}

internal sealed record CliOptions(
    CliCommand Command,
    string BaseUrl,
    string ApiKey,
    TimeSpan StartupTimeout,
    bool Verbose,
    string? Key,
    FlagValueType ValueType,
    string? RawDefault,
    bool HasDefault,
    bool FailOpenOnStartup,
    string? LocalFile,
    string? ETag,
    TimeSpan PollInterval,
    int? Count);

internal sealed class CliParseResult
{
    public CliOptions? Options { get; private init; }
    public string? Error { get; private init; }
    public bool IsSuccess => Error is null && Options is not null;

    public static CliParseResult Ok(CliOptions options) => new() { Options = options };
    public static CliParseResult Fail(string error) => new() { Error = error };
}

internal static class CliParser
{
    private const string DefaultBaseUrl = "http://localhost:8080";
    private const double DefaultStartupTimeoutSeconds = 2.5;
    private const double DefaultPollIntervalSeconds = 5.0;

    public static CliParseResult Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return CliParseResult.Fail("Missing command.");
        }

        var first = args[0].Trim().ToLowerInvariant();
        if (first is "help" or "-h" or "--help")
        {
            return CliParseResult.Ok(CreateHelpOptions());
        }

        CliCommand command;
        switch (first)
        {
            case "get":
                command = CliCommand.Get;
                break;
            case "snapshot":
                command = CliCommand.Snapshot;
                break;
            case "watch":
                command = CliCommand.Watch;
                break;
            default:
                return CliParseResult.Fail($"Unknown command '{args[0]}'. Expected: get, snapshot, watch, or help.");
        }

        var baseUrl = Environment.GetEnvironmentVariable("FICKLE_BASE_URL") is { Length: > 0 } envUrl
            ? envUrl.Trim()
            : DefaultBaseUrl;
        var apiKey = Environment.GetEnvironmentVariable("FICKLE_API_KEY")?.Trim() ?? string.Empty;
        var startupTimeoutSeconds = DefaultStartupTimeoutSeconds;
        var pollIntervalSeconds = DefaultPollIntervalSeconds;
        var verbose = false;
        string? key = null;
        var valueType = FlagValueType.String;
        string? rawDefault = null;
        var hasDefault = false;
        var failOpenOnStartup = command == CliCommand.Watch;
        string? localFile = null;
        string? etag = null;
        int? count = null;

        for (var i = 1; i < args.Length; i++)
        {
            var token = args[i];
            if (token is "-h" or "--help")
            {
                return CliParseResult.Ok(CreateHelpOptions());
            }

            if (token is "-v" or "--verbose")
            {
                verbose = true;
                continue;
            }

            var (name, inlineValue, hasInlineValue) = SplitOption(token);

            if (name == "--fail-open")
            {
                if (hasInlineValue)
                {
                    if (!bool.TryParse(inlineValue, out failOpenOnStartup))
                    {
                        return CliParseResult.Fail($"Invalid boolean value '{inlineValue}' for --fail-open.");
                    }
                }
                else if (i + 1 < args.Length && bool.TryParse(args[i + 1], out var parsedFailOpen))
                {
                    failOpenOnStartup = parsedFailOpen;
                    i++;
                }
                else
                {
                    failOpenOnStartup = true;
                }

                continue;
            }

            if (!name.StartsWith("--", StringComparison.Ordinal))
            {
                return CliParseResult.Fail($"Unexpected argument '{token}'.");
            }

            string value;
            if (hasInlineValue)
            {
                value = inlineValue!;
            }
            else if (i + 1 < args.Length)
            {
                value = args[++i];
            }
            else
            {
                return CliParseResult.Fail($"Option '{name}' requires a value.");
            }

            switch (name)
            {
                case "--base-url":
                    baseUrl = value.Trim();
                    break;
                case "--api-key":
                    apiKey = value.Trim();
                    break;
                case "--startup-timeout":
                    if (!TryParsePositiveDouble(value, out startupTimeoutSeconds))
                    {
                        return CliParseResult.Fail($"Option '--startup-timeout' must be a positive number of seconds (got '{value}').");
                    }
                    break;
                case "--key":
                    if (command == CliCommand.Snapshot)
                    {
                        return CliParseResult.Fail("Option '--key' is not supported by 'snapshot'.");
                    }
                    key = value.Trim();
                    break;
                case "--type":
                    if (command == CliCommand.Snapshot)
                    {
                        return CliParseResult.Fail("Option '--type' is not supported by 'snapshot'.");
                    }
                    if (!TryParseValueType(value, out valueType))
                    {
                        return CliParseResult.Fail($"Invalid type '{value}'. Expected: bool, string, int, double, or json.");
                    }
                    break;
                case "--default":
                    if (command == CliCommand.Snapshot)
                    {
                        return CliParseResult.Fail("Option '--default' is not supported by 'snapshot'.");
                    }
                    rawDefault = value;
                    hasDefault = true;
                    break;
                case "--local-file":
                    if (command != CliCommand.Get)
                    {
                        return CliParseResult.Fail("Option '--local-file' is only supported by 'get'.");
                    }
                    localFile = value.Trim();
                    break;
                case "--etag":
                    if (command != CliCommand.Snapshot)
                    {
                        return CliParseResult.Fail("Option '--etag' is only supported by 'snapshot'.");
                    }
                    etag = value;
                    break;
                case "--poll-interval":
                    if (command != CliCommand.Watch)
                    {
                        return CliParseResult.Fail("Option '--poll-interval' is only supported by 'watch'.");
                    }
                    if (!TryParsePositiveDouble(value, out pollIntervalSeconds))
                    {
                        return CliParseResult.Fail($"Option '--poll-interval' must be a positive number of seconds (got '{value}').");
                    }
                    break;
                case "--count":
                    if (command != CliCommand.Watch)
                    {
                        return CliParseResult.Fail("Option '--count' is only supported by 'watch'.");
                    }
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount) || parsedCount <= 0)
                    {
                        return CliParseResult.Fail($"Option '--count' must be a positive integer (got '{value}').");
                    }
                    count = parsedCount;
                    break;
                default:
                    return CliParseResult.Fail($"Unknown option '{name}'.");
            }
        }

        if (command is CliCommand.Get or CliCommand.Watch && string.IsNullOrWhiteSpace(key))
        {
            return CliParseResult.Fail($"Command '{first}' requires --key <key>.");
        }

        if (hasDefault && !ValidateDefaultValue(valueType, rawDefault!, out var defaultError))
        {
            return CliParseResult.Fail(defaultError);
        }

        var requiresRemoteConfig = !(command == CliCommand.Get && !string.IsNullOrWhiteSpace(localFile));
        if (requiresRemoteConfig)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) ||
                !Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsedUri) ||
                (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
            {
                return CliParseResult.Fail($"Invalid --base-url '{baseUrl}'. Must be an absolute http or https URI.");
            }

            baseUrl = baseUrl.TrimEnd('/');

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return CliParseResult.Fail(
                    "Missing API key. Pass --api-key <cfg_...> or set the FICKLE_API_KEY environment variable.");
            }
        }

        return CliParseResult.Ok(new CliOptions(
            Command: command,
            BaseUrl: baseUrl,
            ApiKey: apiKey,
            StartupTimeout: TimeSpan.FromSeconds(startupTimeoutSeconds),
            Verbose: verbose,
            Key: key,
            ValueType: valueType,
            RawDefault: rawDefault,
            HasDefault: hasDefault,
            FailOpenOnStartup: failOpenOnStartup,
            LocalFile: localFile,
            ETag: etag,
            PollInterval: TimeSpan.FromSeconds(pollIntervalSeconds),
            Count: count));
    }

    public static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("""
            Fickle Console Query / Smoke-Test Tool (FlagService.Sdk)

            Usage:
              FlagService.Examples.Console <command> [options]

            Commands:
              get       Evaluate a single flag key using FlagClient (or LocalFlagClient with --local-file)
              snapshot  Request GET /api/sdk/snapshot directly using X-Api-Key and optional If-None-Match
              watch     Poll a flag key continuously with FlagClient (Ctrl+C or --count to stop)
              help      Show this help message

            Common options:
              --base-url <url>           Fickle API base URL (env: FICKLE_BASE_URL, default: http://localhost:8080)
              --api-key <key>            Environment API key (env: FICKLE_API_KEY; required unless --local-file)
              --startup-timeout <sec>    Initial fetch timeout in seconds (default: 2.5)
              -v, --verbose              Write debug/info SDK logs to stderr
              -h, --help                 Show this help message

            Options for 'get':
              --key <key>                Flag key to evaluate (required)
              --type <type>              bool | string | int | double | json (default: string)
              --default <value>          Fallback value parsed according to --type
              --fail-open [true|false]   Continue with empty snapshot on startup error/timeout (default: false)
              --local-file <path>        Evaluate from a local JSON file via LocalFlagClient (no server required)

            Options for 'snapshot':
              --etag <etag>              Send If-None-Match header (e.g. '"1"') to verify 304 Not Modified

            Options for 'watch':
              --key <key>                Flag key to evaluate (required)
              --type <type>              bool | string | int | double | json (default: string)
              --default <value>          Fallback value parsed according to --type
              --poll-interval <sec>      Background poll interval in seconds (default: 5)
              --fail-open [true|false]   Continue with empty snapshot on startup error/timeout (default: true)
              --count <n>                Exit after <n> readings instead of running until Ctrl+C

            Exit codes:
              0  Success
              1  Runtime / HTTP / timeout failure
              2  Invalid CLI arguments or missing configuration
            """);
    }

    private static CliOptions CreateHelpOptions() =>
        new(
            Command: CliCommand.Help,
            BaseUrl: DefaultBaseUrl,
            ApiKey: string.Empty,
            StartupTimeout: TimeSpan.FromSeconds(DefaultStartupTimeoutSeconds),
            Verbose: false,
            Key: null,
            ValueType: FlagValueType.String,
            RawDefault: null,
            HasDefault: false,
            FailOpenOnStartup: false,
            LocalFile: null,
            ETag: null,
            PollInterval: TimeSpan.FromSeconds(DefaultPollIntervalSeconds),
            Count: null);

    private static (string Name, string? Value, bool HasInlineValue) SplitOption(string token)
    {
        var equalsIndex = token.IndexOf('=');
        if (equalsIndex < 0)
        {
            return (token.ToLowerInvariant(), null, false);
        }

        return (token[..equalsIndex].ToLowerInvariant(), token[(equalsIndex + 1)..], true);
    }

    private static bool TryParsePositiveDouble(string raw, out double value) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value) &&
        value > 0d;

    private static bool TryParseValueType(string raw, out FlagValueType valueType)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "bool":
            case "boolean":
                valueType = FlagValueType.Bool;
                return true;
            case "string":
                valueType = FlagValueType.String;
                return true;
            case "int":
            case "integer":
                valueType = FlagValueType.Int;
                return true;
            case "double":
            case "number":
                valueType = FlagValueType.Double;
                return true;
            case "json":
                valueType = FlagValueType.Json;
                return true;
            default:
                valueType = FlagValueType.String;
                return false;
        }
    }

    private static bool ValidateDefaultValue(FlagValueType valueType, string rawDefault, out string error)
    {
        switch (valueType)
        {
            case FlagValueType.Bool:
                if (!bool.TryParse(rawDefault, out _))
                {
                    error = $"Invalid bool value '{rawDefault}' for --default.";
                    return false;
                }
                break;
            case FlagValueType.Int:
                if (!int.TryParse(rawDefault, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    error = $"Invalid int value '{rawDefault}' for --default.";
                    return false;
                }
                break;
            case FlagValueType.Double:
                if (!double.TryParse(rawDefault, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ||
                    !double.IsFinite(d))
                {
                    error = $"Invalid double value '{rawDefault}' for --default.";
                    return false;
                }
                break;
            case FlagValueType.Json:
                try
                {
                    using var _ = JsonDocument.Parse(rawDefault);
                }
                catch (JsonException ex)
                {
                    error = $"Invalid json value for --default: {ex.Message}";
                    return false;
                }
                break;
        }

        error = string.Empty;
        return true;
    }
}
