namespace LapisBot.Domain.Music;

public sealed class MusicTrack
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Url { get; init; }
    public string Author { get; init; } = "YouTube";
    public TimeSpan? Duration { get; init; }
    public string? ThumbnailUrl { get; init; }
    public required string RequestedBy { get; init; }
    public required ulong RequestedById { get; init; }
}
