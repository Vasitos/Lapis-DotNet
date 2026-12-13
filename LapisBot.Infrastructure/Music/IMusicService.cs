namespace LapisBot.Infrastructure.Music;

using Discord;
using Domain.Music;

public interface IMusicService
{
    Task<MusicOperationResult> PlayAsync(
        ulong guildId,
        IVoiceChannel voiceChannel,
        IMessageChannel textChannel,
        string query,
        string requestedBy,
        ulong requestedById,
        CancellationToken cancellationToken = default);

    Task<MusicOperationResult> PauseAsync(ulong guildId, ulong? userVoiceChannelId);
    Task<MusicOperationResult> ResumeAsync(ulong guildId, ulong? userVoiceChannelId);
    Task<MusicOperationResult> SkipAsync(ulong guildId, ulong? userVoiceChannelId);
    Task<MusicOperationResult> StopAsync(ulong guildId, ulong? userVoiceChannelId);
    MusicQueueSnapshot GetQueueSnapshot(ulong guildId);
}
