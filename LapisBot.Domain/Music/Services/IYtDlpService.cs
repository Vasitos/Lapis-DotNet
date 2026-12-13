namespace LapisBot.Domain.Music.Services;

public interface IYtDlpService
{
    Task<TrackResolveResult> ResolveTracksAsync(
        string queryOrUrl,
        string requestedBy,
        ulong requestedById,
        CancellationToken cancellationToken = default);

    IPcmAudioStream CreatePcmAudioStream(string trackUrl);
}
