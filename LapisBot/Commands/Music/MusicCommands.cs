namespace LapisBot.Commands.Music;

using Discord;
using Discord.Interactions;
using Domain.Music;
using Infrastructure.Music;
using System.Text;

[DontAutoRegister]
[RequireContext(ContextType.Guild)]
public class MusicCommands : InteractionModuleBase<SocketInteractionContext>
{
    private const int MaxQueueDisplayItems = 10;
    private const int ProgressBarLength = 16;
    private static readonly Color EmbedColor = new(255, 136, 0);

    private readonly IMusicService _musicService;

    public MusicCommands(IMusicService musicService)
    {
        _musicService = musicService;
    }

    [SlashCommand("play", "Play a song or playlist from YouTube (URL or search query)", runMode: RunMode.Async)]
    public async Task PlayAsync([Summary("query", "YouTube URL or search terms")] string query)
    {
        var voiceChannel = (Context.User as IGuildUser)?.VoiceChannel;
        if (voiceChannel is null)
        {
            await RespondAsync("You need to join a voice channel first!", ephemeral: true);
            return;
        }

        await DeferAsync();

        try
        {
            var result = await _musicService.PlayAsync(
                Context.Guild.Id,
                voiceChannel,
                Context.Channel,
                query,
                Context.User.Username,
                Context.User.Id);

            if (!result.IsSuccess)
            {
                await FollowupAsync(result.Message, ephemeral: true);
                return;
            }

            var embed = BuildPlayEmbed(result);
            await FollowupAsync(embed: embed);
        }
        catch (Exception ex)
        {
            await FollowupAsync($"Could not play the requested track: {ex.Message}", ephemeral: true);
        }
    }

    [SlashCommand("pause", "Pause the current song", runMode: RunMode.Async)]
    public async Task PauseAsync()
    {
        var userVoiceChannelId = (Context.User as IGuildUser)?.VoiceChannel?.Id;
        var result = await _musicService.PauseAsync(Context.Guild.Id, userVoiceChannelId);

        if (!result.IsSuccess)
        {
            await RespondAsync(result.Message, ephemeral: true);
            return;
        }

        var embed = CreateBaseEmbed("⏸️ Playback Paused")
            .WithDescription(result.Message)
            .Build();

        await RespondAsync(embed: embed);
    }

    [SlashCommand("resume", "Resume the paused song", runMode: RunMode.Async)]
    public async Task ResumeAsync()
    {
        var userVoiceChannelId = (Context.User as IGuildUser)?.VoiceChannel?.Id;
        var result = await _musicService.ResumeAsync(Context.Guild.Id, userVoiceChannelId);

        if (!result.IsSuccess)
        {
            await RespondAsync(result.Message, ephemeral: true);
            return;
        }

        var embed = CreateBaseEmbed("▶️ Playback Resumed")
            .WithDescription(result.Message)
            .Build();

        await RespondAsync(embed: embed);
    }

    [SlashCommand("skip", "Skip the current song", runMode: RunMode.Async)]
    public async Task SkipAsync()
    {
        var userVoiceChannelId = (Context.User as IGuildUser)?.VoiceChannel?.Id;
        var result = await _musicService.SkipAsync(Context.Guild.Id, userVoiceChannelId);

        if (!result.IsSuccess)
        {
            await RespondAsync(result.Message, ephemeral: true);
            return;
        }

        var embed = CreateBaseEmbed("⏭️ Track Skipped")
            .WithDescription(result.Message)
            .Build();

        await RespondAsync(embed: embed);
    }

    [SlashCommand("stop", "Stop playback, clear the queue, and leave the voice channel", runMode: RunMode.Async)]
    public async Task StopAsync()
    {
        var userVoiceChannelId = (Context.User as IGuildUser)?.VoiceChannel?.Id;
        var result = await _musicService.StopAsync(Context.Guild.Id, userVoiceChannelId);

        if (!result.IsSuccess)
        {
            await RespondAsync(result.Message, ephemeral: true);
            return;
        }

        var embed = CreateBaseEmbed("⏹️ Stopped")
            .WithDescription(result.Message)
            .Build();

        await RespondAsync(embed: embed);
    }

    [SlashCommand("queue", "Show the current music queue")]
    public async Task QueueAsync()
    {
        var snapshot = _musicService.GetQueueSnapshot(Context.Guild.Id);

        if (snapshot.CurrentTrack is null && snapshot.UpcomingTracks.Count == 0)
        {
            await RespondAsync("The queue is currently empty.", ephemeral: true);
            return;
        }

        var embed = CreateBaseEmbed("📜 Music Queue");
        var description = new StringBuilder();

        if (snapshot.CurrentTrack is not null)
        {
            var current = snapshot.CurrentTrack;
            var statusLabel = snapshot.State == MusicPlayerState.Paused ? "Paused" : "Playing";
            var positionText = FormatDuration(snapshot.CurrentPosition);
            var durationText = current.Duration.HasValue ? FormatDuration(current.Duration.Value) : "LIVE";

            description.AppendLine($"**Now {statusLabel}:** [{current.Title}]({current.Url})");
            description.AppendLine($"`{positionText} / {durationText}` • Requested by **{current.RequestedBy}**");
            description.AppendLine();
        }

        if (snapshot.UpcomingTracks.Count == 0)
        {
            description.AppendLine("*No upcoming tracks in queue.*");
        }
        else
        {
            description.AppendLine("**Up Next:**");
            var displayCount = Math.Min(MaxQueueDisplayItems, snapshot.UpcomingTracks.Count);
            for (var i = 0; i < displayCount; i++)
            {
                var track = snapshot.UpcomingTracks[i];
                var duration = track.Duration.HasValue ? FormatDuration(track.Duration.Value) : "LIVE";
                description.AppendLine($"`{i + 1}.` [{track.Title}]({track.Url}) — `{duration}` (*{track.RequestedBy}*)");
            }

            if (snapshot.UpcomingTracks.Count > MaxQueueDisplayItems)
            {
                var remaining = snapshot.UpcomingTracks.Count - MaxQueueDisplayItems;
                description.AppendLine($"*...and {remaining} more {(remaining == 1 ? "track" : "tracks")}*");
            }
        }

        var totalTracks = (snapshot.CurrentTrack is not null ? 1 : 0) + snapshot.UpcomingTracks.Count;
        var hasUnknownDuration = (snapshot.CurrentTrack is not null && !snapshot.CurrentTrack.Duration.HasValue)
                                 || snapshot.UpcomingTracks.Any(t => !t.Duration.HasValue);

        var totalDuration = TimeSpan.Zero;
        if (snapshot.CurrentTrack?.Duration is TimeSpan currentDuration)
        {
            totalDuration += currentDuration;
        }

        foreach (var track in snapshot.UpcomingTracks)
        {
            if (track.Duration is TimeSpan d)
            {
                totalDuration += d;
            }
        }

        embed.WithDescription(description.ToString());
        embed.AddField("Total Tracks", totalTracks.ToString(), inline: true);
        embed.AddField(
            "Total Duration",
            hasUnknownDuration ? $"{FormatDuration(totalDuration)}+" : FormatDuration(totalDuration),
            inline: true);

        await RespondAsync(embed: embed.Build());
    }

    [SlashCommand("nowplaying", "Show the currently playing song and progress")]
    public async Task NowPlayingAsync()
    {
        var snapshot = _musicService.GetQueueSnapshot(Context.Guild.Id);
        var track = snapshot.CurrentTrack;

        if (track is null)
        {
            await RespondAsync("Nothing is currently playing.", ephemeral: true);
            return;
        }

        var stateLabel = snapshot.State == MusicPlayerState.Paused ? "⏸️ Paused" : "▶️ Playing";
        var progressBar = BuildProgressBar(snapshot.CurrentPosition, track.Duration);
        var timingText = track.Duration.HasValue && track.Duration.Value.TotalSeconds > 0
            ? $"`{FormatDuration(snapshot.CurrentPosition)} / {FormatDuration(track.Duration.Value)}`"
            : $"`{FormatDuration(snapshot.CurrentPosition)} / LIVE`";

        var embed = CreateBaseEmbed("🎶 Now Playing")
            .WithDescription($"[{track.Title}]({track.Url})\n\n{progressBar}\n{timingText}")
            .AddField("Channel", track.Author, inline: true)
            .AddField("State", stateLabel, inline: true)
            .AddField("Requested by", track.RequestedBy, inline: true);

        if (!string.IsNullOrWhiteSpace(track.ThumbnailUrl))
        {
            embed.WithThumbnailUrl(track.ThumbnailUrl);
        }

        await RespondAsync(embed: embed.Build());
    }

    private static Embed BuildPlayEmbed(MusicOperationResult result)
    {
        if (result.IsPlaylist)
        {
            var playlistEmbed = CreateBaseEmbed("🎶 Playlist Added to Queue")
                .WithDescription(
                    $"Added **{result.EnqueuedCount}** tracks from **{result.PlaylistTitle ?? "YouTube Playlist"}**.")
                .AddField("Queue Position", result.QueuePosition == 0 ? "Starting now" : $"#{result.QueuePosition}", inline: true);

            if (result.Track is not null)
            {
                playlistEmbed.AddField("First Track", $"[{result.Track.Title}]({result.Track.Url})", inline: false);
                playlistEmbed.AddField("Requested by", result.Track.RequestedBy, inline: true);
                if (!string.IsNullOrWhiteSpace(result.Track.ThumbnailUrl))
                {
                    playlistEmbed.WithThumbnailUrl(result.Track.ThumbnailUrl);
                }
            }

            return playlistEmbed.Build();
        }

        var track = result.Track!;
        var title = result.QueuePosition == 0 ? "🎶 Now Playing" : "➕ Added to Queue";
        var durationText = track.Duration.HasValue ? FormatDuration(track.Duration.Value) : "LIVE";
        var positionText = result.QueuePosition == 0 ? "Now Playing" : $"Position #{result.QueuePosition} in queue";

        var embed = CreateBaseEmbed(title)
            .WithDescription($"[{track.Title}]({track.Url})")
            .AddField("Channel", track.Author, inline: true)
            .AddField("Duration", durationText, inline: true)
            .AddField("Queue", positionText, inline: true)
            .AddField("Requested by", track.RequestedBy, inline: true);

        if (!string.IsNullOrWhiteSpace(track.ThumbnailUrl))
        {
            embed.WithThumbnailUrl(track.ThumbnailUrl);
        }

        return embed.Build();
    }

    private static EmbedBuilder CreateBaseEmbed(string title)
    {
        return new EmbedBuilder()
            .WithTitle(title)
            .WithColor(EmbedColor)
            .WithFooter(footer => footer.Text = "Made by Vasitos Corp")
            .WithCurrentTimestamp();
    }

    private static string BuildProgressBar(TimeSpan position, TimeSpan? duration)
    {
        if (!duration.HasValue || duration.Value.TotalSeconds <= 0)
        {
            return new string('▬', ProgressBarLength) + " 🔴 LIVE";
        }

        var ratio = Math.Clamp(position.TotalSeconds / duration.Value.TotalSeconds, 0d, 1d);
        var knobIndex = (int)Math.Round(ratio * (ProgressBarLength - 1));

        var bar = new StringBuilder(ProgressBarLength + 2);
        for (var i = 0; i < ProgressBarLength; i++)
        {
            bar.Append(i == knobIndex ? "🔘" : "▬");
        }

        return bar.ToString();
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? duration.ToString(@"hh\:mm\:ss")
            : duration.ToString(@"mm\:ss");
    }
}
