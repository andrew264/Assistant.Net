using Lavalink4NET.Rest.Entities.Tracks;
using Lavalink4NET.Tracks;

namespace Assistant.Net.Models.Music;

public closed record class TrackLoadResultInfo(string OriginalQuery)
{
    public static TrackLoadResultInfo FromSuccess(LavalinkTrack track, string query) => new TrackLoaded(track, query);

    public static TrackLoadResultInfo FromPlaylist(IReadOnlyList<LavalinkTrack> tracks,
        PlaylistInformation playlistInfo, string query) => new PlaylistLoaded(tracks, playlistInfo, query);

    public static TrackLoadResultInfo FromSearchResults(IReadOnlyList<LavalinkTrack> tracks, string query) =>
        new SearchResultsLoaded(tracks, query);

    public static TrackLoadResultInfo FromError(string errorMessage, string query) =>
        new LoadFailedResult(errorMessage, query);

    public static TrackLoadResultInfo FromNoMatches(string query) => new NoMatchesResult(query);
}

public sealed record TrackLoaded(LavalinkTrack Track, string OriginalQuery) : TrackLoadResultInfo(OriginalQuery);

public sealed record PlaylistLoaded(
    IReadOnlyList<LavalinkTrack> Tracks,
    PlaylistInformation Playlist,
    string OriginalQuery) : TrackLoadResultInfo(OriginalQuery);

public sealed record SearchResultsLoaded(IReadOnlyList<LavalinkTrack> Tracks, string OriginalQuery) :
    TrackLoadResultInfo(OriginalQuery);

public sealed record NoMatchesResult(string OriginalQuery) : TrackLoadResultInfo(OriginalQuery);

public sealed record LoadFailedResult(string ErrorMessage, string OriginalQuery) :
    TrackLoadResultInfo(OriginalQuery);