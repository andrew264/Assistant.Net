using System.Collections.Concurrent;
using System.Security.Cryptography;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public sealed record PendingTunnelSession(
    string Code,
    ulong ChannelAId,
    ulong GuildAId,
    ulong CreatorUserId,
    TunnelDirection Direction,
    bool SyncBotMessages,
    DateTimeOffset ExpiresAt);

public class TunnelConfigService(
    IUnitOfWorkFactory uowFactory,
    DiscordSocketClient client,
    ILogger<TunnelConfigService> logger)
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly TimeSpan PairingTtl = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _linkLock = new(1, 1);

    private readonly ConcurrentDictionary<string, PendingTunnelSession> _pendingSessions =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<ulong, TunnelEntity> _tunnelsByChannel = new();
    private volatile bool _isLoaded;

    public event Action<int>? TunnelClosed;

    public async Task EnsureLoadedAsync()
    {
        if (_isLoaded) return;

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isLoaded) return;

            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            var tunnels = await uow.Tunnels.GetAllAsync().ConfigureAwait(false);

            _tunnelsByChannel.Clear();
            foreach (var tunnel in tunnels)
            {
                _tunnelsByChannel[tunnel.ChannelAId] = tunnel;
                _tunnelsByChannel[tunnel.ChannelBId] = tunnel;
            }

            _isLoaded = true;
            logger.LogInformation("TunnelConfigService loaded {Count} active tunnel(s).", tunnels.Count);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public bool TryGetTunnelForChannel(ulong channelId, out TunnelEntity? tunnel) =>
        _tunnelsByChannel.TryGetValue(channelId, out tunnel);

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

    public static (bool IsValid, string? ErrorMessage) ValidateChannelPermissions(
        IGuildUser user,
        SocketTextChannel channel)
    {
        var userPerms = user.GetPermissions(channel);
        List<string> missingUserPerms = [];

        if (!userPerms.ViewChannel) missingUserPerms.Add("View Channel");
        if (!userPerms.ManageMessages) missingUserPerms.Add("Manage Messages");
        if (!userPerms.ManageWebhooks) missingUserPerms.Add("Manage Webhooks");

        if (missingUserPerms.Count > 0)
            return (false,
                $"You lack the required permissions in {channel.Mention} (**{channel.Guild.Name}**): {string.Join(", ", missingUserPerms)}.");

        var botUser = channel.Guild.CurrentUser;
        if (botUser == null)
            return (false, $"Could not resolve bot permissions in **{channel.Guild.Name}**.");

        var botPerms = botUser.GetPermissions(channel);
        List<string> missingBotPerms = [];

        if (!botPerms.ViewChannel) missingBotPerms.Add("View Channel");
        if (!botPerms.SendMessages) missingBotPerms.Add("Send Messages");
        if (!botPerms.ManageWebhooks) missingBotPerms.Add("Manage Webhooks");
        if (!botPerms.EmbedLinks) missingBotPerms.Add("Embed Links");
        if (!botPerms.AttachFiles) missingBotPerms.Add("Attach Files");

        if (missingBotPerms.Count > 0)
            return (false,
                $"I lack the required permissions in {channel.Mention} (**{channel.Guild.Name}**): {string.Join(", ", missingBotPerms)}.");

        return (true, null);
    }

    public async Task<(bool Success, string Message, PendingTunnelSession? Session)> CreatePendingSessionAsync(
        SocketGuildUser user,
        SocketTextChannel channel,
        TunnelDirection direction,
        bool syncBotMessages)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        CleanupExpiredSessions();

        var (isValid, permError) = ValidateChannelPermissions(user, channel);
        if (!isValid) return (false, permError!, null);

        if (_tunnelsByChannel.ContainsKey(channel.Id))
            return (false, $"{channel.Mention} is already connected to a tunnel.", null);

        foreach (var existing in _pendingSessions.Values
                     .Where(s => s.ChannelAId == channel.Id && s.CreatorUserId == user.Id)
                     .ToList())
            _pendingSessions.TryRemove(existing.Code, out _);

        var code = GeneratePairingCode();
        var session = new PendingTunnelSession(
            code,
            channel.Id,
            channel.Guild.Id,
            user.Id,
            direction,
            syncBotMessages,
            DateTimeOffset.UtcNow.Add(PairingTtl));

        if (!_pendingSessions.TryAdd(code, session))
            return (false, "Failed to generate a pairing code. Please try again.", null);

        logger.LogInformation(
            "Created pending tunnel session {Code} by User {UserId} for Channel {ChannelId} ({GuildId})",
            code, user.Id, channel.Id, channel.Guild.Id);

        return (true, code, session);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> LinkTunnelAsync(
        string code,
        SocketGuildUser userB,
        SocketTextChannel channelB)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);

        await _linkLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CleanupExpiredSessions();

            var normalizedCode = code.Trim().ToUpperInvariant();
            if (!_pendingSessions.TryGetValue(normalizedCode, out var session))
                return (false, "Invalid or expired pairing code. Run `/tunnel open` in the source channel first.",
                    null);

            if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                _pendingSessions.TryRemove(normalizedCode, out _);
                return (false, "That pairing code has expired. Please run `/tunnel open` again.", null);
            }

            if (session.CreatorUserId != userB.Id)
                return (false, "Only the user who ran `/tunnel open` can complete linking this tunnel.", null);

            if (session.ChannelAId == channelB.Id)
                return (false, "You cannot link a channel to itself.", null);

            if (session.GuildAId == channelB.Guild.Id)
                return (false, "Both channels are in the same server. Please select a channel in another server.",
                    null);

            if (client.GetChannel(session.ChannelAId) is not SocketTextChannel channelA)
            {
                _pendingSessions.TryRemove(normalizedCode, out _);
                return (false, "The source channel is no longer accessible.", null);
            }

            var userA = channelA.Guild.GetUser(userB.Id) as IGuildUser
                        ?? await client.Rest.GetGuildUserAsync(channelA.Guild.Id, userB.Id).ConfigureAwait(false);
            if (userA == null)
                return (false, $"You are no longer accessible in **{channelA.Guild.Name}**.", null);

            var (validA, errorA) = ValidateChannelPermissions(userA, channelA);
            if (!validA) return (false, errorA!, null);

            var (validB, errorB) = ValidateChannelPermissions(userB, channelB);
            if (!validB) return (false, errorB!, null);

            if (_tunnelsByChannel.ContainsKey(channelA.Id))
                return (false, $"{channelA.Mention} is already connected to a tunnel.", null);

            if (_tunnelsByChannel.ContainsKey(channelB.Id))
                return (false, $"{channelB.Mention} is already connected to a tunnel.", null);

            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

            if (await uow.Tunnels.ExistsForAnyChannelAsync(channelA.Id, channelB.Id).ConfigureAwait(false))
                return (false, "One of these channels is already connected to a tunnel.", null);

            await uow.Guilds.EnsureExistsAsync(channelA.Guild.Id).ConfigureAwait(false);
            await uow.Guilds.EnsureExistsAsync(channelB.Guild.Id).ConfigureAwait(false);
            await uow.Users.EnsureExistsAsync(userB.Id).ConfigureAwait(false);

            var tunnel = new TunnelEntity
            {
                ChannelAId = channelA.Id,
                GuildAId = channelA.Guild.Id,
                ChannelBId = channelB.Id,
                GuildBId = channelB.Guild.Id,
                Direction = session.Direction,
                IsEnabled = true,
                SyncBotMessages = session.SyncBotMessages,
                CreatedByUserId = userB.Id,
                CreatedAt = DateTime.UtcNow
            };

            uow.Tunnels.Add(tunnel);
            await uow.SaveChangesAsync().ConfigureAwait(false);

            _pendingSessions.TryRemove(normalizedCode, out _);
            _tunnelsByChannel[tunnel.ChannelAId] = tunnel;
            _tunnelsByChannel[tunnel.ChannelBId] = tunnel;

            logger.LogInformation(
                "Linked Tunnel #{TunnelId}: {GuildA}/#{ChannelA} ({Dir}) {GuildB}/#{ChannelB} by User {UserId}",
                tunnel.Id, channelA.Guild.Name, channelA.Name, tunnel.Direction, channelB.Guild.Name, channelB.Name,
                userB.Id);

            return (true, "Tunnel linked successfully!", tunnel);
        }
        finally
        {
            _linkLock.Release();
        }
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> ToggleEnabledAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.IsEnabled = !tunnel.IsEnabled;
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _tunnelsByChannel[tunnel.ChannelAId] = tunnel;
        _tunnelsByChannel[tunnel.ChannelBId] = tunnel;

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

        _tunnelsByChannel[tunnel.ChannelAId] = tunnel;
        _tunnelsByChannel[tunnel.ChannelBId] = tunnel;

        return (true, $"Bot message sync {(tunnel.SyncBotMessages ? "enabled" : "disabled")}.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> CycleDirectionAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        tunnel.Direction = tunnel.Direction == TunnelDirection.TwoWay
            ? TunnelDirection.OneWay
            : TunnelDirection.TwoWay;

        await uow.SaveChangesAsync().ConfigureAwait(false);

        _tunnelsByChannel[tunnel.ChannelAId] = tunnel;
        _tunnelsByChannel[tunnel.ChannelBId] = tunnel;

        return (true, $"Direction set to {tunnel.Direction}.", tunnel);
    }

    public async Task<(bool Success, string Message, TunnelEntity? Tunnel)> SwapEndpointsAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return (false, "Tunnel not found.", null);

        (tunnel.ChannelAId, tunnel.ChannelBId) = (tunnel.ChannelBId, tunnel.ChannelAId);
        (tunnel.GuildAId, tunnel.GuildBId) = (tunnel.GuildBId, tunnel.GuildAId);

        await uow.SaveChangesAsync().ConfigureAwait(false);

        _tunnelsByChannel[tunnel.ChannelAId] = tunnel;
        _tunnelsByChannel[tunnel.ChannelBId] = tunnel;

        return (true, "Tunnel source and destination swapped.", tunnel);
    }

    public async Task<bool> DeleteTunnelAsync(int tunnelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByIdAsync(tunnelId, false).ConfigureAwait(false);
        if (tunnel == null) return false;

        uow.Tunnels.Remove(tunnel);
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _tunnelsByChannel.TryRemove(tunnel.ChannelAId, out _);
        _tunnelsByChannel.TryRemove(tunnel.ChannelBId, out _);
        TunnelClosed?.Invoke(tunnel.Id);

        logger.LogInformation("Closed Tunnel #{TunnelId} ({ChannelAId} <-> {ChannelBId}).",
            tunnel.Id, tunnel.ChannelAId, tunnel.ChannelBId);

        return true;
    }

    public async Task RemoveByChannelIdAsync(ulong channelId)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var tunnel = await uow.Tunnels.GetByChannelIdAsync(channelId, false).ConfigureAwait(false);
        if (tunnel == null) return;

        uow.Tunnels.Remove(tunnel);
        await uow.SaveChangesAsync().ConfigureAwait(false);

        _tunnelsByChannel.TryRemove(tunnel.ChannelAId, out _);
        _tunnelsByChannel.TryRemove(tunnel.ChannelBId, out _);
        TunnelClosed?.Invoke(tunnel.Id);

        logger.LogInformation("Removed Tunnel #{TunnelId} because Channel {ChannelId} was destroyed.",
            tunnel.Id, channelId);
    }

    private void CleanupExpiredSessions()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _pendingSessions)
            if (kvp.Value.ExpiresAt <= now)
                _pendingSessions.TryRemove(kvp.Key, out _);
    }

    private static string GeneratePairingCode()
    {
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        return new string(chars);
    }
}