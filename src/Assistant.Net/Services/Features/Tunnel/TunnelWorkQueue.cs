using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

internal sealed class TunnelWorkQueue(ILogger<TunnelService> logger) : IDisposable
{
    private readonly ConcurrentDictionary<int, Channel<Func<Task>>> _queues = new();
    private readonly CancellationTokenSource _shutdownCts = new();

    internal CancellationToken StoppingToken => _shutdownCts.Token;

    public void Dispose()
    {
        _shutdownCts.Cancel();
        CompleteQueues();
        _queues.Clear();
        _shutdownCts.Dispose();
    }

    internal async Task StopAsync()
    {
        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        CompleteQueues();
    }

    internal void Close(int tunnelId)
    {
        if (_queues.TryRemove(tunnelId, out var queue))
            queue.Writer.TryComplete();
    }

    private void CompleteQueues()
    {
        foreach (var queue in _queues.Values)
            queue.Writer.TryComplete();
    }

    internal void Enqueue(int tunnelId, Func<Task> work)
    {
        var channel = _queues.GetOrAdd(tunnelId, id =>
        {
            var ch = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            _ = Task.Run(() => ProcessTunnelQueueAsync(id, ch.Reader, _shutdownCts.Token), CancellationToken.None);
            return ch;
        });

        channel.Writer.TryWrite(work);
    }

    private async Task ProcessTunnelQueueAsync(int tunnelId, ChannelReader<Func<Task>> reader,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var work in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unhandled error processing queued work for Tunnel #{TunnelId}.", tunnelId);
                }
        }
        catch (OperationCanceledException)
        {
        }
    }
}