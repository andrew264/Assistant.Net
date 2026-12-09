using Assistant.Net.Hosting;
using Assistant.Net.Options;
using Assistant.Net.Services.Core;
using Discord;
using Discord.Commands;
using Discord.Interactions;
using Discord.Rest;
using Discord.WebSocket;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

var builder = new HostApplicationBuilder(args);

builder.ConfigureAssistantHost();
builder.ConfigureAssistantLogging();

builder.Services.Configure<DiscordOptions>(builder.Configuration.GetSection(DiscordOptions.SectionName));

builder.Services.AddSingleton(new DiscordSocketConfig
{
    GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildBans |
                     GatewayIntents.GuildVoiceStates | GatewayIntents.GuildMessages |
                     GatewayIntents.GuildMessageReactions | GatewayIntents.GuildMessageTyping |
                     GatewayIntents.DirectMessages | GatewayIntents.DirectMessageReactions |
                     GatewayIntents.DirectMessageTyping |
                     GatewayIntents.GuildMembers |
                     GatewayIntents.GuildPresences |
                     GatewayIntents.MessageContent,
    UseInteractionSnowflakeDate = false,
    AlwaysDownloadUsers = true,
    LogLevel = LogSeverity.Info,
    MessageCacheSize = 2000
});

builder.Services.AddSingleton<DiscordSocketClient>();
builder.Services.AddSingleton<IDiscordClient>(p => p.GetRequiredService<DiscordSocketClient>());
builder.Services.AddSingleton<IRestClientProvider>(x => x.GetRequiredService<DiscordSocketClient>());
builder.Services.AddSingleton<CommandService>();
builder.Services.AddSingleton(provider =>
    new InteractionService(provider.GetRequiredService<DiscordSocketClient>(),
        new InteractionServiceConfig
        {
            LogLevel = LogSeverity.Verbose,
            UseCompiledLambda = true
        }));

builder.Services.AddAssistantDatabase(builder.Configuration);
builder.Services.AddAssistantHttpClients(builder.Configuration);
builder.Services.AddAssistantLavalink(builder.Configuration);
builder.Services.AddAssistantServices(builder.Configuration);

builder.Services.AddHostedService<DiscordBotService>();
builder.Services.AddHostedService<InteractionHandler>();
builder.Services.AddAssistantWorkers();

var app = builder.Build();
try
{
    await app.MigrateAssistantDatabaseAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Failed to migrate the database.");
    app.Dispose();
    await Log.CloseAndFlushAsync();
    return 1;
}

await app.RunAsync();
return 0;