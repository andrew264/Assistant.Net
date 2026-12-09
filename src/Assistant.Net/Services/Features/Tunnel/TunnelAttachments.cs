using Discord;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

internal sealed class TunnelAttachments(IHttpClientFactory httpClientFactory, ILogger<TunnelService> logger)
{
    internal async Task<(List<DownloadedAttachment> Downloaded, List<IAttachment> FailedOrOversized)>
        DownloadCandidateAttachmentsAsync(IReadOnlyCollection<IAttachment> attachments, ulong maxUploadLimit)
    {
        List<DownloadedAttachment> downloaded = [];
        List<IAttachment> fallbackLinks = [];

        if (attachments.Count == 0) return (downloaded, fallbackLinks);

        using var httpClient = httpClientFactory.CreateClient("AttachmentDownloader");

        foreach (var att in attachments)
        {
            if ((ulong)att.Size > maxUploadLimit)
            {
                fallbackLinks.Add(att);
                continue;
            }

            try
            {
                var bytes = await httpClient.GetByteArrayAsync(att.Url).ConfigureAwait(false);
                downloaded.Add(new DownloadedAttachment(att, att.Filename, att.Description, att.IsSpoiler(), bytes,
                    (ulong)bytes.Length));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to download attachment {Filename} ({Url}); falling back to URL.",
                    att.Filename, att.Url);
                fallbackLinks.Add(att);
            }
        }

        return (downloaded, fallbackLinks);
    }

    internal static (List<DownloadedAttachment> Uploadable, List<IAttachment> Oversized) SplitDownloadedByLimit(
        List<DownloadedAttachment> downloaded,
        List<IAttachment> alreadyOversized,
        ulong maxUploadLimit)
    {
        List<DownloadedAttachment> uploadable = [];
        List<IAttachment> oversized = [.. alreadyOversized];
        ulong runningBytes = 0;

        foreach (var item in downloaded)
            if (item.Size <= maxUploadLimit && runningBytes + item.Size <= maxUploadLimit)
            {
                uploadable.Add(item);
                runningBytes += item.Size;
            }
            else
            {
                oversized.Add(item.Source);
            }

        return (uploadable, oversized);
    }

    internal static (List<IAttachment> Uploadable, List<IAttachment> Oversized) SplitAttachmentsByLimit(
        IReadOnlyCollection<IAttachment> attachments,
        ulong maxUploadLimit)
    {
        List<IAttachment> uploadable = [];
        List<IAttachment> oversized = [];
        ulong runningBytes = 0;

        foreach (var att in attachments)
        {
            var size = (ulong)att.Size;
            if (size <= maxUploadLimit && runningBytes + size <= maxUploadLimit)
            {
                uploadable.Add(att);
                runningBytes += size;
            }
            else
            {
                oversized.Add(att);
            }
        }

        return (uploadable, oversized);
    }

    internal sealed record DownloadedAttachment(
        IAttachment Source,
        string Filename,
        string? Description,
        bool IsSpoiler,
        byte[] Data,
        ulong Size);
}