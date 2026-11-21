using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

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

public class TunnelConfigService(
    IUnitOfWorkFactory uowFactory,
    DiscordSocketClient client,
    ILogger<TunnelConfigService> logger)
{
    public const int MaxEndpointsPerTunnel = 10;
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly TimeSpan PairingTtl = TimeSpan.FromMinutes(5);

    private readonly Lock _cacheLock = new();
    private readonly ConcurrentDictionary<ulong, ImmutableArray<int>> _channelToTunnelIds = new();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _linkLock = new(1, 1);

    private readonly ConcurrentDictionary<string, PendingTunnelInvite> _pendingInvites =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<int, TunnelEntity> _tunnelsById = new();
    private volatile bool _isLoaded;

    public event Action<int>? TunnelClosed;
    public event Action<TunnelEntity, string, ulong?>? TunnelNoticeRequested;

    public async Task EnsureLoadedAsync()
    {
        if (_isLoaded) return;

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isLoaded) return;

            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            var tunnels = await uow.Tunnels.GetAllAsync().ConfigureAwait(false);

            lock (_cacheLock)
            {
                _tunnelsById.Clear();
                _channelToTunnelIds.Clear();

                foreach (var tunnel in tunnels)
                    CacheTunnelLocked(tunnel);
            }

            _isLoaded = true;
            logger.LogInformation("TunnelConfigService loaded {Count} tunnel(s).", tunnels.Count);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public List<TunnelEntity> GetTunnelsForChannel(ulong channelId)
    {
        if (!_channelToTunnelIds.TryGetValue(channelId, out var tunnelIds) || tunnelIds.IsDefaultOrEmpty)
            return [];

        List<TunnelEntity> result = new(tunnelIds.Length);
        foreach (var id in tunnelIds)
            if (_tunnelsById.TryGetValue(id, out var tunnel))
                result.Add(tunnel);

        return result;
    }

    public async Task<List<TunnelEntity>> GetGuildTunnelsAsync(ulong guildId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Tunnels.GetByGuildIdAsync(guildId).ConfigureAwait(false);
    }

    public async Task<TunnelEntity?> GetTunnelByIdAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Tunnels.GetByIdAsync(tunnelId).ConfigureAwait(false);
    }

    public static bool TryResolveChannelInfo(
        ISocketMessageChannel rawChannel,
        out SocketGuildChannel? guildChannel,
        out ulong? parentChannelId)
    {
        if (rawChannel is SocketThreadChannel thread)
        {
            if (thread.ParentChannel is SocketGuildChannel and IIntegrationChannel)
            {
                guildChannel = thread;
                parentChannelId = thread.ParentChannel.Id;
                return true;
            }

            guildChannel = null;
            parentChannelId = null;
            return false;
        }

        if (rawChannel is SocketTextChannel textChannel)
        {
            guildChannel = textChannel;
            parentChannelId = null;
            return true;
        }

        guildChannel = null;
        parentChannelId = null;
        return false;
    }

    public static (bool IsValid, string? ErrorMessage) ValidateChannelPermissions(
        IGuildUser user,
        SocketGuildChannel channel)
    {
        if (channel is SocketThreadChannel thread)
        {
            if (thread.ParentChannel is not ({ } parentChannel and IIntegrationChannel))
                return (false, "This thread's parent channel does not support webhooks.");

            var userThreadPerms = user.GetPermissions(thread);
            var userParentPerms = user.GetPermissions(parentChannel);
            List<string> missingUserPerms = [];

            if (!userThreadPerms.ViewChannel) missingUserPerms.Add("View Channel");
            if (userThreadPerms is { ManageMessages: false, ManageThreads: false })
                missingUserPerms.Add("Manage Messages or Manage Threads");
            if (!userParentPerms.ManageWebhooks) missingUserPerms.Add("Manage Webhooks");

            if (missingUserPerms.Count > 0)
                return (false,
                    $"You lack the required permissions in {thread.Mention} (**{thread.Guild.Name}**): {string.Join(", ", missingUserPerms)}.");

            var botUser = thread.Guild.CurrentUser;
            if (botUser == null)
                return (false, $"Could not resolve bot permissions in **{thread.Guild.Name}**.");

            var botThreadPerms = botUser.GetPermissions(thread);
            var botParentPerms = botUser.GetPermissions(parentChannel);
            List<string> missingBotPerms = [];

            if (!botThreadPerms.ViewChannel) missingBotPerms.Add("View Channel");
            if (!botThreadPerms.SendMessagesInThreads) missingBotPerms.Add("Send Messages in Threads");
            if (!botParentPerms.ManageWebhooks) missingBotPerms.Add("Manage Webhooks");
            if (!botThreadPerms.EmbedLinks) missingBotPerms.Add("Embed Links");
            if (!botThreadPerms.AttachFiles) missingBotPerms.Add("Attach Files");

            if (missingBotPerms.Count > 0)
                return (false,
                    $"I lack the required permissions in {thread.Mention} (**{thread.Guild.Name}**): {string.Join(", ", missingBotPerms)}.");

            return (true, null);
        }

        if (channel is not SocketTextChannel textChannel)
            return (false, "Tunnels can only be created in text channels or threads.");

        var userPerms = user.GetPermissions(textChannel);
        List<string> missingTextUserPerms = [];

        if (!userPerms.ViewChannel) missingTextUserPerms.Add("View Channel");
        if (!userPerms.ManageMessages) missingTextUserPerms.Add("Manage Messages");
        if (!userPerms.ManageWebhooks) missingTextUserPerms.Add("Manage Webhooks");

        if (missingTextUserPerms.Count > 0)
            return (false,
                $"You lack the required permissions in {textChannel.Mention} (**{textChannel.Guild.Name}**): {string.Join(", ", missingTextUserPerms)}.");

        var textBotUser = textChannel.Guild.CurrentUser;
        if (textBotUser == null)
            return (false, $"Could not resolve bot permissions in **{textChannel.Guild.Name}**.");

        var botPerms = textBotUser.GetPermissions(textChannel);
        List<string> missingTextBotPerms = [];

        if (!botPerms.ViewChannel) missingTextBotPerms.Add("View Channel");
        if (!botPerms.SendMessages) missingTextBotPerms.Add("Send Messages");
        if (!botPerms.ManageWebhooks) missingTextBotPerms.Add("Manage Webhooks");
        if (!botPerms.EmbedLinks) missingTextBotPerms.Add("Embed Links");
        if (!botPerms.AttachFiles) missingTextBotPerms.Add("Attach Files");

        if (missingTextBotPerms.Count > 0)
            return (false,
                $"I lack the required permissions in {textChannel.Mention} (**{textChannel.Guild.Name}**): {string.Join(", ", missingTextBotPerms)}.");

        return (true, null);
    }

    public async Task<(bool Success, string Message, PendingTunnelInvite? Invite)> CreateNewTunnelInviteAsync(
        SocketGuildUser user,
        SocketGuildChannel channel,
        ulong? parentChannelId,
        string? name,
        TunnelEndpointMode mode,
        bool syncBotMessages)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        CleanupExpiredInvites();

        var (isValid, permError) = ValidateChannelPermissions(user, channel);
        if (!isValid) return (false, permError!, null);

        var trimmedName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (trimmedName is { Length: > 100 })
            return (false, "Tunnel name must be 100 characters or fewer.", null);

        var code = GeneratePairingCode();
        var invite = new PendingTunnelInvite(
            code,
            null,
            trimmedName,
            channel.Id,
            parentChannelId,
            channel.Guild.Id,
            mode,
            user.Id,
            syncBotMessages,
            DateTimeOffset.UtcNow.Add(PairingTtl));

        if (!_pendingInvites.TryAdd(code, invite))
            return (false, "Failed to generate a pairing code. Please try again.", null);

        logger.LogInformation(
            "Created new tunnel invite {Code} by User {UserId} for Channel {ChannelId} ({GuildId})",
            code, user.Id, channel.Id, channel.Guild.Id);

        return (true, code, invite);
    }

    public async Task<(bool Success, string Message, PendingTunnelInvite? Invite)> CreateExistingTunnelInviteAsync(
        int tunnelId,
        SocketGuildUser user,
        SocketGuildChannel sourceChannel)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        CleanupExpiredInvites();

        var tunnel = await GetTunnelByIdAsync(tunnelId).ConfigureAwait(false);
        if (tunnel == null)
            return (false, "Tunnel not found.", null);

        if (tunnel.Endpoints.Count >= MaxEndpointsPerTunnel)
            return (false, $"This tunnel has reached the maximum limit of {MaxEndpointsPerTunnel} channels.", null);

        var code = GeneratePairingCode();
        var invite = new PendingTunnelInvite(
            code,
            tunnel.Id,
            tunnel.Name,
            sourceChannel.Id,
            sourceChannel is SocketThreadChannel t ? t.ParentChannel.Id : null,
            sourceChannel.Guild.Id,
            TunnelEndpointMode.TwoWay,
            user.Id,
            tunnel.SyncBotMessages,
            DateTimeOffset.UtcNow.Add(PairingTtl));

        if (!_pendingInvites.TryAdd(code, invite))
            return (false, "Failed to generate an invite code. Please try again.", null);

        logger.LogInformation(
            "Created invite {Code} for existing Tunnel #{TunnelId} by User {UserId}",
            code, tunnel.Id, user.Id);

        return (true, code, invite);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> LinkTunnelAsync(
        string code,
        SocketGuildUser userB,
        SocketGuildChannel channelB,
        ulong? parentChannelBId,
        TunnelEndpointMode modeB)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);

        await _linkLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CleanupExpiredInvites();

            var normalizedCode = code.Trim().ToUpperInvariant();
            if (!_pendingInvites.TryGetValue(normalizedCode, out var invite))
                return (false, "Invalid or expired pairing code. Run `/tunnel open` or generate an invite first.",
                    null);

            if (invite.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                _pendingInvites.TryRemove(normalizedCode, out _);
                return (false, "That pairing code has expired. Please generate a new one.", null);
            }

            var (validB, errorB) = ValidateChannelPermissions(userB, channelB);
            if (!validB) return (false, errorB!, null);

            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

            if (invite.ExistingTunnelId.HasValue)
            {
                var existingTunnel = await uow.Tunnels.GetByIdAsync(invite.ExistingTunnelId.Value, false)
                    .ConfigureAwait(false);

                if (existingTunnel == null)
                {
                    _pendingInvites.TryRemove(normalizedCode, out _);
                    return (false, "That tunnel no longer exists.", null);
                }

                if (existingTunnel.Endpoints.Any(e => e.ChannelId == channelB.Id))
                    return (false, $"{FormatChannelMention(channelB)} is already connected to this tunnel.", null);

                if (existingTunnel.Endpoints.Count >= MaxEndpointsPerTunnel)
                    return (false,
                        $"This tunnel has reached the maximum limit of {MaxEndpointsPerTunnel} channels.", null);

                await uow.Guilds.EnsureExistsAsync(channelB.Guild.Id).ConfigureAwait(false);
                await uow.Users.EnsureExistsAsync(userB.Id).ConfigureAwait(false);

                var newEndpoint = new TunnelEndpointEntity
                {
                    TunnelId = existingTunnel.Id,
                    GuildId = channelB.Guild.Id,
                    ChannelId = channelB.Id,
                    ParentChannelId = parentChannelBId,
                    Mode = modeB,
                    IsEnabled = true,
                    AddedByUserId = userB.Id,
                    JoinedAt = DateTime.UtcNow
                };

                uow.Tunnels.AddEndpoint(newEndpoint);
                await uow.SaveChangesAsync().ConfigureAwait(false);

                UpdateCache(existingTunnel);

                logger.LogInformation(
                    "Added Channel {ChannelId} ({GuildName}) to Tunnel #{TunnelId} by User {UserId}",
                    channelB.Id, channelB.Guild.Name, existingTunnel.Id, userB.Id);

                TunnelNoticeRequested?.Invoke(
                    existingTunnel,
                    $"Tunnel notice: `#{channelB.Name}` (**{channelB.Guild.Name}**) joined {FormatTunnelDisplayName(existingTunnel)}.",
                    channelB.Id);

                return (true, "Channel added to tunnel.", existingTunnel);
            }
            else
            {
                if (invite.SourceChannelId == channelB.Id)
                    return (false, "You cannot link a channel to itself.", null);

                if (client.GetChannel(invite.SourceChannelId) is not SocketGuildChannel channelA)
                {
                    _pendingInvites.TryRemove(normalizedCode, out _);
                    return (false, "The source channel is no longer accessible.", null);
                }

                await uow.Guilds.EnsureExistsAsync(channelA.Guild.Id).ConfigureAwait(false);
                await uow.Guilds.EnsureExistsAsync(channelB.Guild.Id).ConfigureAwait(false);
                await uow.Users.EnsureExistsAsync(invite.CreatorUserId).ConfigureAwait(false);
                await uow.Users.EnsureExistsAsync(userB.Id).ConfigureAwait(false);

                var tunnel = new TunnelEntity
                {
                    Name = invite.Name,
                    IsEnabled = true,
                    SyncBotMessages = invite.SyncBotMessages,
                    CreatedByUserId = invite.CreatorUserId,
                    CreatedAt = DateTime.UtcNow,
                    Endpoints =
                    [
                        new TunnelEndpointEntity
                        {
                            GuildId = channelA.Guild.Id,
                            ChannelId = channelA.Id,
                            ParentChannelId = invite.SourceParentChannelId,
                            Mode = invite.SourceMode,
                            IsEnabled = true,
                            AddedByUserId = invite.CreatorUserId,
                            JoinedAt = DateTime.UtcNow
                        },
                        new TunnelEndpointEntity
                        {
                            GuildId = channelB.Guild.Id,
                            ChannelId = channelB.Id,
                            ParentChannelId = parentChannelBId,
                            Mode = modeB,
                            IsEnabled = true,
                            AddedByUserId = userB.Id,
                            JoinedAt = DateTime.UtcNow
                        }
                    ]
                };

                uow.Tunnels.Add(tunnel);
                await uow.SaveChangesAsync().ConfigureAwait(false);

                // Promote invite so the same code can link additional channels until TTL expires
                _pendingInvites[normalizedCode] = invite with { ExistingTunnelId = tunnel.Id };

                UpdateCache(tunnel);

                logger.LogInformation(
                    "Linked Tunnel #{TunnelId}: {GuildA}/#{ChannelA} <-> {GuildB}/#{ChannelB} by User {UserId}",
                    tunnel.Id, channelA.Guild.Name, channelA.Name, channelB.Guild.Name, channelB.Name, userB.Id);

                TunnelNoticeRequested?.Invoke(
                    tunnel,
                    $"Tunnel notice: {FormatTunnelDisplayName(tunnel)} is now connected with `#{channelB.Name}` (**{channelB.Guild.Name}**).",
                    channelB.Id);

                return (true, "Tunnel connected.", tunnel);
            }
        }
        finally
        {
            _linkLock.Release();
        }
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleTunnelEnabledAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.IsEnabled = !tunnel.IsEnabled;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        UpdateCache(tunnel);
        return (true, tunnel.IsEnabled ? "Tunnel resumed." : "Tunnel paused.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleSyncBotsAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.SyncBotMessages = !tunnel.SyncBotMessages;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        UpdateCache(tunnel);
        return (true, $"Bot message sync {(tunnel.SyncBotMessages ? "enabled" : "disabled")}.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> RenameTunnelAsync(int tunnelId,
        string? newName)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);

        var trimmed = string.IsNullOrWhiteSpace(newName) ? null : newName.Trim();
        if (trimmed is { Length: > 100 })
            return (false, "Tunnel name must be 100 characters or fewer.", null);

        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.Name = trimmed;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        UpdateCache(tunnel);
        return (true, trimmed != null ? $"Tunnel renamed to '{trimmed}'." : "Tunnel name cleared.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleEndpointEnabledAsync(
        int tunnelId, int endpointId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.Id == endpointId);
        if (tunnel == null || endpoint == null) return (false, "Channel endpoint not found.", null);

        endpoint.IsEnabled = !endpoint.IsEnabled;
        if (endpoint.IsEnabled) endpoint.DisabledReason = null;

        await uow.SaveChangesAsync().ConfigureAwait(false);
        UpdateCache(tunnel);

        return (true, endpoint.IsEnabled ? "Channel resumed." : "Channel paused.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> CycleEndpointModeAsync(
        int tunnelId, int endpointId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.Id == endpointId);
        if (tunnel == null || endpoint == null) return (false, "Channel endpoint not found.", null);

        endpoint.Mode = endpoint.Mode switch
        {
            TunnelEndpointMode.TwoWay => TunnelEndpointMode.SendOnly,
            TunnelEndpointMode.SendOnly => TunnelEndpointMode.ReceiveOnly,
            _ => TunnelEndpointMode.TwoWay
        };

        await uow.SaveChangesAsync().ConfigureAwait(false);
        UpdateCache(tunnel);

        return (true, $"Channel mode set to {FormatMode(endpoint.Mode)}.", tunnel);
    }

    public async Task DisableEndpointDueToErrorAsync(int tunnelId, int endpointId, string reason)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.Id == endpointId);
        if (tunnel == null || endpoint == null || !endpoint.IsEnabled) return;

        endpoint.IsEnabled = false;
        endpoint.DisabledReason = reason.Length > 200 ? reason[..200] : reason;

        await uow.SaveChangesAsync().ConfigureAwait(false);
        UpdateCache(tunnel);

        logger.LogWarning(
            "Auto-paused dead endpoint {EndpointId} (Channel {ChannelId}) in Tunnel #{TunnelId}: {Reason}",
            endpoint.Id, endpoint.ChannelId, tunnel.Id, endpoint.DisabledReason);
    }

    public async Task<(bool Success, bool TunnelClosedResult, string Message, TunnelEntity? Tunnel)>
        RemoveEndpointAsync(int tunnelId, int endpointId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        var endpoint = tunnel?.Endpoints.FirstOrDefault(e => e.Id == endpointId);
        if (tunnel == null || endpoint == null) return (false, false, "Channel endpoint not found.", null);

        var removedLabel = ResolveChannelLabel(endpoint);

        tunnel.Endpoints.Remove(endpoint);
        uow.Tunnels.RemoveEndpoint(endpoint);

        if (tunnel.Endpoints.Count < 2)
        {
            var remainingCopy = CloneSnapshot(tunnel);
            uow.Tunnels.Remove(tunnel);
            await uow.SaveChangesAsync().ConfigureAwait(false);

            UncacheTunnel(tunnel.Id);
            TunnelClosed?.Invoke(tunnel.Id);
            TunnelNoticeRequested?.Invoke(
                remainingCopy,
                $"Tunnel notice: {removedLabel} left and {FormatTunnelDisplayName(tunnel)} was closed.",
                endpoint.ChannelId);

            logger.LogInformation(
                "Removed endpoint {ChannelId} and auto-closed Tunnel #{TunnelId} (< 2 channels remaining).",
                endpoint.ChannelId, tunnel.Id);

            return (true, true, "Channel disconnected and tunnel closed (fewer than 2 channels remaining).", null);
        }

        await uow.SaveChangesAsync().ConfigureAwait(false);
        UpdateCache(tunnel);

        TunnelNoticeRequested?.Invoke(
            tunnel,
            $"Tunnel notice: {removedLabel} left {FormatTunnelDisplayName(tunnel)}.",
            endpoint.ChannelId);

        logger.LogInformation("Removed endpoint {ChannelId} from Tunnel #{TunnelId}.", endpoint.ChannelId, tunnel.Id);
        return (true, false, "Channel disconnected from tunnel.", tunnel);
    }

    public async Task<bool> DeleteTunnelAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return false;

        var snapshot = CloneSnapshot(tunnel);
        uow.Tunnels.Remove(tunnel);
        await uow.SaveChangesAsync().ConfigureAwait(false);

        UncacheTunnel(tunnel.Id);
        TunnelClosed?.Invoke(tunnel.Id);
        TunnelNoticeRequested?.Invoke(
            snapshot,
            $"Tunnel notice: {FormatTunnelDisplayName(snapshot)} has been closed.",
            null);

        logger.LogInformation("Closed Tunnel #{TunnelId}.", tunnel.Id);
        return true;
    }

    public async Task RemoveChannelFromAllTunnelsAsync(ulong channelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnels = await uow.Tunnels.GetByChannelIdAsync(channelId, false).ConfigureAwait(false);
        if (tunnels.Count == 0) return;

        foreach (var tunnel in tunnels)
        {
            var endpoint = tunnel.Endpoints.FirstOrDefault(e => e.ChannelId == channelId);
            if (endpoint == null) continue;

            var removedLabel = ResolveChannelLabel(endpoint);
            tunnel.Endpoints.Remove(endpoint);
            uow.Tunnels.RemoveEndpoint(endpoint);

            if (tunnel.Endpoints.Count < 2)
            {
                var remainingCopy = CloneSnapshot(tunnel);
                uow.Tunnels.Remove(tunnel);
                await uow.SaveChangesAsync().ConfigureAwait(false);

                UncacheTunnel(tunnel.Id);
                TunnelClosed?.Invoke(tunnel.Id);
                TunnelNoticeRequested?.Invoke(
                    remainingCopy,
                    $"Tunnel notice: {removedLabel} was deleted and {FormatTunnelDisplayName(tunnel)} was closed.",
                    channelId);

                logger.LogInformation(
                    "Auto-closed Tunnel #{TunnelId} because Channel {ChannelId} was deleted.",
                    tunnel.Id, channelId);
            }
            else
            {
                await uow.SaveChangesAsync().ConfigureAwait(false);
                UpdateCache(tunnel);

                TunnelNoticeRequested?.Invoke(
                    tunnel,
                    $"Tunnel notice: {removedLabel} was deleted and removed from {FormatTunnelDisplayName(tunnel)}.",
                    channelId);

                logger.LogInformation(
                    "Removed deleted Channel {ChannelId} from Tunnel #{TunnelId}.",
                    channelId, tunnel.Id);
            }
        }
    }

    private void UpdateCache(TunnelEntity tunnel)
    {
        lock (_cacheLock)
        {
            UncacheTunnelLocked(tunnel.Id);
            CacheTunnelLocked(CloneSnapshot(tunnel));
        }
    }

    private void UncacheTunnel(int tunnelId)
    {
        lock (_cacheLock)
        {
            UncacheTunnelLocked(tunnelId);
        }
    }

    private void CacheTunnelLocked(TunnelEntity tunnel)
    {
        _tunnelsById[tunnel.Id] = tunnel;
        foreach (var endpoint in tunnel.Endpoints)
            _channelToTunnelIds.AddOrUpdate(
                endpoint.ChannelId,
                [tunnel.Id],
                (_, existing) => existing.Contains(tunnel.Id) ? existing : existing.Add(tunnel.Id));
    }

    private void UncacheTunnelLocked(int tunnelId)
    {
        if (!_tunnelsById.TryRemove(tunnelId, out var existing)) return;

        foreach (var endpoint in existing.Endpoints)
        {
            if (!_channelToTunnelIds.TryGetValue(endpoint.ChannelId, out var ids)) continue;
            var updated = ids.Remove(tunnelId);
            if (updated.IsEmpty)
                _channelToTunnelIds.TryRemove(endpoint.ChannelId, out _);
            else
                _channelToTunnelIds[endpoint.ChannelId] = updated;
        }
    }

    private static TunnelEntity CloneSnapshot(TunnelEntity source) =>
        new()
        {
            Id = source.Id,
            Name = source.Name,
            IsEnabled = source.IsEnabled,
            SyncBotMessages = source.SyncBotMessages,
            CreatedByUserId = source.CreatedByUserId,
            CreatedAt = source.CreatedAt,
            Endpoints = source.Endpoints.Select(e => new TunnelEndpointEntity
            {
                Id = e.Id,
                TunnelId = e.TunnelId,
                GuildId = e.GuildId,
                ChannelId = e.ChannelId,
                ParentChannelId = e.ParentChannelId,
                Mode = e.Mode,
                IsEnabled = e.IsEnabled,
                DisabledReason = e.DisabledReason,
                AddedByUserId = e.AddedByUserId,
                JoinedAt = e.JoinedAt
            }).ToList()
        };

    private string ResolveChannelLabel(TunnelEndpointEntity endpoint)
    {
        var guildName = client.GetGuild(endpoint.GuildId)?.Name ?? $"Guild {endpoint.GuildId}";
        var channelName = (client.GetChannel(endpoint.ChannelId) as SocketGuildChannel)?.Name
                          ?? endpoint.ChannelId.ToString();
        return $"`#{channelName}` (**{guildName}**)";
    }

    private static string FormatTunnelDisplayName(TunnelEntity tunnel) =>
        string.IsNullOrWhiteSpace(tunnel.Name) ? $"Tunnel #{tunnel.Id}" : $"'{tunnel.Name}' (Tunnel #{tunnel.Id})";

    private static string FormatChannelMention(SocketGuildChannel channel) => $"<#{channel.Id}>";

    public static string FormatMode(TunnelEndpointMode mode) => mode switch
    {
        TunnelEndpointMode.TwoWay => "Two-Way",
        TunnelEndpointMode.SendOnly => "Send-Only",
        TunnelEndpointMode.ReceiveOnly => "Receive-Only",
        _ => mode.ToString()
    };

    private void CleanupExpiredInvites()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _pendingInvites)
            if (kvp.Value.ExpiresAt <= now)
                _pendingInvites.TryRemove(kvp.Key, out _);
    }

    private static string GeneratePairingCode()
    {
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        return new string(chars);
    }
}