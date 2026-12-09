using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

public sealed record PendingTunnelInvite(
    string Code,
    int? ExistingTunnelId,
    string? Name,
    ulong SourceChannelId,
    ulong? SourceParentChannelId,
    ulong SourceGuildId,
    TunnelEndpointMode SourceMode,
    ulong CreatorUserId,
    bool SyncBotMessages,
    DateTimeOffset ExpiresAt);

public class TunnelConfigService
{
    public const int MaxEndpointsPerTunnel = 10;
    private readonly TunnelCache _cache = new();
    private readonly DiscordSocketClient _client;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly ILogger<TunnelConfigService> _logger;
    private readonly TunnelPairing _pairing;

    private readonly IUnitOfWorkFactory _uowFactory;
    private volatile bool _isLoaded;

    public TunnelConfigService(IUnitOfWorkFactory uowFactory, DiscordSocketClient client,
        ILogger<TunnelConfigService> logger)
    {
        _uowFactory = uowFactory;
        _client = client;
        _logger = logger;
        _pairing = new TunnelPairing(uowFactory, client, logger, _cache,
            (tunnel, message, excludeChannelId) => TunnelNoticeRequested?.Invoke(tunnel, message, excludeChannelId));
    }

    public event Action<int>? TunnelClosed;
    public event Action<TunnelEntity, string, ulong?>? TunnelNoticeRequested;

    public async Task EnsureLoadedAsync()
    {
        if (_isLoaded) return;

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isLoaded) return;

            await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
            var tunnels = await uow.Tunnels.GetAllAsync().ConfigureAwait(false);

            _cache.ReplaceAll(tunnels);

            _isLoaded = true;
            _logger.LogInformation("TunnelConfigService loaded {Count} tunnel(s).", tunnels.Count);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public List<TunnelEntity> GetTunnelsForChannel(ulong channelId) => _cache.GetForChannel(channelId);

    public async Task<List<TunnelEntity>> GetGuildTunnelsAsync(ulong guildId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Tunnels.GetByGuildIdAsync(guildId).ConfigureAwait(false);
    }

    public async Task<TunnelEntity?> GetTunnelByIdAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Tunnels.GetByIdAsync(tunnelId).ConfigureAwait(false);
    }

    public static bool TryResolveChannelInfo(
        ISocketMessageChannel rawChannel, out SocketGuildChannel? guildChannel, out ulong? parentChannelId) =>
        TunnelChannelRules.TryResolveChannelInfo(rawChannel, out guildChannel, out parentChannelId);

    public static (bool IsValid, string? ErrorMessage) ValidateChannelPermissions(IGuildUser user,
        SocketGuildChannel channel) =>
        TunnelChannelRules.ValidateChannelPermissions(user, channel);

    public async Task<(bool Success, string Message, PendingTunnelInvite? Invite)> CreateNewTunnelInviteAsync(
        SocketGuildUser user, SocketGuildChannel channel, ulong? parentChannelId, string? name,
        TunnelEndpointMode mode, bool syncBotMessages)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        return _pairing.CreateNewTunnelInvite(user, channel, parentChannelId, name, mode, syncBotMessages);
    }

    public async Task<(bool Success, string Message, PendingTunnelInvite? Invite)> CreateExistingTunnelInviteAsync(
        int tunnelId, SocketGuildUser user, SocketGuildChannel sourceChannel)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        return await _pairing.CreateExistingTunnelInviteAsync(tunnelId, user, sourceChannel).ConfigureAwait(false);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> LinkTunnelAsync(
        string code, SocketGuildUser userB, SocketGuildChannel channelB, ulong? parentChannelBId,
        TunnelEndpointMode modeB)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        return await _pairing.LinkTunnelAsync(code, userB, channelB, parentChannelBId, modeB).ConfigureAwait(false);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleTunnelEnabledAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.IsEnabled = !tunnel.IsEnabled;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _cache.Update(tunnel);
        return (true, tunnel.IsEnabled ? "Tunnel resumed." : "Tunnel paused.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleSyncBotsAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.SyncBotMessages = !tunnel.SyncBotMessages;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _cache.Update(tunnel);
        return (true, $"Bot message sync {(tunnel.SyncBotMessages ? "enabled" : "disabled")}.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> RenameTunnelAsync(int tunnelId,
        string? newName)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);

        var trimmed = string.IsNullOrWhiteSpace(newName) ? null : newName.Trim();
        if (trimmed is { Length: > 100 })
            return (false, "Tunnel name must be 100 characters or fewer.", null);

        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.Name = trimmed;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _cache.Update(tunnel);
        return (true, trimmed != null ? $"Tunnel renamed to '{trimmed}'." : "Tunnel name cleared.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleEndpointEnabledAsync(
        int tunnelId, ulong channelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.ChannelId == channelId);
        if (tunnel == null || endpoint == null) return (false, "Channel endpoint not found.", null);

        endpoint.IsEnabled = !endpoint.IsEnabled;
        if (endpoint.IsEnabled) endpoint.DisabledReason = null;

        await uow.SaveChangesAsync().ConfigureAwait(false);
        _cache.Update(tunnel);

        return (true, endpoint.IsEnabled ? "Channel resumed." : "Channel paused.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> CycleEndpointModeAsync(
        int tunnelId, ulong channelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.ChannelId == channelId);
        if (tunnel == null || endpoint == null) return (false, "Channel endpoint not found.", null);

        endpoint.Mode = endpoint.Mode switch
        {
            TunnelEndpointMode.TwoWay => TunnelEndpointMode.SendOnly,
            TunnelEndpointMode.SendOnly => TunnelEndpointMode.ReceiveOnly,
            _ => TunnelEndpointMode.TwoWay
        };

        await uow.SaveChangesAsync().ConfigureAwait(false);
        _cache.Update(tunnel);

        return (true, $"Channel mode set to {FormatMode(endpoint.Mode)}.", tunnel);
    }

    public async Task DisableEndpointDueToErrorAsync(int tunnelId, ulong channelId, string reason)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.ChannelId == channelId);
        if (tunnel == null || endpoint == null || !endpoint.IsEnabled) return;

        endpoint.IsEnabled = false;
        endpoint.DisabledReason = reason.Length > 200 ? reason[..200] : reason;

        await uow.SaveChangesAsync().ConfigureAwait(false);
        _cache.Update(tunnel);

        _logger.LogWarning(
            "Auto-paused dead endpoint (Channel {ChannelId}) in Tunnel #{TunnelId}: {Reason}",
            endpoint.ChannelId, tunnel.Id, endpoint.DisabledReason);
    }

    public async Task<(bool Success, bool TunnelClosedResult, string Message, TunnelEntity? Tunnel)>
        RemoveEndpointAsync(int tunnelId, ulong channelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.ChannelId == channelId);
        if (tunnel == null || endpoint == null) return (false, false, "Channel endpoint not found.", null);

        var removedLabel = ResolveChannelLabel(endpoint);

        tunnel.Endpoints.Remove(endpoint);

        if (tunnel.Endpoints.Count < 2)
        {
            var remainingCopy = TunnelCache.CloneSnapshot(tunnel);
            uow.Tunnels.Remove(tunnel);
            await uow.SaveChangesAsync().ConfigureAwait(false);

            _cache.Remove(tunnel.Id);
            TunnelClosed?.Invoke(tunnel.Id);
            TunnelNoticeRequested?.Invoke(
                remainingCopy,
                $"Tunnel notice: {removedLabel} left and {TunnelMessageFormatter.FormatTunnelDisplayName(tunnel)} was closed.",
                endpoint.ChannelId);

            _logger.LogInformation(
                "Removed endpoint {ChannelId} and auto-closed Tunnel #{TunnelId} (< 2 channels remaining).",
                endpoint.ChannelId, tunnel.Id);

            return (true, true, "Channel disconnected and tunnel closed (fewer than 2 channels remaining).", null);
        }

        await uow.SaveChangesAsync().ConfigureAwait(false);
        _cache.Update(tunnel);

        TunnelNoticeRequested?.Invoke(
            tunnel,
            $"Tunnel notice: {removedLabel} left {TunnelMessageFormatter.FormatTunnelDisplayName(tunnel)}.",
            endpoint.ChannelId);

        _logger.LogInformation("Removed endpoint {ChannelId} from Tunnel #{TunnelId}.", endpoint.ChannelId, tunnel.Id);
        return (true, false, "Channel disconnected from tunnel.", tunnel);
    }

    public async Task<bool> DeleteTunnelAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return false;

        var snapshot = TunnelCache.CloneSnapshot(tunnel);
        uow.Tunnels.Remove(tunnel);
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _cache.Remove(tunnel.Id);
        TunnelClosed?.Invoke(tunnel.Id);
        TunnelNoticeRequested?.Invoke(
            snapshot,
            $"Tunnel notice: {TunnelMessageFormatter.FormatTunnelDisplayName(snapshot)} has been closed.",
            null);

        _logger.LogInformation("Closed Tunnel #{TunnelId}.", tunnel.Id);
        return true;
    }

    public async Task RemoveChannelFromAllTunnelsAsync(ulong channelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnels = await uow.Tunnels.GetByChannelIdAsync(channelId, false).ConfigureAwait(false);
        if (tunnels.Count == 0) return;

        foreach (var tunnel in tunnels)
        {
            var endpoint = tunnel.Endpoints.FirstOrDefault(e => e.ChannelId == channelId);
            if (endpoint == null) continue;

            var removedLabel = ResolveChannelLabel(endpoint);
            tunnel.Endpoints.Remove(endpoint);

            if (tunnel.Endpoints.Count < 2)
            {
                var remainingCopy = TunnelCache.CloneSnapshot(tunnel);
                uow.Tunnels.Remove(tunnel);
                await uow.SaveChangesAsync().ConfigureAwait(false);

                _cache.Remove(tunnel.Id);
                TunnelClosed?.Invoke(tunnel.Id);
                TunnelNoticeRequested?.Invoke(
                    remainingCopy,
                    $"Tunnel notice: {removedLabel} was deleted and {TunnelMessageFormatter.FormatTunnelDisplayName(tunnel)} was closed.",
                    channelId);

                _logger.LogInformation(
                    "Auto-closed Tunnel #{TunnelId} because Channel {ChannelId} was deleted.",
                    tunnel.Id, channelId);
            }
            else
            {
                await uow.SaveChangesAsync().ConfigureAwait(false);
                _cache.Update(tunnel);

                TunnelNoticeRequested?.Invoke(
                    tunnel,
                    $"Tunnel notice: {removedLabel} was deleted and removed from {TunnelMessageFormatter.FormatTunnelDisplayName(tunnel)}.",
                    channelId);

                _logger.LogInformation(
                    "Removed deleted Channel {ChannelId} from Tunnel #{TunnelId}.",
                    channelId, tunnel.Id);
            }
        }
    }

    private string ResolveChannelLabel(TunnelEndpoint endpoint)
    {
        var guildName = _client.GetGuild(endpoint.GuildId)?.Name ?? $"Guild {endpoint.GuildId}";
        var channelName = (_client.GetChannel(endpoint.ChannelId) as SocketGuildChannel)?.Name
                          ?? endpoint.ChannelId.ToString();
        return $"`#{channelName}` (**{guildName}**)";
    }

    public static string FormatMode(TunnelEndpointMode mode) => mode switch
    {
        TunnelEndpointMode.TwoWay => "Two-Way",
        TunnelEndpointMode.SendOnly => "Send-Only",
        TunnelEndpointMode.ReceiveOnly => "Receive-Only",
        _ => mode.ToString()
    };
}