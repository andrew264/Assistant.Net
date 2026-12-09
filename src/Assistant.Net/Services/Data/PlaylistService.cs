using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Models.Music;
using Assistant.Net.Services.Music;
using Assistant.Net.Services.Music.Logic;
using Assistant.Net.Utilities;
using Discord;
using Lavalink4NET.Clients;
using Lavalink4NET.Players;
using Lavalink4NET.Tracks;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Data;

public record PlaylistOperationResult(bool Success, string Message, PlaylistEntity? Playlist = null);

public record PlaylistCreationResult(
    bool Success,
    string Message);

public class PlaylistService(
    IUnitOfWorkFactory uowFactory,
    MusicService musicService,
    ILogger<PlaylistService> logger)
{
    private const int MaxPlaylistsPerUser = 10;
    private const int MaxSongsPerPlaylist = 200;
    private readonly AsyncKeyedLock<(ulong GuildId, ulong OwnerId)> _playlistLocks = new();

    public async Task<PlaylistCreationResult> CreatePlaylistAsync(ulong userId, ulong guildId, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
            return new PlaylistCreationResult(false, "Playlist name must be between 1 and 100 characters.");

        using var playlistLock = await _playlistLocks.AcquireAsync((guildId, userId)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var userPlaylistCount = await uow.Playlists.GetCountAsync(userId, guildId).ConfigureAwait(false);

        if (userPlaylistCount >= MaxPlaylistsPerUser)
            return new PlaylistCreationResult(false,
                $"You have reached the maximum limit of {MaxPlaylistsPerUser} playlists.");

        if (await uow.Playlists.ExistsAsync(userId, guildId, name).ConfigureAwait(false))
            return new PlaylistCreationResult(false, "You already have a playlist with that name.");

        var newPlaylist = new PlaylistEntity
        {
            UserId = userId,
            GuildId = guildId,
            Name = name,
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            uow.Playlists.Add(newPlaylist);
            await uow.SaveChangesAsync().ConfigureAwait(false);
            logger.LogInformation("Created playlist '{PlaylistName}' for User {UserId} in Guild {GuildId}", name,
                userId, guildId);
            return new PlaylistCreationResult(true, $"Playlist '{name}' created successfully!");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error creating playlist '{PlaylistName}' for User {UserId}, Guild {GuildId}", name,
                userId, guildId);
            return new PlaylistCreationResult(false, "An error occurred while creating the playlist.");
        }
    }

    public async Task<PlaylistEntity?> GetPlaylistAsync(ulong userId, ulong guildId, string name)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Playlists.GetAsync(userId, guildId, name).ConfigureAwait(false);
    }

    public async Task<PlaylistEntity?> GetPlaylistAsync(ulong userId, ulong guildId, long playlistId)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Playlists.GetByIdAsync(userId, guildId, playlistId).ConfigureAwait(false);
    }

    public async Task<bool> DeletePlaylistAsync(ulong userId, ulong guildId, string name)
    {
        using var playlistLock = await _playlistLocks.AcquireAsync((guildId, userId)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var playlist = await uow.Playlists.GetAsync(userId, guildId, name, false).ConfigureAwait(false);

        if (playlist == null)
        {
            logger.LogWarning(
                "Attempted to delete non-existent playlist '{PlaylistName}' for User {UserId} in Guild {GuildId}", name,
                userId, guildId);
            return false;
        }

        uow.Playlists.Remove(playlist);
        await uow.SaveChangesAsync().ConfigureAwait(false);
        logger.LogInformation("Deleted playlist '{PlaylistName}' for User {UserId} in Guild {GuildId}", name, userId,
            guildId);
        return true;
    }

    internal async Task<(bool Success, string Message, string? PlayerError)> PlayPlaylistAsync(
        IGuild guild, IUser requester, IMessageChannel channel, string playlistName)
    {
        var playlist = await GetPlaylistAsync(requester.Id, guild.Id, playlistName).ConfigureAwait(false);
        if (playlist is null) return (false, "Playlist not found.", null);
        if (playlist.Items.Count == 0) return (false, "Playlist is empty.", null);

        var (player, status) = await musicService.GetPlayerForContextAsync(guild, requester, channel,
            PlayerChannelBehavior.Join, MemberVoiceStateBehavior.RequireSame).ConfigureAwait(false);
        if (player is null)
            return (false, "Could not connect to voice channel.",
                MusicModuleHelpers.GetPlayerRetrieveErrorMessage(status));

        var (addedCount, failedCount) = await musicService.QueuePlaylistAsync(player, playlist, requester.Id)
            .ConfigureAwait(false);
        if (addedCount == 0) return (false, "No songs could be loaded from the playlist.", null);

        var message = $"Playing **{addedCount}** song(s) from **'{playlistName}'**.";
        if (failedCount > 0)
            message += $"\n(Failed to load {failedCount} songs)";

        return (true, message, null);
    }

    internal async Task<(bool Success, string Message)> AddTracksFromQueryAsync(
        IGuild guild, IUser requester, IMessageChannel channel, string playlistName, string? query)
    {
        var (tracks, error) = await musicService.ResolvePlaylistTracksAsync(guild, requester, channel, query)
            .ConfigureAwait(false);
        if (error is not null) return (false, error);

        var result = await AddTracksToPlaylistAsync(requester.Id, guild.Id, playlistName, tracks).ConfigureAwait(false);
        return (result.Success, result.Message);
    }

    public async Task<PlaylistOperationResult> AddTracksToPlaylistAsync(ulong userId, ulong guildId,
        string playlistName, IReadOnlyCollection<LavalinkTrack> tracksToAdd)
    {
        using var playlistLock = await _playlistLocks.AcquireAsync((guildId, userId)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var playlist = await uow.Playlists.GetAsync(userId, guildId, playlistName, false).ConfigureAwait(false);

        if (playlist == null) return new PlaylistOperationResult(false, "Playlist not found.");

        var initialSongCount = playlist.Items.Count;
        var spaceAvailable = MaxSongsPerPlaylist - initialSongCount;

        if (spaceAvailable <= 0) return new PlaylistOperationResult(false, "Playlist is already full.");

        var actualTracksToAdd = tracksToAdd.Where(t => t.Uri is not null).Take(spaceAvailable).ToList();
        if (actualTracksToAdd.Count == 0)
            return new PlaylistOperationResult(false,
                "No songs provided or playlist capacity would be exceeded (even with one song).");

        var urisToFetch = actualTracksToAdd.Select(t => t.Uri!.ToString());
        var existingTracksByUri = await uow.Playlists.GetTracksByUrisAsync(urisToFetch).ConfigureAwait(false);

        var addedCount = 0;
        var currentPosition = initialSongCount;

        foreach (var trackModel in actualTracksToAdd)
        {
            var trackUri = trackModel.Uri!.ToString();

            if (!existingTracksByUri.TryGetValue(trackUri, out var track))
            {
                track = new TrackEntity
                {
                    Uri = trackUri,
                    Title = trackModel.Title,
                    Artist = trackModel.Author,
                    ThumbnailUrl = trackModel.ArtworkUri?.ToString(),
                    Duration = trackModel.Duration.TotalSeconds,
                    Source = trackModel.SourceName ?? "other"
                };
                uow.Playlists.AddTrack(track);
                existingTracksByUri[trackUri] = track;
            }

            var item = new PlaylistItemEntity
            {
                PlaylistId = playlist.Id,
                Track = track,
                Position = ++currentPosition
            };
            uow.Playlists.AddPlaylistItem(item);
            addedCount++;
        }

        try
        {
            await uow.SaveChangesAsync().ConfigureAwait(false);
            var message = $"Added {addedCount} song(s) to '{playlistName}'.";
            if (tracksToAdd.Count > addedCount)
                message += $" Could not add {tracksToAdd.Count - addedCount} song(s) due to playlist capacity.";

            logger.LogInformation(
                "Added {AddedCount} songs to playlist '{PlaylistName}' for User {UserId}, Guild {GuildId}.",
                addedCount, playlistName, userId, guildId);

            return new PlaylistOperationResult(true, message, playlist);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to add songs to playlist '{PlaylistName}' for User {UserId}, Guild {GuildId}.",
                playlistName, userId, guildId);
            return new PlaylistOperationResult(false, "Failed to add songs to the playlist.");
        }
    }

    public async Task<(bool Success, string Message, TrackEntity? RemovedTrack)> RemoveSongFromPlaylistAsync(
        ulong userId,
        ulong guildId, string playlistName, int oneBasedIndex)
    {
        if (oneBasedIndex <= 0) return (false, "Invalid song index. Position must be 1 or greater.", null);

        using var playlistLock = await _playlistLocks.AcquireAsync((guildId, userId)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var playlist = await uow.Playlists.GetAsync(userId, guildId, playlistName, false).ConfigureAwait(false);

        if (playlist == null) return (false, "Playlist not found.", null);

        var sortedItems = playlist.Items.OrderBy(i => i.Position).ToList();
        if (oneBasedIndex > sortedItems.Count) return (false, "Invalid song index; it's out of bounds.", null);

        var itemToRemove = sortedItems[oneBasedIndex - 1];
        var removedTrack = itemToRemove.Track;

        uow.Playlists.RemovePlaylistItem(itemToRemove);

        for (var i = oneBasedIndex; i < sortedItems.Count; i++) sortedItems[i].Position--;

        try
        {
            await uow.SaveChangesAsync().ConfigureAwait(false);
            logger.LogInformation(
                "Removed song '{SongTitle}' from playlist '{PlaylistName}' for User {UserId}, Guild {GuildId}",
                removedTrack.Title, playlistName, userId, guildId);
            return (true, $"Removed '{removedTrack.Title}' from playlist '{playlistName}'.", removedTrack);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to remove song from playlist '{PlaylistName}' (Index {Index}) for User {UserId}, Guild {GuildId}.",
                playlistName, oneBasedIndex, userId, guildId);
            return (false, "Failed to remove song from the playlist.", null);
        }
    }

    public async Task<List<PlaylistSummary>> GetUserPlaylistsAsync(ulong userId, ulong guildId)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Playlists.GetSummariesAsync(userId, guildId).ConfigureAwait(false);
    }

    public async Task<List<string>> SearchUserPlaylistNamesAsync(ulong userId, ulong guildId, string searchTerm,
        int limit = 25)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Playlists.SearchNamesAsync(userId, guildId, searchTerm, limit).ConfigureAwait(false);
    }

    public async Task<PlaylistOperationResult> RenamePlaylistAsync(ulong userId, ulong guildId, string oldName,
        string newName)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.Length > 100)
            return new PlaylistOperationResult(false, "New playlist name must be between 1 and 100 characters.");

        if (oldName.Equals(newName, StringComparison.OrdinalIgnoreCase))
            return new PlaylistOperationResult(false, "The new name is the same as the old name.");

        using var playlistLock = await _playlistLocks.AcquireAsync((guildId, userId)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        if (await uow.Playlists.ExistsAsync(userId, guildId, newName).ConfigureAwait(false))
            return new PlaylistOperationResult(false, $"You already have a playlist named '{newName}'.");

        var playlist = await uow.Playlists.GetAsync(userId, guildId, oldName, false).ConfigureAwait(false);

        if (playlist == null)
            return new PlaylistOperationResult(false, $"Could not find a playlist named '{oldName}'.");

        playlist.Name = newName;

        try
        {
            await uow.SaveChangesAsync().ConfigureAwait(false);
            logger.LogInformation(
                "Renamed playlist '{OldName}' to '{NewName}' for User {UserId}, Guild {GuildId}", oldName, newName,
                userId, guildId);
            return new PlaylistOperationResult(true, $"Renamed playlist '{oldName}' to '{newName}'.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to rename playlist '{OldName}' for User {UserId}, Guild {GuildId}", oldName,
                userId, guildId);
            return new PlaylistOperationResult(false, $"Failed to rename playlist '{oldName}'.");
        }
    }

    public async Task<PlaylistOperationResult> ShufflePlaylistAsync(ulong userId, ulong guildId, string playlistName)
    {
        using var playlistLock = await _playlistLocks.AcquireAsync((guildId, userId)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var playlist = await uow.Playlists.GetAsync(userId, guildId, playlistName, false).ConfigureAwait(false);

        if (playlist == null) return new PlaylistOperationResult(false, "Playlist not found.");
        if (playlist.Items.Count == 0)
            return new PlaylistOperationResult(false, "Playlist is empty, nothing to shuffle.");

        var items = playlist.Items.ToArray();
        Random.Shared.Shuffle(items);

        for (var i = 0; i < items.Length; i++) items[i].Position = i + 1;

        try
        {
            await uow.SaveChangesAsync().ConfigureAwait(false);
            logger.LogInformation("Shuffled playlist '{PlaylistName}' for User {UserId}, Guild {GuildId}",
                playlistName, userId, guildId);
            return new PlaylistOperationResult(true, $"Shuffled playlist '{playlistName}'.", playlist);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to shuffle playlist '{PlaylistName}' for User {UserId}, Guild {GuildId}",
                playlistName, userId, guildId);
            return new PlaylistOperationResult(false, "Failed to shuffle playlist.");
        }
    }

    public async Task<PlaylistOperationResult> SharePlaylistAsync(ulong senderId, ulong guildId, string playlistName,
        ulong recipientId)
    {
        // Opposite-direction shares take the two owner locks in the same order.
        using var firstOwnerLock = await _playlistLocks.AcquireAsync((guildId, Math.Min(senderId, recipientId)))
            .ConfigureAwait(false);
        using var secondOwnerLock = senderId == recipientId
            ? null
            : await _playlistLocks.AcquireAsync((guildId, Math.Max(senderId, recipientId))).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        var originalPlaylist = await uow.Playlists.GetAsync(senderId, guildId, playlistName).ConfigureAwait(false);

        if (originalPlaylist == null) return new PlaylistOperationResult(false, "Original playlist not found.");

        var recipientPlaylistCount = await uow.Playlists.GetCountAsync(recipientId, guildId).ConfigureAwait(false);

        if (recipientPlaylistCount >= MaxPlaylistsPerUser)
            return new PlaylistOperationResult(false,
                $"Recipient has reached the maximum limit of {MaxPlaylistsPerUser} playlists.");

        if (await uow.Playlists.ExistsAsync(recipientId, guildId, playlistName).ConfigureAwait(false))
            return new PlaylistOperationResult(false, $"Recipient already has a playlist named '{playlistName}'.");

        var sharedPlaylist = new PlaylistEntity
        {
            UserId = recipientId,
            GuildId = guildId,
            Name = originalPlaylist.Name,
            CreatedAt = DateTime.UtcNow,
            Items = originalPlaylist.Items.Select(item => new PlaylistItemEntity
            {
                TrackId = item.TrackId,
                Position = item.Position
            }).ToList()
        };

        try
        {
            uow.Playlists.Add(sharedPlaylist);
            await uow.SaveChangesAsync().ConfigureAwait(false);
            logger.LogInformation(
                "Shared playlist '{PlaylistName}' from User {SenderId} to User {RecipientId} in Guild {GuildId}",
                playlistName, senderId, recipientId, guildId);
            return new PlaylistOperationResult(true, $"Playlist '{playlistName}' shared with <@{recipientId}>.",
                sharedPlaylist);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error sharing playlist '{PlaylistName}' from {SenderId} to {RecipientId}",
                playlistName, senderId, recipientId);
            return new PlaylistOperationResult(false, "An error occurred while sharing the playlist.");
        }
    }
}