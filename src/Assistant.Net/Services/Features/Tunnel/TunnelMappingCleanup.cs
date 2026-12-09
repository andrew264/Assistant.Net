using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

internal static class TunnelMappingCleanup
{
    private static readonly TimeSpan MappingRetention = TimeSpan.FromDays(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(12);

    internal static async Task RunAsync(IUnitOfWorkFactory uowFactory, ILogger<TunnelService> logger,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
            try
            {
                await Task.Delay(CleanupInterval, cancellationToken).ConfigureAwait(false);
                await using var uow = await uowFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
                var deleted = await uow.Tunnels.DeleteOldMappingsAsync(DateTime.UtcNow - MappingRetention)
                    .ConfigureAwait(false);
                if (deleted > 0)
                    logger.LogInformation("Pruned {Count} expired tunnel message mapping(s).", deleted);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error pruning old tunnel message mappings.");
            }
    }
}