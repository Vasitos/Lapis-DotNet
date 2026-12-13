namespace LapisBot.Domain.Music;

public sealed class TrackResolveResult
{
    public bool IsSuccess { get; init; }
    public bool IsPlaylist { get; init; }
    public string? PlaylistTitle { get; init; }
    public IReadOnlyList<MusicTrack> Tracks { get; init; } = [];
    public string? ErrorMessage { get; init; }

    public static TrackResolveResult Success(
        IReadOnlyList<MusicTrack> tracks,
        bool isPlaylist = false,
        string? playlistTitle = null)
    {
        return new TrackResolveResult
        {
            IsSuccess = true,
            IsPlaylist = isPlaylist,
            PlaylistTitle = playlistTitle,
            Tracks = tracks
        };
    }

    public static TrackResolveResult Failure(string errorMessage)
    {
        return new TrackResolveResult
        {
            IsSuccess = false,
            ErrorMessage = errorMessage
        };
    }
}
