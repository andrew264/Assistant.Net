using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Assistant.Net.Hosting;

internal static class LoggingConfiguration
{
    internal static void ConfigureAssistantLogging(this HostApplicationBuilder builder)
    {
        builder.Logging.ClearProviders();
        var loggerConfiguration = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .WriteTo.File("logs/log-.txt", rollingInterval: RollingInterval.Day);

        Log.Logger = loggerConfiguration.CreateLogger();
        builder.Logging.AddSerilog();
    }
}
