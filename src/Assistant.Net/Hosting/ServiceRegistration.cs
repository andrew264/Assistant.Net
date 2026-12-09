using Assistant.Net.Options;
using Assistant.Net.Services.Core;
using Assistant.Net.Services.Data;
using Assistant.Net.Services.ExternalApis;
using Assistant.Net.Services.Features;
using Assistant.Net.Services.Features.Tunnel;
using Assistant.Net.Services.Games;
using Assistant.Net.Services.Logging;
using Assistant.Net.Services.Music;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Assistant.Net.Hosting;

internal static class ServiceRegistration
{
    internal static void AddAssistantServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<MusicOptions>(configuration.GetSection(MusicOptions.SectionName));

        services.AddSingleton<GameStatsService>();
        services.AddSingleton<MusicHistoryService>();
        services.AddSingleton<PlaylistService>();
        services.AddSingleton<UserService>();
        services.AddSingleton<GameSessionService>();
        services.AddHostedService<GameTimeoutSweeperService>();
        services.AddSingleton<PollService>();
        services.AddSingleton<StarboardConfigService>();
        services.AddSingleton<LoggingConfigService>();
        services.AddSingleton<BotSettingsService>();
        services.AddSingleton<TunnelConfigService>();
        services.AddSingleton<ReminderService>();
        services.AddSingleton<WebhookService>();
        services.AddSingleton<MessageCleanupQueue>();
        services.AddSingleton<MusicService>();

        // External APIs
        services.AddSingleton<UrbanDictionaryService>();
        services.AddSingleton<RedditService>();
        services.AddSingleton<GeniusLyricsService>();

        // Observers (Hooking Discord events)
        services.AddHostedService<UserActivityTrackingService>();
        services.AddHostedService<StarboardService>();
        services.AddHostedService<TunnelService>();
        services.AddHostedService<MessageLogger>();
        services.AddHostedService<UserLogger>();
        services.AddHostedService<VoiceLogger>();
        services.AddHostedService<PresenceLogger>();

        // Hybrid Services
        services.AddSingleton<DmRelayService>();
        services.AddHostedService(p => p.GetRequiredService<DmRelayService>());

        services.AddSingleton<NowPlayingService>();
        services.AddHostedService(p => p.GetRequiredService<NowPlayingService>());
    }

    internal static void AddAssistantWorkers(this IServiceCollection services)
    {
        services.AddHostedService<ReminderWorker>();
        services.AddHostedService<MessageCleanupWorker>();
    }
}