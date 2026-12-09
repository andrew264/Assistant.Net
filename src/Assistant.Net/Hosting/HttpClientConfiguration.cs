using Assistant.Net.Options;
using Assistant.Net.Services.ExternalApis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Assistant.Net.Hosting;

internal static class HttpClientConfiguration
{
    internal static void AddAssistantHttpClients(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RedditOptions>(configuration.GetSection(RedditOptions.SectionName));
        services.Configure<ExternalApiOptions>(configuration.GetSection(ExternalApiOptions.SectionName));

        services.AddHttpClient().ConfigureHttpClientDefaults(defaults => defaults.RemoveAllLoggers());

        services.AddHttpClient(GeniusLyricsService.HttpClientName, client =>
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Assistant.Net/1.0"));

        services.AddHttpClient(UrbanDictionaryService.HttpClientName);

        services.AddHttpClient(RedditService.HttpClientName, (provider, client) =>
        {
            var username = provider.GetRequiredService<IOptions<RedditOptions>>().Value.Username ?? "UnknownBot";
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"Assistant.Net/1.0 by /u/{username}");
        });
    }
}
