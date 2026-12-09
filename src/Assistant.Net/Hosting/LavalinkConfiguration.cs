using Assistant.Net.Options;
using Lavalink4NET;
using Lavalink4NET.Cluster;
using Lavalink4NET.Cluster.Extensions;
using Lavalink4NET.Cluster.Nodes;
using Lavalink4NET.DiscordNet;
using Lavalink4NET.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serilog;

namespace Assistant.Net.Hosting;

internal static class LavalinkConfiguration
{
    internal static void AddAssistantLavalink(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(LavalinkOptions.SectionName);
        services.Configure<LavalinkOptions>(section);
        var lavalinkSettings = section.Get<LavalinkOptions>();

        if (lavalinkSettings is { Nodes.Count: 1 })
        {
            services.AddLavalink<DiscordClientWrapper>();
            services.AddOptions<AudioServiceOptions>()
                .Configure<IOptions<LavalinkOptions>>((options, appLavalinkOptionsWrapper) =>
                {
                    var node = appLavalinkOptionsWrapper.Value.Nodes.First();
                    options.BaseAddress = new Uri(node.Uri);
                    options.Passphrase = node.Password;
                    options.Label = node.Name;
                    options.ReadyTimeout = TimeSpan.FromSeconds(30);
                });
        }
        else
        {
            services.AddLavalinkCluster<DiscordClientWrapper>();
            services.AddOptions<ClusterAudioServiceOptions>()
                .Configure<IOptions<LavalinkOptions>>((clusterOptions, appLavalinkOptionsWrapper) =>
                {
                    var appLavalinkOptions = appLavalinkOptionsWrapper.Value;
                    if (!appLavalinkOptions.IsValid)
                    {
                        Log.Warning("Lavalink configuration is invalid or empty. Music features will fail.");
                        return;
                    }

                    clusterOptions.Nodes =
                    [
                        .. appLavalinkOptions.Nodes.Select(node => new LavalinkClusterNodeOptions
                        {
                            BaseAddress = new Uri(node.Uri),
                            Passphrase = node.Password,
                            Label = node.Name
                        })
                    ];
                    clusterOptions.ReadyTimeout = TimeSpan.FromSeconds(30);
                });
        }
    }
}
