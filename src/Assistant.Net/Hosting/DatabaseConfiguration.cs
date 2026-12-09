using Assistant.Net.Data;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Impl;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;

namespace Assistant.Net.Hosting;

internal static class DatabaseConfiguration
{
    internal static void AddAssistantDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));

        services.AddPooledDbContextFactory<AssistantDbContext>((provider, options) =>
        {
            var dbOptions = provider.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            options.UseNpgsql(dbOptions.ConnectionString, npgsql =>
            {
                npgsql.SetPostgresVersion(19, 0);
                npgsql.MapEnum<GameType>();
            });
        });

        services.AddSingleton<IUnitOfWorkFactory, UnitOfWorkFactory>();
    }

    internal static async Task MigrateAssistantDatabaseAsync(this IHost host)
    {
        try
        {
            var dbFactory = host.Services.GetRequiredService<IDbContextFactory<AssistantDbContext>>();
            await using var dbContext = await dbFactory.CreateDbContextAsync();
            await dbContext.Database.MigrateAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Failed to connect to or create the database.");
        }
    }
}
