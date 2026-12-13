namespace LapisBot.Domain.Music;

public sealed class MusicQueueSnapshot
{
    public MusicPlayerState State { get; init; }
    public MusicTrack? CurrentTrack { get; init; }
    public TimeSpan CurrentPosition { get; init; }
    public IReadOnlyList<MusicTrack> UpcomingTracks { get; init; } = [];
    public ulong? VoiceChannelId { get; init; }
}
