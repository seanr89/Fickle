namespace FlagService.Sdk;

/// <summary>
/// Configuration options for <see cref="FlagClient"/>.
/// </summary>
public sealed class FlagClientOptions
{
    private string _baseUrl = string.Empty;

    /// <summary>
    /// Base URL of the FlagService API (e.g. <c>https://flags.internal</c>).
    /// Trailing slashes are trimmed automatically.
    /// </summary>
    public string BaseUrl
    {
        get => _baseUrl;
        set => _baseUrl = value is null ? string.Empty : value.Trim().TrimEnd('/');
    }

    /// <summary>
    /// Environment-scoped API key sent in the <c>X-Api-Key</c> header.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Interval between background ETag poll requests. Defaults to 45 seconds.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Maximum time to wait for the initial snapshot fetch during startup. Defaults to 2.5 seconds.
    /// </summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// When <see langword="true"/> (default), startup continues with an empty snapshot if the
    /// initial fetch fails or times out. When <see langword="false"/>, startup throws.
    /// </summary>
    public bool FailOpenOnStartup { get; set; } = true;

    /// <summary>
    /// Fractional random jitter applied to each poll interval (e.g. <c>0.10</c> for ±10%).
    /// </summary>
    public double JitterFraction { get; set; } = 0.10;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            throw new InvalidOperationException($"{nameof(FlagClientOptions)}.{nameof(BaseUrl)} is required.");
        }

        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"{nameof(FlagClientOptions)}.{nameof(BaseUrl)} must be an absolute http or https URI.");
        }

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            throw new InvalidOperationException($"{nameof(FlagClientOptions)}.{nameof(ApiKey)} is required.");
        }

        if (PollInterval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                $"{nameof(FlagClientOptions)}.{nameof(PollInterval)} must be greater than zero.");
        }

        if (StartupTimeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                $"{nameof(FlagClientOptions)}.{nameof(StartupTimeout)} must be greater than zero.");
        }

        if (!double.IsFinite(JitterFraction) || JitterFraction < 0d || JitterFraction >= 1d)
        {
            throw new InvalidOperationException(
                $"{nameof(FlagClientOptions)}.{nameof(JitterFraction)} must be a finite number in [0, 1).");
        }
    }

    internal Uri BuildSnapshotUri() => new($"{BaseUrl}/api/sdk/snapshot", UriKind.Absolute);
}
