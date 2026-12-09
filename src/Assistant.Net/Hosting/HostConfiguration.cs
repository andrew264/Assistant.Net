using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Assistant.Net.Hosting;

internal static class HostConfiguration
{
    internal static void ConfigureAssistantHost(this HostApplicationBuilder builder)
    {
        builder.Services.AddSystemd();
        builder.Services.AddMemoryCache();

        builder.Configuration
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", false, true)
            .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", true, true)
            .AddEnvironmentVariables();
    }
}
