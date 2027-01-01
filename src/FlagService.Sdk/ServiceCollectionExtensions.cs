using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FlagService.Sdk;

/// <summary>
/// Dependency injection registration extensions for <see cref="FlagClient"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    internal const string HttpClientName = "FlagService.Sdk";

    /// <summary>
    /// Registers <see cref="FlagClientOptions"/>, a named <see cref="HttpClient"/> (via <see cref="IHttpClientFactory"/>),
    /// singleton <see cref="FlagClient"/>, <see cref="IFlagClient"/>, and its background
    /// <see cref="Microsoft.Extensions.Hosting.IHostedService"/> sharing the same instance.
    /// </summary>
    public static IServiceCollection AddFlagService(
        this IServiceCollection services,
        Action<FlagClientOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services.AddOptions<FlagClientOptions>()
            .Configure(configureOptions);
        services.AddSingleton<IValidateOptions<FlagClientOptions>, FlagClientOptionsValidator>();

        services.AddHttpClient(HttpClientName);

        services.AddSingleton<FlagClient>(sp =>
        {
            var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = httpClientFactory.CreateClient(HttpClientName);
            var options = sp.GetRequiredService<IOptions<FlagClientOptions>>();
            var logger = sp.GetService<ILogger<FlagClient>>();
            return new FlagClient(httpClient, options, logger);
        });

        services.AddSingleton<IFlagClient>(sp => sp.GetRequiredService<FlagClient>());
        services.AddHostedService(sp => sp.GetRequiredService<FlagClient>());

        return services;
    }

    private sealed class FlagClientOptionsValidator : IValidateOptions<FlagClientOptions>
    {
        public ValidateOptionsResult Validate(string? name, FlagClientOptions options)
        {
            try
            {
                options.Validate();
                return ValidateOptionsResult.Success;
            }
            catch (InvalidOperationException ex)
            {
                return ValidateOptionsResult.Fail(ex.Message);
            }
        }
    }
}
