using System.Text;
using System.Text.RegularExpressions;
using Assistant.Net.Data.Entities;
using Assistant.Net.Utilities;
using Discord;
using Discord.WebSocket;

namespace Assistant.Net.Services.Features.Tunnel;

internal static partial class TunnelMessageFormatter
{
    internal static string FormatTunnelDisplayName(TunnelEntity tunnel) =>
        string.IsNullOrWhiteSpace(tunnel.Name) ? $"Tunnel #{tunnel.Id}" : $"'{tunnel.Name}' (Tunnel #{tunnel.Id})";

    internal static string? FormatReplyHeader(TunnelReplyContext? context, ulong targetChannelId)
    {
        if (context == null) return null;

        if (context.GroupByChannel.TryGetValue(targetChannelId, out var targetRef))
        {
            var jumpUrl =
                $"https://discord.com/channels/{targetRef.GuildId}/{targetRef.ChannelId}/{targetRef.MessageId}";
            return context.Snippet != null
                ? $"> Replying to [**{context.AuthorName}**]({jumpUrl}): {context.Snippet}"
                : $"> Replying to [**{context.AuthorName}**]({jumpUrl})";
        }

        return context.Snippet != null
            ? $"> Replying to **{context.AuthorName}**: {context.Snippet}"
            : $"> Replying to **{context.AuthorName}**";
    }

    internal static string? BuildFinalContent(
        string? replyHeader,
        string? rawContent,
        IReadOnlyCollection<IAttachment> linkAttachments,
        IReadOnlyCollection<IStickerItem> stickers)
    {
        var header = string.IsNullOrWhiteSpace(replyHeader) ? "" : $"{replyHeader}\n";

        var footerSb = new StringBuilder();
        foreach (var att in linkAttachments)
            footerSb.AppendLine($"Attachment: [{att.Filename}](<{att.Url}>) ({att.Size.ToHumanSize()})");

        foreach (var sticker in stickers)
            footerSb.AppendLine(sticker.Format != StickerFormatType.Lottie
                ? CDN.GetStickerUrl(sticker.Id, sticker.Format)
                : $"Sticker: **{sticker.Name}**");

        var footerText = footerSb.ToString().TrimEnd();
        var hasBody = !string.IsNullOrWhiteSpace(rawContent);
        var footer = footerText.Length > 0
            ? header.Length > 0 || hasBody ? $"\n{footerText}" : footerText
            : "";

        var maxBodyLength = Math.Max(0, DiscordConfig.MaxMessageSize - header.Length - footer.Length);
        var body = string.IsNullOrWhiteSpace(rawContent) || maxBodyLength == 0
            ? ""
            : maxBodyLength <= 3
                ? rawContent[..Math.Min(rawContent.Length, maxBodyLength)]
                : rawContent.Truncate(maxBodyLength);

        var combined = $"{header}{body}{footer}".Trim();
        return string.IsNullOrEmpty(combined)
            ? null
            : combined.Length <= DiscordConfig.MaxMessageSize
                ? combined
                : combined.Truncate(DiscordConfig.MaxMessageSize);
    }

    internal static Embed[] ExtractRichEmbeds(IReadOnlyCollection<IEmbed> embeds)
    {
        if (embeds.Count == 0) return [];

        List<Embed> result = [];
        var totalLength = 0;

        foreach (var embed in embeds)
        {
            if (embed.Type != EmbedType.Rich) continue;
            if (result.Count >= 10) break;

            var built = embed.ToEmbedBuilder().Build();
            if (totalLength + built.Length > 6000) break;

            result.Add(built);
            totalLength += built.Length;
        }

        return [.. result];
    }

    internal static string BuildWebhookUsername(
        IUser author,
        SocketGuildChannel sourceChannel,
        ulong targetGuildId,
        bool showOriginTag,
        int sourceGuildEndpointCount)
    {
        var baseName = (author as SocketGuildUser)?.DisplayName ?? author.GlobalName ?? author.Username;
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "User";

        string combined;
        if (showOriginTag)
        {
            var tag = sourceChannel.Guild.Id == targetGuildId
                ? $" (#{sourceChannel.Name})"
                : sourceGuildEndpointCount > 1
                    ? $" (#{sourceChannel.Name} | {sourceChannel.Guild.Name})"
                    : $" [{sourceChannel.Guild.Name}]";

            if (tag.Length > 40)
                tag = tag[..39] + (tag.EndsWith(']') ? "]" : ")");

            var maxBaseLen = Math.Max(1, 80 - tag.Length);
            combined = $"{baseName.Truncate(maxBaseLen, "")}{tag}";
        }
        else
        {
            combined = baseName;
        }

        // Discord rejects webhook usernames containing "discord" or "clyde"
        combined = ForbiddenWebhookNameRegex().Replace(combined, static m => $"{m.Value[0]}\u200B{m.Value[1..]}");
        combined = combined.Trim();

        if (combined.Length == 0) return "User";
        return combined.Truncate(80, "");
    }

    [GeneratedRegex("(discord|clyde)", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenWebhookNameRegex();
}

internal sealed record TunnelReplyContext(
    string AuthorName,
    string? Snippet,
    Dictionary<ulong, TunnelMessageMappingEntity> GroupByChannel);