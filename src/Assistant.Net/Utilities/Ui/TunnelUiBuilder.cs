using System.Text;
using Assistant.Net.Data.Entities;
using Assistant.Net.Services.Features.Tunnel;
using Discord;
using Discord.WebSocket;

namespace Assistant.Net.Utilities.Ui;

public static class TunnelUiBuilder
{
    public const string IdSelect = "tunnel:dash:select";
    public const string IdBack = "tunnel:dash:back";
    public const string IdEndpointSelect = "tunnel:dash:ep_select";
    public const string IdEndpointToggle = "tunnel:dash:ep_toggle";
    public const string IdEndpointMode = "tunnel:dash:ep_mode";
    public const string IdEndpointLeave = "tunnel:dash:ep_leave";
    public const string IdGenerateInvite = "tunnel:dash:invite";
    public const string IdRenameOpen = "tunnel:dash:rename";
    public const string IdRenameModal = "tunnel:modal:rename";
    public const string IdToggleEnabled = "tunnel:dash:toggle";
    public const string IdToggleBots = "tunnel:dash:bots";
    public const string IdDeleteAsk = "tunnel:dash:del_ask";
    public const string IdDeleteConfirm = "tunnel:dash:del_confirm";
    public const string IdDeleteCancel = "tunnel:dash:del_cancel";

    public static MessageComponent BuildPairingStarted(PendingTunnelInvite invite, SocketGuildChannel sourceChannel)
    {
        var title = invite.ExistingTunnelId.HasValue
            ? $"# Tunnel #{invite.ExistingTunnelId.Value} Invite"
            : "# Tunnel Pairing Started";

        var info = new StringBuilder();
        info.AppendLine($"**Pairing Code:** `{invite.Code}`");
        if (!string.IsNullOrWhiteSpace(invite.Name))
            info.AppendLine($"**Name:** {invite.Name}");
        info.AppendLine(
            $"**Source Channel:** {MentionUtils.MentionChannel(sourceChannel.Id)} (**{sourceChannel.Guild.Name}**)");
        if (!invite.ExistingTunnelId.HasValue)
        {
            info.AppendLine($"**Source Mode:** {TunnelConfigService.FormatMode(invite.SourceMode)}");
            info.AppendLine($"**Sync Bot Messages:** {(invite.SyncBotMessages ? "Enabled" : "Disabled")}");
        }

        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder(title))
            .WithTextDisplay(new TextDisplayBuilder(
                $"Run `/tunnel link code:{invite.Code}` in any destination channel or thread within **5 minutes**.@"))
            .WithSeparator()
            .WithTextDisplay(new TextDisplayBuilder(info.ToString().TrimEnd()));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildDashboard(
        List<TunnelEntity> tunnels,
        DiscordSocketClient client,
        ulong currentGuildId)
    {
        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder("# Channel Tunnels"))
            .WithTextDisplay(new TextDisplayBuilder("Channel synchronization settings."))
            .WithSeparator();

        if (tunnels.Count == 0)
        {
            container.WithTextDisplay(new TextDisplayBuilder(
                "No manageable tunnels found in this server.\n" +
                "Use `/tunnel open` in one channel and `/tunnel link` in another to create one."));
            return new ComponentBuilderV2().WithContainer(container).Build();
        }

        var options = new List<SelectMenuOptionBuilder>();

        foreach (var tunnel in tunnels.Take(25))
        {
            var title = FormatTunnelTitle(tunnel);
            var status = tunnel.IsEnabled ? "Active" : "Paused";
            var channelSummary = BuildEndpointSummary(tunnel, client, currentGuildId);

            container.WithTextDisplay(new TextDisplayBuilder(
                $"**{title}** [{status}] ({tunnel.Endpoints.Count} channels)\n" +
                $"- {channelSummary}\n" +
                $"- Bot Sync: `{(tunnel.SyncBotMessages ? "On" : "Off")}`"));

            options.Add(new SelectMenuOptionBuilder()
                .WithLabel(title.Truncate(100))
                .WithValue(tunnel.Id.ToString())
                .WithDescription($"{tunnel.Endpoints.Count} channels | {status}"));
        }

        container.WithSeparator();
        container.WithActionRow(new ActionRowBuilder()
            .WithSelectMenu(new SelectMenuBuilder()
                .WithCustomId(IdSelect)
                .WithPlaceholder("Select a tunnel to manage...")
                .WithOptions(options)));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildTunnelDetail(
        TunnelEntity tunnel,
        DiscordSocketClient client,
        ulong currentGuildId,
        List<TunnelEndpoint> localManageableEndpoints,
        ulong selectedChannelId,
        bool canCloseTunnel,
        bool confirmDelete = false,
        string? statusMessage = null)
    {
        var selectedEndpoint = localManageableEndpoints.FirstOrDefault(e => e.ChannelId == selectedChannelId)
                               ?? localManageableEndpoints.FirstOrDefault();

        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder($"# {FormatTunnelTitle(tunnel)}"));

        if (!string.IsNullOrWhiteSpace(statusMessage))
            container.WithTextDisplay(new TextDisplayBuilder($"*{statusMessage}*"));

        var originTagStatus = tunnel.Endpoints.Count > 2 ? "Active (>2 channels)" : "Off (2 channels)";
        container
            .WithSeparator()
            .WithTextDisplay(new TextDisplayBuilder(
                $"**Status:** {(tunnel.IsEnabled ? "Active" : "Paused")}\n" +
                $"**Sync Bot Messages:** {(tunnel.SyncBotMessages ? "Enabled" : "Disabled")}\n" +
                $"**Origin Tags:** {originTagStatus}\n" +
                $"**Created:** {tunnel.CreatedAt.GetRelativeTime()} by <@{tunnel.CreatedByUserId}>"))
            .WithSeparator();

        var endpointsSb = new StringBuilder();
        endpointsSb.AppendLine($"**Connected Channels ({tunnel.Endpoints.Count}):**");
        foreach (var ep in tunnel.Endpoints.OrderBy(e => e.JoinedAt))
        {
            var label = ResolveEndpointLabel(ep, client, currentGuildId);
            var mode = TunnelConfigService.FormatMode(ep.Mode);
            var state = ep.IsEnabled
                ? "Active"
                : string.IsNullOrWhiteSpace(ep.DisabledReason)
                    ? "Paused"
                    : $"Paused ({ep.DisabledReason})";
            var marker = selectedEndpoint?.ChannelId == ep.ChannelId ? " *(selected)*" : "";
            endpointsSb.AppendLine($"- {label} — {mode} | {state}{marker}");
        }

        container.WithTextDisplay(new TextDisplayBuilder(endpointsSb.ToString().TrimEnd()));
        container.WithSeparator();

        if (confirmDelete)
        {
            container.WithTextDisplay(new TextDisplayBuilder(
                "**Are you sure you want to close this tunnel?**"));
            container.WithActionRow(new ActionRowBuilder()
                .WithButton("Yes, Close Tunnel", $"{IdDeleteConfirm}:{tunnel.Id}", ButtonStyle.Danger)
                .WithButton("Cancel", $"{IdDeleteCancel}:{tunnel.Id}", ButtonStyle.Secondary));
            return new ComponentBuilderV2().WithContainer(container).Build();
        }

        if (localManageableEndpoints.Count > 1 && selectedEndpoint != null)
        {
            var epOptions = localManageableEndpoints.Take(25).Select(ep =>
            {
                var chName = ResolveShortChannelName(ep, client);
                return new SelectMenuOptionBuilder()
                    .WithLabel($"#{chName}".Truncate(100))
                    .WithValue(ep.ChannelId.ToString())
                    .WithDescription(
                        $"{TunnelConfigService.FormatMode(ep.Mode)} | {(ep.IsEnabled ? "Active" : "Paused")}")
                    .WithDefault(ep.ChannelId == selectedEndpoint.ChannelId);
            }).ToList();

            container.WithActionRow(new ActionRowBuilder()
                .WithSelectMenu(new SelectMenuBuilder()
                    .WithCustomId($"{IdEndpointSelect}:{tunnel.Id}")
                    .WithPlaceholder("Select a local channel to configure...")
                    .WithOptions(epOptions)));
        }

        if (selectedEndpoint != null)
        {
            var chName = ResolveShortChannelName(selectedEndpoint, client).Truncate(20);
            container.WithActionRow(new ActionRowBuilder()
                .WithButton(
                    selectedEndpoint.IsEnabled ? $"Pause #{chName}" : $"Resume #{chName}",
                    $"{IdEndpointToggle}:{tunnel.Id}:{selectedEndpoint.ChannelId}",
                    selectedEndpoint.IsEnabled ? ButtonStyle.Secondary : ButtonStyle.Success)
                .WithButton(
                    $"Mode: {TunnelConfigService.FormatMode(selectedEndpoint.Mode)}",
                    $"{IdEndpointMode}:{tunnel.Id}:{selectedEndpoint.ChannelId}")
                .WithButton(
                    "Leave Tunnel",
                    $"{IdEndpointLeave}:{tunnel.Id}:{selectedEndpoint.ChannelId}",
                    ButtonStyle.Danger));
        }

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Generate Invite", $"{IdGenerateInvite}:{tunnel.Id}")
            .WithButton("Rename", $"{IdRenameOpen}:{tunnel.Id}", ButtonStyle.Secondary)
            .WithButton(
                tunnel.IsEnabled ? "Pause Tunnel" : "Resume Tunnel",
                $"{IdToggleEnabled}:{tunnel.Id}",
                tunnel.IsEnabled ? ButtonStyle.Secondary : ButtonStyle.Success)
            .WithButton(
                tunnel.SyncBotMessages ? "Disable Bot Sync" : "Enable Bot Sync",
                $"{IdToggleBots}:{tunnel.Id}",
                ButtonStyle.Secondary));

        var navRow = new ActionRowBuilder()
            .WithButton("Back to List", IdBack, ButtonStyle.Secondary);

        if (canCloseTunnel)
            navRow.WithButton("Close Tunnel", $"{IdDeleteAsk}:{tunnel.Id}", ButtonStyle.Danger);

        container.WithActionRow(navRow);

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    private static string FormatTunnelTitle(TunnelEntity tunnel) =>
        string.IsNullOrWhiteSpace(tunnel.Name)
            ? $"Tunnel #{tunnel.Id}"
            : $"{tunnel.Name} (#{tunnel.Id})";

    private static string BuildEndpointSummary(TunnelEntity tunnel, DiscordSocketClient client, ulong currentGuildId)
    {
        var labels = tunnel.Endpoints
            .OrderBy(e => e.JoinedAt)
            .Take(4)
            .Select(e => ResolveEndpointLabel(e, client, currentGuildId))
            .ToList();

        var summary = string.Join(", ", labels);
        if (tunnel.Endpoints.Count > 4)
            summary += $" +{tunnel.Endpoints.Count - 4} more";

        return summary;
    }

    private static string ResolveEndpointLabel(TunnelEndpoint endpoint, DiscordSocketClient client,
        ulong currentGuildId)
    {
        var channelName = ResolveShortChannelName(endpoint, client);
        if (endpoint.GuildId == currentGuildId)
            return $"`#{channelName}`";

        var guildName = client.GetGuild(endpoint.GuildId)?.Name ?? $"Guild {endpoint.GuildId}";
        return $"`#{channelName}` (**{guildName}**)";
    }

    private static string ResolveShortChannelName(TunnelEndpoint endpoint, DiscordSocketClient client) =>
        (client.GetChannel(endpoint.ChannelId) as SocketGuildChannel)?.Name ?? endpoint.ChannelId.ToString();
}