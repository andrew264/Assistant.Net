using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Discord;
using Discord.WebSocket;

namespace Assistant.Net.Utilities.Ui;

public static class TunnelUiBuilder
{
    public const string IdSelect = "tunnel:dash:select";
    public const string IdBack = "tunnel:dash:back";
    public const string IdToggleEnabled = "tunnel:dash:toggle";
    public const string IdCycleDirection = "tunnel:dash:dir";
    public const string IdSwapEndpoints = "tunnel:dash:swap";
    public const string IdToggleBots = "tunnel:dash:bots";
    public const string IdDeleteAsk = "tunnel:dash:del_ask";
    public const string IdDeleteConfirm = "tunnel:dash:del_confirm";
    public const string IdDeleteCancel = "tunnel:dash:del_cancel";

    public static MessageComponent BuildDashboard(
        List<TunnelEntity> tunnels,
        DiscordSocketClient client,
        ulong currentGuildId)
    {
        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder("# 🚇 Channel Tunnels"))
            .WithTextDisplay(new TextDisplayBuilder("Cross-server channel synchronization settings."))
            .WithSeparator();

        if (tunnels.Count == 0)
        {
            container.WithTextDisplay(new TextDisplayBuilder(
                "No tunnels configured in this server.\nUse `/tunnel open` in one channel and `/tunnel link` in another to create one."));
            return new ComponentBuilderV2().WithContainer(container).Build();
        }

        var options = new List<SelectMenuOptionBuilder>();

        foreach (var tunnel in tunnels.Take(25))
        {
            var (labelA, labelB) = ResolveChannelLabels(tunnel, client);
            var dirArrow = tunnel.Direction == TunnelDirection.TwoWay ? "↔️" : "➡️";
            var statusEmoji = tunnel.IsEnabled ? "🟢" : "⏸️";

            container.WithTextDisplay(new TextDisplayBuilder(
                $"{statusEmoji} **Tunnel `{tunnel.Id}`:** {labelA} {dirArrow} {labelB}\n" +
                $"└ Direction: `{FormatDirection(tunnel.Direction)}` • Bots: `{(tunnel.SyncBotMessages ? "On" : "Off")}`"));

            var remoteGuildId = tunnel.GuildAId == currentGuildId ? tunnel.GuildBId : tunnel.GuildAId;
            var remoteGuildName = client.GetGuild(remoteGuildId)?.Name ?? $"Guild {remoteGuildId}";

            options.Add(new SelectMenuOptionBuilder()
                .WithLabel($"Tunnel #{tunnel.Id} ↔ {remoteGuildName}".Truncate(100))
                .WithValue(tunnel.Id.ToString())
                .WithDescription($"{FormatDirection(tunnel.Direction)} • {(tunnel.IsEnabled ? "Active" : "Paused")}")
                .WithEmote(new Emoji("🚇")));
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
        bool confirmDelete = false,
        string? statusMessage = null)
    {
        var (labelA, labelB) = ResolveChannelLabels(tunnel, client);
        var dirArrow = tunnel.Direction == TunnelDirection.TwoWay ? "↔️" : "➡️";

        var container = new ContainerBuilder();
        if (confirmDelete)
            container.WithAccentColor(Color.Red);
        else
            container.WithAccentColor(tunnel.IsEnabled ? Color.Green : Color.Orange);

        container.WithTextDisplay(new TextDisplayBuilder($"# 🚇 Tunnel `{tunnel.Id}`"));
        container.WithTextDisplay(new TextDisplayBuilder($"{labelA} {dirArrow} {labelB}"));

        if (!string.IsNullOrWhiteSpace(statusMessage))
            container.WithTextDisplay(new TextDisplayBuilder($"*{statusMessage}*"));

        container.WithSeparator();
        container.WithTextDisplay(new TextDisplayBuilder(
            $"**Status:** {(tunnel.IsEnabled ? "🟢 Active" : "⏸️ Paused")}\n" +
            $"**Direction:** {FormatDirection(tunnel.Direction)}\n" +
            $"**Sync Bot Messages:** {(tunnel.SyncBotMessages ? "✅ Enabled" : "❌ Disabled")}\n" +
            $"**Created:** {tunnel.CreatedAt.GetRelativeTime()} by <@{tunnel.CreatedByUserId}>"));

        container.WithSeparator();

        if (confirmDelete)
        {
            container.WithTextDisplay(new TextDisplayBuilder(
                "⚠️ **Are you sure you want to close this tunnel?** Message history already relayed will remain, but syncing will stop permanently."));
            container.WithActionRow(new ActionRowBuilder()
                .WithButton("Yes, Close Tunnel", $"{IdDeleteConfirm}:{tunnel.Id}", ButtonStyle.Danger)
                .WithButton("Cancel", $"{IdDeleteCancel}:{tunnel.Id}", ButtonStyle.Secondary));
            return new ComponentBuilderV2().WithContainer(container).Build();
        }

        var row1 = new ActionRowBuilder()
            .WithButton(
                tunnel.IsEnabled ? "Pause" : "Resume",
                $"{IdToggleEnabled}:{tunnel.Id}",
                tunnel.IsEnabled ? ButtonStyle.Secondary : ButtonStyle.Success,
                new Emoji(tunnel.IsEnabled ? "⏸️" : "▶️"))
            .WithButton(
                tunnel.Direction == TunnelDirection.TwoWay ? "Set One-Way" : "Set Two-Way",
                $"{IdCycleDirection}:{tunnel.Id}",
                ButtonStyle.Primary,
                new Emoji(tunnel.Direction == TunnelDirection.TwoWay ? "➡️" : "🔄"));

        if (tunnel.Direction == TunnelDirection.OneWay)
            row1.WithButton("Swap Source/Dest", $"{IdSwapEndpoints}:{tunnel.Id}", ButtonStyle.Secondary,
                new Emoji("🔁"));

        row1.WithButton(
            tunnel.SyncBotMessages ? "Disable Bot Sync" : "Enable Bot Sync",
            $"{IdToggleBots}:{tunnel.Id}",
            ButtonStyle.Secondary,
            new Emoji("🤖"));

        container.WithActionRow(row1);

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Back to List", IdBack, ButtonStyle.Secondary, new Emoji("◀️"))
            .WithButton("Close Tunnel", $"{IdDeleteAsk}:{tunnel.Id}", ButtonStyle.Danger, new Emoji("🗑️")));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    private static (string LabelA, string LabelB) ResolveChannelLabels(TunnelEntity tunnel, DiscordSocketClient client)
    {
        var guildAName = client.GetGuild(tunnel.GuildAId)?.Name ?? $"Guild {tunnel.GuildAId}";
        var guildBName = client.GetGuild(tunnel.GuildBId)?.Name ?? $"Guild {tunnel.GuildBId}";

        var channelAName = (client.GetChannel(tunnel.ChannelAId) as ITextChannel)?.Name ?? tunnel.ChannelAId.ToString();
        var channelBName = (client.GetChannel(tunnel.ChannelBId) as ITextChannel)?.Name ?? tunnel.ChannelBId.ToString();

        return ($"`#{channelAName}` (**{guildAName}**)", $"`#{channelBName}` (**{guildBName}**)");
    }

    private static string FormatDirection(TunnelDirection direction) => direction switch
    {
        TunnelDirection.OneWay => "One-Way (A → B)",
        TunnelDirection.TwoWay => "Two-Way (A ↔ B)",
        _ => direction.ToString()
    };
}