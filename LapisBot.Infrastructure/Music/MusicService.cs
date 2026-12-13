namespace LapisBot.Infrastructure.Music;

using Discord;
using Discord.WebSocket;
using Domain.Music;
using Domain.Music.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

public sealed class MusicService : IMusicService, IAsyncDisposable
{
    private static readonly FieldInfo? GuildVoiceStatesField =
        typeof(SocketGuild).GetField("_voiceStates", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly DiscordSocketClient _discord;
    private readonly IYtDlpService _ytDlpService;
    private readonly MusicConfiguration _config;
    private readonly ILogger<MusicService> _logger;
    private readonly ConcurrentDictionary<ulong, GuildMusicSession> _sessions = new();
    private readonly ConcurrentDictionary<ulong, byte> _voiceUserIds = new();

    public MusicService(
        DiscordSocketClient discord,
        IYtDlpService ytDlpService,
        IOptions<MusicConfiguration> config,
        ILogger<MusicService> logger)
    {
        _discord = discord;
        _ytDlpService = ytDlpService;
        _config = config.Value;
        _logger = logger;

        DaveNativeCompat.ConfigureLogSink(_logger);
        _discord.UserVoiceStateUpdated += OnUserVoiceStateUpdatedAsync;
    }

    public async Task<MusicOperationResult> PlayAsync(
        ulong guildId,
        IVoiceChannel voiceChannel,
        IMessageChannel textChannel,
        string query,
        string requestedBy,
        ulong requestedById,
        CancellationToken cancellationToken = default)
    {
        if (_sessions.TryGetValue(guildId, out var existingSession)
            && existingSession.VoiceChannelId is ulong activeChannelId
            && activeChannelId != voiceChannel.Id)
        {
            return new MusicOperationResult
            {
                IsSuccess = false,
                Message = "You must be in the same voice channel as the bot."
            };
        }

        var resolveResult = await _ytDlpService
            .ResolveTracksAsync(query, requestedBy, requestedById, cancellationToken)
            .ConfigureAwait(false);

        if (!resolveResult.IsSuccess || resolveResult.Tracks.Count == 0)
        {
            return new MusicOperationResult
            {
                IsSuccess = false,
                Message = resolveResult.ErrorMessage ?? "No matching tracks were found."
            };
        }

        var session = _sessions.GetOrAdd(
            guildId,
            id => new GuildMusicSession(id, _ytDlpService, _config, _logger, RemoveSession));

        DaveNativeCompat.AddKnownUser(requestedById);
        SyncKnownVoiceUsers(guildId, voiceChannel);

        try
        {
            await session.EnsureConnectedAsync(voiceChannel, textChannel, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to join voice channel {ChannelId} in guild {GuildId}.", voiceChannel.Id, guildId);
            await session.DisposeAsync().ConfigureAwait(false);
            return new MusicOperationResult
            {
                IsSuccess = false,
                Message = $"Could not join your voice channel: {ex.Message}"
            };
        }

        session.CancelEmptyChannelDisconnect();
        var (enqueuedCount, startPosition, startedImmediately) = session.EnqueueAndStart(resolveResult.Tracks);

        if (enqueuedCount == 0)
        {
            return new MusicOperationResult
            {
                IsSuccess = false,
                Message = $"The queue is full (maximum {_config.MaxQueueSize} tracks)."
            };
        }

        var firstTrack = resolveResult.Tracks[0];
        var message = resolveResult.IsPlaylist
            ? $"Added **{enqueuedCount}** tracks from playlist **{resolveResult.PlaylistTitle ?? "YouTube Playlist"}**."
            : startedImmediately
                ? $"Now playing **{firstTrack.Title}**."
                : $"Added **{firstTrack.Title}** to the queue (#{startPosition}).";

        return new MusicOperationResult
        {
            IsSuccess = true,
            Message = message,
            Track = firstTrack,
            IsPlaylist = resolveResult.IsPlaylist,
            PlaylistTitle = resolveResult.PlaylistTitle,
            EnqueuedCount = enqueuedCount,
            QueuePosition = startPosition
        };
    }

    public Task<MusicOperationResult> PauseAsync(ulong guildId, ulong? userVoiceChannelId)
    {
        if (!TryValidateSessionAndChannel(guildId, userVoiceChannelId, out var session, out var error))
        {
            return Task.FromResult(error!);
        }

        return Task.FromResult(session!.Pause());
    }

    public Task<MusicOperationResult> ResumeAsync(ulong guildId, ulong? userVoiceChannelId)
    {
        if (!TryValidateSessionAndChannel(guildId, userVoiceChannelId, out var session, out var error))
        {
            return Task.FromResult(error!);
        }

        return Task.FromResult(session!.Resume());
    }

    public Task<MusicOperationResult> SkipAsync(ulong guildId, ulong? userVoiceChannelId)
    {
        if (!TryValidateSessionAndChannel(guildId, userVoiceChannelId, out var session, out var error))
        {
            return Task.FromResult(error!);
        }

        return Task.FromResult(session!.Skip());
    }

    public async Task<MusicOperationResult> StopAsync(ulong guildId, ulong? userVoiceChannelId)
    {
        if (!TryValidateSessionAndChannel(guildId, userVoiceChannelId, out var session, out var error))
        {
            return error!;
        }

        await session!.StopAndDisconnectAsync().ConfigureAwait(false);
        return new MusicOperationResult
        {
            IsSuccess = true,
            Message = "Stopped playback, cleared the queue, and left the voice channel."
        };
    }

    public MusicQueueSnapshot GetQueueSnapshot(ulong guildId)
    {
        if (_sessions.TryGetValue(guildId, out var session))
        {
            return session.GetSnapshot();
        }

        return new MusicQueueSnapshot
        {
            State = MusicPlayerState.Idle,
            UpcomingTracks = []
        };
    }

    private bool TryValidateSessionAndChannel(
        ulong guildId,
        ulong? userVoiceChannelId,
        out GuildMusicSession? session,
        out MusicOperationResult? error)
    {
        if (!_sessions.TryGetValue(guildId, out session))
        {
            error = new MusicOperationResult
            {
                IsSuccess = false,
                Message = "The bot is not currently connected to a voice channel."
            };
            return false;
        }

        var botChannelId = session.VoiceChannelId;
        if (botChannelId is not null && userVoiceChannelId != botChannelId)
        {
            error = new MusicOperationResult
            {
                IsSuccess = false,
                Message = "You must be in the same voice channel as the bot."
            };
            return false;
        }

        error = null;
        return true;
    }

    private Task OnUserVoiceStateUpdatedAsync(SocketUser user, SocketVoiceState before, SocketVoiceState after)
    {
        if (before.VoiceChannel is not null || after.VoiceChannel is not null)
        {
            DaveNativeCompat.AddKnownUser(user.Id);
        }

        var botId = _discord.CurrentUser?.Id;
        if (botId is null)
        {
            return Task.CompletedTask;
        }

        // Never removed on purpose: users who left can still be members of the MLS group.
        if (after.VoiceChannel is not null)
        {
            _voiceUserIds[user.Id] = 0;
        }

        var guildId = before.VoiceChannel?.Guild.Id ?? after.VoiceChannel?.Guild.Id;
        if (guildId is null || !_sessions.TryGetValue(guildId.Value, out var session))
        {
            return Task.CompletedTask;
        }

        // Bot itself was disconnected/kicked from the voice channel.
        if (user.Id == botId.Value && before.VoiceChannel is not null && after.VoiceChannel is null)
        {
            _logger.LogInformation("Bot was disconnected from voice in guild {GuildId}; cleaning up session.", guildId.Value);
            _ = Task.Run(async () => await session.DisposeAsync().ConfigureAwait(false));
            return Task.CompletedTask;
        }

        var activeChannelId = session.VoiceChannelId;
        if (activeChannelId is null)
        {
            return Task.CompletedTask;
        }

        // A user left the bot's active voice channel.
        if (before.VoiceChannel?.Id == activeChannelId.Value && after.VoiceChannel?.Id != activeChannelId.Value)
        {
            var cachedHumanCount = before.VoiceChannel.ConnectedUsers.Count(u => !u.IsBot);
            var rawChannelParticipantCount = CountChannelVoiceStates(before.VoiceChannel.Guild, activeChannelId.Value, botId.Value);
            if (cachedHumanCount == 0 && rawChannelParticipantCount == 0)
            {
                session.ScheduleEmptyChannelDisconnect();
            }
        }
        // A human joined the bot's active voice channel.
        else if (!user.IsBot && after.VoiceChannel?.Id == activeChannelId.Value)
        {
            session.CancelEmptyChannelDisconnect();
        }

        if (after.VoiceChannel is not null)
        {
            SyncKnownVoiceUsers(guildId.Value, after.VoiceChannel);
        }

        return Task.CompletedTask;
    }

    private void SyncKnownVoiceUsers(ulong? targetGuildId = null, IVoiceChannel? targetChannel = null)
    {
        HashSet<ulong> ids = [.._voiceUserIds.Keys];

        if (_discord.CurrentUser is not null)
        {
            ids.Add(_discord.CurrentUser.Id);
        }

        HashSet<ulong> guildIds = [.. _sessions.Keys];
        if (targetGuildId.HasValue)
        {
            guildIds.Add(targetGuildId.Value);
        }

        if (targetChannel is SocketVoiceChannel targetSocketChannel)
        {
            guildIds.Add(targetSocketChannel.Guild.Id);
            foreach (var user in targetSocketChannel.ConnectedUsers)
            {
                ids.Add(user.Id);
            }
        }

        foreach (var guildId in guildIds)
        {
            var guild = _discord.GetGuild(guildId);
            if (guild is null)
            {
                continue;
            }

            CollectGuildVoiceStateUserIds(guild, ids);

            foreach (var user in guild.Users)
            {
                if (user.VoiceChannel is not null)
                {
                    ids.Add(user.Id);
                }
            }
        }

        DaveNativeCompat.SyncKnownUsers(ids);
    }

    private static void CollectGuildVoiceStateUserIds(SocketGuild guild, HashSet<ulong> ids)
    {
        try
        {
            if (GuildVoiceStatesField?.GetValue(guild) is IDictionary voiceStates)
            {
                foreach (var key in voiceStates.Keys)
                {
                    if (key is ulong userId && userId != 0)
                    {
                        ids.Add(userId);
                    }
                }
            }
        }
        catch
        {
            // Ignore reflection differences across future Discord.Net versions.
        }
    }

    private static int CountChannelVoiceStates(SocketGuild guild, ulong voiceChannelId, ulong botUserId)
    {
        try
        {
            if (GuildVoiceStatesField?.GetValue(guild) is IDictionary voiceStates)
            {
                var count = 0;
                foreach (DictionaryEntry entry in voiceStates)
                {
                    if (entry.Key is ulong userId
                        && userId != botUserId
                        && entry.Value is SocketVoiceState state
                        && state.VoiceChannel?.Id == voiceChannelId)
                    {
                        count++;
                    }
                }

                return count;
            }
        }
        catch
        {
            // Fall back to cached ConnectedUsers count.
        }

        return 0;
    }

    private void RemoveSession(ulong guildId)
    {
        _sessions.TryRemove(guildId, out _);
    }

    public async ValueTask DisposeAsync()
    {
        _discord.UserVoiceStateUpdated -= OnUserVoiceStateUpdatedAsync;

        var sessions = _sessions.Values.ToArray();
        _sessions.Clear();

        foreach (var session in sessions)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
