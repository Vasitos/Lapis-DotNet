namespace LapisBot.Infrastructure.Music;

using Discord;
using Discord.Audio;
using Domain.Music;
using Domain.Music.Services;
using Microsoft.Extensions.Logging;

internal sealed class GuildMusicSession : IAsyncDisposable
{
    private const int BytesPerSecond = 48000 * 2 * 2;
    private const int FrameBufferSize = 3840;
    private static readonly TimeSpan EmptyChannelDisconnectDelay = TimeSpan.FromSeconds(30);
    private static readonly Color EmbedColor = new(255, 136, 0);

    private readonly ulong _guildId;
    private readonly IYtDlpService _ytDlpService;
    private readonly MusicConfiguration _config;
    private readonly ILogger _logger;
    private readonly Action<ulong> _onDisconnected;

    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly object _sync = new();
    private readonly Queue<MusicTrack> _queue = new();
    private readonly AsyncManualResetEvent _pauseGate = new(initialState: true);
    private readonly CancellationTokenSource _sessionCts = new();

    private IAudioClient? _audioClient;
    private AudioOutStream? _pcmOutStream;
    private IVoiceChannel? _voiceChannel;
    private IMessageChannel? _textChannel;
    private CancellationTokenSource? _currentTrackCts;
    private CancellationTokenSource? _idleDisconnectCts;
    private CancellationTokenSource? _emptyChannelCts;
    private Task? _playbackTask;
    private MusicTrack? _currentTrack;
    private MusicPlayerState _state = MusicPlayerState.Idle;
    private long _currentTrackBytesWritten;
    private bool _suppressNextNowPlayingEmbed;
    private int _disposed;

    public GuildMusicSession(
        ulong guildId,
        IYtDlpService ytDlpService,
        MusicConfiguration config,
        ILogger logger,
        Action<ulong> onDisconnected)
    {
        _guildId = guildId;
        _ytDlpService = ytDlpService;
        _config = config;
        _logger = logger;
        _onDisconnected = onDisconnected;
    }

    public ulong? VoiceChannelId
    {
        get
        {
            lock (_sync)
            {
                return _voiceChannel?.Id;
            }
        }
    }

    public async Task EnsureConnectedAsync(
        IVoiceChannel voiceChannel,
        IMessageChannel textChannel,
        CancellationToken cancellationToken)
    {
        await _connectionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessionCts.IsCancellationRequested)
            {
                throw new InvalidOperationException("Music session is shutting down.");
            }

            lock (_sync)
            {
                _textChannel = textChannel;
            }

            if (_audioClient is not null && _audioClient.ConnectionState == ConnectionState.Connected)
            {
                if (_voiceChannel?.Id == voiceChannel.Id && _pcmOutStream is not null)
                {
                    return;
                }
            }

            await CleanupAudioClientAsync().ConfigureAwait(false);

            try
            {
                _logger.LogInformation("Connecting to voice channel {ChannelId} in guild {GuildId}.", voiceChannel.Id, _guildId);
                _audioClient = await voiceChannel.ConnectAsync(selfDeaf: true).ConfigureAwait(false);
                _pcmOutStream = _audioClient.CreatePCMStream(AudioApplication.Music);
            }
            catch (DllNotFoundException ex)
            {
                _logger.LogError(ex, "Missing native voice library while connecting in guild {GuildId}.", _guildId);
                throw new InvalidOperationException(
                    "Missing native voice library (opus, libsodium, or libdave). " +
                    "Make sure libopus, libsodium, and libdave are installed in the runtime directory or PATH.",
                    ex);
            }

            lock (_sync)
            {
                _voiceChannel = voiceChannel;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public (int EnqueuedCount, int StartPosition, bool StartedImmediately) EnqueueAndStart(IReadOnlyList<MusicTrack> tracks)
    {
        int enqueuedCount = 0;
        int startPosition;
        bool startedImmediately;

        lock (_sync)
        {
            CancelIdleTimerLocked();

            bool isCurrentlyBusy = _currentTrack is not null
                                   || (_playbackTask is not null && !_playbackTask.IsCompleted);

            startPosition = isCurrentlyBusy ? _queue.Count + 1 : 0;
            startedImmediately = !isCurrentlyBusy;

            foreach (var track in tracks)
            {
                if (_queue.Count >= Math.Max(1, _config.MaxQueueSize))
                {
                    break;
                }

                _queue.Enqueue(track);
                enqueuedCount++;
            }

            if (enqueuedCount > 0 && (_playbackTask is null || _playbackTask.IsCompleted))
            {
                _suppressNextNowPlayingEmbed = true;
                _playbackTask = Task.Run(PlaybackLoopAsync);
            }
        }

        return (enqueuedCount, startPosition, startedImmediately);
    }

    public MusicOperationResult Pause()
    {
        lock (_sync)
        {
            if (_currentTrack is null || _state == MusicPlayerState.Idle || _state == MusicPlayerState.Stopped)
            {
                return new MusicOperationResult { IsSuccess = false, Message = "Nothing is currently playing." };
            }

            if (_state == MusicPlayerState.Paused)
            {
                return new MusicOperationResult { IsSuccess = false, Message = "Playback is already paused." };
            }

            _state = MusicPlayerState.Paused;
            _pauseGate.Reset();

            return new MusicOperationResult
            {
                IsSuccess = true,
                Message = $"Paused **{_currentTrack.Title}**.",
                Track = _currentTrack
            };
        }
    }

    public MusicOperationResult Resume()
    {
        lock (_sync)
        {
            if (_currentTrack is null || _state == MusicPlayerState.Idle || _state == MusicPlayerState.Stopped)
            {
                return new MusicOperationResult { IsSuccess = false, Message = "Nothing is currently playing." };
            }

            if (_state != MusicPlayerState.Paused)
            {
                return new MusicOperationResult { IsSuccess = false, Message = "Playback is not paused." };
            }

            _state = MusicPlayerState.Playing;
            _pauseGate.Set();

            return new MusicOperationResult
            {
                IsSuccess = true,
                Message = $"Resumed **{_currentTrack.Title}**.",
                Track = _currentTrack
            };
        }
    }

    public MusicOperationResult Skip()
    {
        lock (_sync)
        {
            if (_currentTrack is null)
            {
                return new MusicOperationResult { IsSuccess = false, Message = "Nothing is currently playing to skip." };
            }

            var skippedTrack = _currentTrack;
            _pauseGate.Set();
            _currentTrackCts?.Cancel();

            return new MusicOperationResult
            {
                IsSuccess = true,
                Message = $"Skipped **{skippedTrack.Title}**.",
                Track = skippedTrack
            };
        }
    }

    public MusicQueueSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            var bytes = Interlocked.Read(ref _currentTrackBytesWritten);
            var position = _currentTrack is null
                ? TimeSpan.Zero
                : TimeSpan.FromSeconds(bytes / (double)BytesPerSecond);

            return new MusicQueueSnapshot
            {
                State = _state,
                CurrentTrack = _currentTrack,
                CurrentPosition = position,
                UpcomingTracks = _queue.ToArray(),
                VoiceChannelId = _voiceChannel?.Id
            };
        }
    }

    public void ScheduleEmptyChannelDisconnect()
    {
        lock (_sync)
        {
            if (_emptyChannelCts is not null || _sessionCts.IsCancellationRequested)
            {
                return;
            }

            _emptyChannelCts = new CancellationTokenSource();
            var token = _emptyChannelCts.Token;
            _ = Task.Run(() => DisconnectAfterDelayAsync(EmptyChannelDisconnectDelay, "Voice channel was empty", token));
        }
    }

    public void CancelEmptyChannelDisconnect()
    {
        lock (_sync)
        {
            CancelEmptyChannelTimerLocked();
        }
    }

    public async Task StopAndDisconnectAsync()
    {
        lock (_sync)
        {
            _queue.Clear();
            _state = MusicPlayerState.Stopped;
            _currentTrack = null;
            CancelIdleTimerLocked();
            CancelEmptyChannelTimerLocked();
            _pauseGate.Set();
            _currentTrackCts?.Cancel();
        }

        await DisposeAsync().ConfigureAwait(false);
    }

    private async Task PlaybackLoopAsync()
    {
        var sessionToken = _sessionCts.Token;

        while (!sessionToken.IsCancellationRequested)
        {
            MusicTrack nextTrack;
            bool sendNowPlayingEmbed;
            IMessageChannel? textChannel;
            CancellationTokenSource trackCts;

            lock (_sync)
            {
                if (_queue.Count == 0)
                {
                    _currentTrack = null;
                    _state = MusicPlayerState.Idle;
                    Interlocked.Exchange(ref _currentTrackBytesWritten, 0);
                    ScheduleIdleDisconnectLocked();
                    return;
                }

                nextTrack = _queue.Dequeue();
                _currentTrack = nextTrack;
                _state = MusicPlayerState.Playing;
                Interlocked.Exchange(ref _currentTrackBytesWritten, 0);
                _pauseGate.Set();

                sendNowPlayingEmbed = !_suppressNextNowPlayingEmbed;
                _suppressNextNowPlayingEmbed = false;
                textChannel = _textChannel;

                _currentTrackCts?.Dispose();
                _currentTrackCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                trackCts = _currentTrackCts;
            }

            if (sendNowPlayingEmbed && textChannel is not null)
            {
                await TrySendNowPlayingEmbedAsync(textChannel, nextTrack).ConfigureAwait(false);
            }

            try
            {
                var pcmOut = _pcmOutStream;
                if (pcmOut is null)
                {
                    _logger.LogWarning("PCM output stream is null in guild {GuildId}; stopping playback loop.", _guildId);
                    return;
                }

                await using var audioSource = _ytDlpService.CreatePcmAudioStream(nextTrack.Url);
                var buffer = new byte[FrameBufferSize];
                var trackToken = trackCts.Token;
                var completedNaturally = false;

                while (!trackToken.IsCancellationRequested)
                {
                    await _pauseGate.WaitAsync(trackToken).ConfigureAwait(false);

                    var bytesRead = await audioSource.Stream
                        .ReadAsync(buffer.AsMemory(), trackToken)
                        .ConfigureAwait(false);

                    if (bytesRead <= 0)
                    {
                        completedNaturally = true;
                        break;
                    }

                    await _pauseGate.WaitAsync(trackToken).ConfigureAwait(false);

                    await pcmOut.WriteAsync(buffer, 0, bytesRead, trackToken).ConfigureAwait(false);
                    Interlocked.Add(ref _currentTrackBytesWritten, bytesRead);
                }

                if (completedNaturally && !trackToken.IsCancellationRequested)
                {
                    await pcmOut.FlushAsync(trackToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!sessionToken.IsCancellationRequested)
            {
                // Track skipped: do not flush so queued audio cuts off immediately.
                _logger.LogDebug("Track '{Title}' skipped in guild {GuildId}.", nextTrack.Title, _guildId);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error playing track '{Title}' in guild {GuildId}.", nextTrack.Title, _guildId);
                if (textChannel is not null)
                {
                    await TrySendErrorMessageAsync(textChannel, $"Failed to play **{nextTrack.Title}**: {ex.Message}").ConfigureAwait(false);
                }
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_currentTrackCts, trackCts))
                    {
                        _currentTrackCts = null;
                    }
                }

                trackCts.Dispose();
            }
        }
    }

    private void ScheduleIdleDisconnectLocked()
    {
        if (_config.IdleDisconnectSeconds <= 0 || _idleDisconnectCts is not null || _sessionCts.IsCancellationRequested)
        {
            return;
        }

        _idleDisconnectCts = new CancellationTokenSource();
        var token = _idleDisconnectCts.Token;
        var delay = TimeSpan.FromSeconds(_config.IdleDisconnectSeconds);
        _ = Task.Run(() => DisconnectAfterDelayAsync(delay, "Idle timeout reached", token));
    }

    private async Task DisconnectAfterDelayAsync(TimeSpan delay, string reason, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            if (_sessionCts.IsCancellationRequested)
            {
                return;
            }

            _logger.LogInformation("Disconnecting from guild {GuildId}: {Reason}.", _guildId, reason);
            await DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled because activity resumed or session already disposed.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error during delayed disconnect in guild {GuildId}.", _guildId);
        }
    }

    private void CancelIdleTimerLocked()
    {
        if (_idleDisconnectCts is null)
        {
            return;
        }

        try
        {
            _idleDisconnectCts.Cancel();
        }
        catch
        {
            // Ignore.
        }

        _idleDisconnectCts.Dispose();
        _idleDisconnectCts = null;
    }

    private void CancelEmptyChannelTimerLocked()
    {
        if (_emptyChannelCts is null)
        {
            return;
        }

        try
        {
            _emptyChannelCts.Cancel();
        }
        catch
        {
            // Ignore.
        }

        _emptyChannelCts.Dispose();
        _emptyChannelCts = null;
    }

    private async Task TrySendNowPlayingEmbedAsync(IMessageChannel channel, MusicTrack track)
    {
        try
        {
            var durationText = track.Duration.HasValue
                ? FormatDuration(track.Duration.Value)
                : "LIVE";

            var embed = new EmbedBuilder()
                .WithTitle("🎶 Now Playing")
                .WithDescription($"[{track.Title}]({track.Url})")
                .AddField("Channel", track.Author, inline: true)
                .AddField("Duration", durationText, inline: true)
                .AddField("Requested by", track.RequestedBy, inline: true)
                .WithColor(EmbedColor)
                .WithFooter(footer => footer.Text = "Made by Vasitos Corp")
                .WithCurrentTimestamp();

            if (!string.IsNullOrWhiteSpace(track.ThumbnailUrl))
            {
                embed.WithThumbnailUrl(track.ThumbnailUrl);
            }

            await channel.SendMessageAsync(embed: embed.Build()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not send Now Playing embed in guild {GuildId}.", _guildId);
        }
    }

    private async Task TrySendErrorMessageAsync(IMessageChannel channel, string message)
    {
        try
        {
            await channel.SendMessageAsync(message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not send playback error message in guild {GuildId}.", _guildId);
        }
    }

    private async Task CleanupAudioClientAsync()
    {
        var pcm = _pcmOutStream;
        _pcmOutStream = null;
        if (pcm is not null)
        {
            try
            {
                await pcm.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore stream disposal errors on disconnect.
            }
        }

        var client = _audioClient;
        _audioClient = null;
        if (client is not null)
        {
            try
            {
                await client.StopAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore stop errors if already disconnected.
            }

            client.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_sync)
        {
            _queue.Clear();
            _state = MusicPlayerState.Stopped;
            _currentTrack = null;
            CancelIdleTimerLocked();
            CancelEmptyChannelTimerLocked();
            _pauseGate.Set();
        }

        await _sessionCts.CancelAsync().ConfigureAwait(false);

        var playbackTask = _playbackTask;
        if (playbackTask is not null)
        {
            try
            {
                await playbackTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore timeout/cancellation during teardown.
            }
        }

        await _connectionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await CleanupAudioClientAsync().ConfigureAwait(false);
            lock (_sync)
            {
                _voiceChannel = null;
            }
        }
        finally
        {
            _connectionLock.Release();
        }

        _connectionLock.Dispose();
        _sessionCts.Dispose();
        _onDisconnected(_guildId);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? duration.ToString(@"hh\:mm\:ss")
            : duration.ToString(@"mm\:ss");
    }
}
