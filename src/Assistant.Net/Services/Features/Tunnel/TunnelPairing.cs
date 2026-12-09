using System.Collections.Concurrent;
using System.Security.Cryptography;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

internal sealed class TunnelPairing(
    IUnitOfWorkFactory uowFactory,
    DiscordSocketClient client,
    ILogger<TunnelConfigService> logger,
    TunnelCache cache,
    Action<TunnelEntity, string, ulong?> publishNotice)
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly TimeSpan PairingTtl = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _linkLock = new(1, 1);

    private readonly ConcurrentDictionary<string, PendingTunnelInvite> _pendingInvites =
        new(StringComparer.OrdinalIgnoreCase);

    internal (bool Success, string Message, PendingTunnelInvite? Invite) CreateNewTunnelInvite(
        SocketGuildUser user,
        SocketGuildChannel channel,
        ulong? parentChannelId,
        string? name,
        TunnelEndpointMode mode,
        bool syncBotMessages)
    {
        CleanupExpiredInvites();

        var (isValid, permError) = TunnelChannelRules.ValidateChannelPermissions(user, channel);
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

    internal async Task<(bool Success, string Message, PendingTunnelInvite? Invite)> CreateExistingTunnelInviteAsync(
        int tunnelId,
        SocketGuildUser user,
        SocketGuildChannel sourceChannel)
    {
        CleanupExpiredInvites();

        TunnelEntity? tunnel;
        await using (var uow = await uowFactory.CreateAsync().ConfigureAwait(false))
        {
            tunnel = await uow.Tunnels.GetByIdAsync(tunnelId).ConfigureAwait(false);
        }

        if (tunnel == null)
            return (false, "Tunnel not found.", null);

        if (tunnel.Endpoints.Count >= TunnelConfigService.MaxEndpointsPerTunnel)
            return (false,
                $"This tunnel has reached the maximum limit of {TunnelConfigService.MaxEndpointsPerTunnel} channels.",
                null);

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

    internal async Task<(bool Success, string Message, TunnelEntity? Tunnel)> LinkTunnelAsync(
        string code,
        SocketGuildUser userB,
        SocketGuildChannel channelB,
        ulong? parentChannelBId,
        TunnelEndpointMode modeB)
    {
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

            var (validB, errorB) = TunnelChannelRules.ValidateChannelPermissions(userB, channelB);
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

                if (existingTunnel.Endpoints.Count >= TunnelConfigService.MaxEndpointsPerTunnel)
                    return (false,
                        $"This tunnel has reached the maximum limit of {TunnelConfigService.MaxEndpointsPerTunnel} channels.",
                        null);

                var newEndpoint = new TunnelEndpoint
                {
                    GuildId = channelB.Guild.Id,
                    ChannelId = channelB.Id,
                    ParentChannelId = parentChannelBId,
                    Mode = modeB,
                    IsEnabled = true,
                    AddedByUserId = userB.Id,
                    JoinedAt = DateTime.UtcNow
                };

                existingTunnel.Endpoints.Add(newEndpoint);
                await uow.SaveChangesAsync().ConfigureAwait(false);

                cache.Update(existingTunnel);

                logger.LogInformation(
                    "Added Channel {ChannelId} ({GuildName}) to Tunnel #{TunnelId} by User {UserId}",
                    channelB.Id, channelB.Guild.Name, existingTunnel.Id, userB.Id);

                publishNotice(
                    existingTunnel,
                    $"Tunnel notice: `#{channelB.Name}` (**{channelB.Guild.Name}**) joined {TunnelMessageFormatter.FormatTunnelDisplayName(existingTunnel)}.",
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

                var tunnel = new TunnelEntity
                {
                    Name = invite.Name,
                    IsEnabled = true,
                    SyncBotMessages = invite.SyncBotMessages,
                    CreatedByUserId = invite.CreatorUserId,
                    CreatedAt = DateTime.UtcNow,
                    Endpoints =
                    [
                        new TunnelEndpoint
                        {
                            GuildId = channelA.Guild.Id,
                            ChannelId = channelA.Id,
                            ParentChannelId = invite.SourceParentChannelId,
                            Mode = invite.SourceMode,
                            IsEnabled = true,
                            AddedByUserId = invite.CreatorUserId,
                            JoinedAt = DateTime.UtcNow
                        },
                        new TunnelEndpoint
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

                cache.Update(tunnel);

                logger.LogInformation(
                    "Linked Tunnel #{TunnelId}: {GuildA}/#{ChannelA} <-> {GuildB}/#{ChannelB} by User {UserId}",
                    tunnel.Id, channelA.Guild.Name, channelA.Name, channelB.Guild.Name, channelB.Name, userB.Id);

                publishNotice(
                    tunnel,
                    $"Tunnel notice: {TunnelMessageFormatter.FormatTunnelDisplayName(tunnel)} is now connected with `#{channelB.Name}` (**{channelB.Guild.Name}**).",
                    channelB.Id);

                return (true, "Tunnel connected.", tunnel);
            }
        }
        finally
        {
            _linkLock.Release();
        }
    }

    private static string FormatChannelMention(SocketGuildChannel channel) => $"<#{channel.Id}>";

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