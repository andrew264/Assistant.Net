namespace Assistant.Net.Models.Music;

public sealed record PlaylistSummary(long Id, string Name, DateTime CreatedAt, int SongCount);