namespace LapisBot.Domain.Music;

public sealed class MusicOperationResult
{
    public bool IsSuccess { get; init; }
    public required string Message { get; init; }
    public MusicTrack? Track { get; init; }
    public bool IsPlaylist { get; init; }
    public string? PlaylistTitle { get; init; }
    public int EnqueuedCount { get; init; }
    public int QueuePosition { get; init; }
}
