namespace LapisBot.Infrastructure.Music;

using Domain.Music;
using Domain.Music.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

public sealed class YtDlpService : IYtDlpService
{
    private static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(30);
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtu.be"
    };

    private readonly MusicConfiguration _config;
    private readonly ILogger<YtDlpService> _logger;

    public YtDlpService(IOptions<MusicConfiguration> config, ILogger<YtDlpService> logger)
    {
        _config = config.Value;
        _logger = logger;
    }

    public async Task<TrackResolveResult> ResolveTracksAsync(
        string queryOrUrl,
        string requestedBy,
        ulong requestedById,
        CancellationToken cancellationToken = default)
    {
        var input = queryOrUrl?.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            return TrackResolveResult.Failure("Please provide a YouTube URL or search query.");
        }

        string target;
        bool isPlaylist = false;
        bool isSearch = false;

        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is not ("http" or "https"))
            {
                return TrackResolveResult.Failure("Only YouTube and YouTube Music URLs are supported.");
            }

            if (!AllowedHosts.Contains(uri.Host))
            {
                return TrackResolveResult.Failure("Only YouTube and YouTube Music URLs are supported.");
            }

            target = uri.ToString();
            isPlaylist = IsPlaylistUrl(uri);
        }
        else
        {
            target = $"ytsearch1:{input}";
            isSearch = true;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _config.YtDlpPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("--dump-single-json");
        startInfo.ArgumentList.Add("--no-warnings");
        startInfo.ArgumentList.Add("--skip-download");

        if (isPlaylist)
        {
            startInfo.ArgumentList.Add("--flat-playlist");
            startInfo.ArgumentList.Add("--playlist-end");
            startInfo.ArgumentList.Add(Math.Max(1, _config.MaxPlaylistItems).ToString());
        }
        else if (isSearch)
        {
            startInfo.ArgumentList.Add("--flat-playlist");
        }
        else
        {
            startInfo.ArgumentList.Add("--no-playlist");
        }

        if (!string.IsNullOrWhiteSpace(_config.CookiesFilePath) && File.Exists(_config.CookiesFilePath))
        {
            startInfo.ArgumentList.Add("--cookies");
            startInfo.ArgumentList.Add(_config.CookiesFilePath);
        }

        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(target);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ResolveTimeout);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return TrackResolveResult.Failure("Failed to start yt-dlp process.");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                _logger.LogWarning("yt-dlp exited with code {ExitCode} for query '{Query}': {Error}", process.ExitCode, input, stderr);
                var message = string.IsNullOrWhiteSpace(stderr)
                    ? "Could not resolve the requested YouTube video or playlist."
                    : $"Could not resolve track: {stderr.Trim().Split('\n').LastOrDefault()?.Trim()}";
                return TrackResolveResult.Failure(message);
            }

            if (string.IsNullOrWhiteSpace(stdout))
            {
                return TrackResolveResult.Failure("No results were found on YouTube.");
            }

            return ParseResolveResult(stdout, isPlaylist, requestedBy, requestedById);
        }
        catch (Win32Exception ex)
        {
            _logger.LogError(ex, "yt-dlp executable ('{Path}') could not be found.", _config.YtDlpPath);
            return TrackResolveResult.Failure("yt-dlp executable was not found. Make sure yt-dlp is installed and available in PATH.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("yt-dlp timed out while resolving '{Query}'.", input);
            return TrackResolveResult.Failure("Timed out while searching YouTube. Please try again.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse yt-dlp JSON output for '{Query}'.", input);
            return TrackResolveResult.Failure("Failed to read track information from YouTube.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while resolving '{Query}'.", input);
            return TrackResolveResult.Failure("An unexpected error occurred while searching YouTube.");
        }
    }

    public IPcmAudioStream CreatePcmAudioStream(string trackUrl)
    {
        return new FfmpegPcmAudioStream(_config.YtDlpPath, _config.FfmpegPath, _config.CookiesFilePath, trackUrl, _logger);
    }

    private static bool IsPlaylistUrl(Uri uri)
    {
        if (uri.AbsolutePath.Equals("/playlist", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrEmpty(uri.Query))
        {
            return false;
        }

        var listId = GetQueryParameter(uri.Query, "list");
        if (string.IsNullOrWhiteSpace(listId))
        {
            return false;
        }

        return !listId.StartsWith("RD", StringComparison.OrdinalIgnoreCase)
               && !listId.StartsWith("UL", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetQueryParameter(string query, string key)
    {
        var span = query.TrimStart('?');
        foreach (var pair in span.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0)
            {
                continue;
            }

            var k = Uri.UnescapeDataString(pair[..idx]);
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[(idx + 1)..]);
            }
        }

        return null;
    }

    private static TrackResolveResult ParseResolveResult(
        string json,
        bool isPlaylist,
        string requestedBy,
        ulong requestedById)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            var playlistTitle = isPlaylist ? GetString(root, "title") : null;
            var tracks = new List<MusicTrack>();

            foreach (var entry in entries.EnumerateArray())
            {
                var track = ParseTrack(entry, requestedBy, requestedById);
                if (track is not null)
                {
                    tracks.Add(track);
                }
            }

            if (tracks.Count == 0)
            {
                return TrackResolveResult.Failure("No playable tracks were found.");
            }

            return TrackResolveResult.Success(tracks, isPlaylist, playlistTitle);
        }

        var singleTrack = ParseTrack(root, requestedBy, requestedById);
        if (singleTrack is null)
        {
            return TrackResolveResult.Failure("No playable track was found.");
        }

        return TrackResolveResult.Success([singleTrack]);
    }

    private static MusicTrack? ParseTrack(JsonElement element, string requestedBy, ulong requestedById)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var title = GetString(element, "title");
        if (string.IsNullOrWhiteSpace(title)
            || title.Equals("[Deleted video]", StringComparison.OrdinalIgnoreCase)
            || title.Equals("[Private video]", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var id = GetString(element, "id") ?? string.Empty;
        var webpageUrl = GetString(element, "webpage_url");
        var rawUrl = GetString(element, "url");

        string trackUrl;
        if (!string.IsNullOrWhiteSpace(webpageUrl) && webpageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            trackUrl = webpageUrl;
        }
        else if (!string.IsNullOrWhiteSpace(rawUrl) && rawUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            trackUrl = rawUrl;
        }
        else if (!string.IsNullOrWhiteSpace(id))
        {
            trackUrl = $"https://www.youtube.com/watch?v={id}";
        }
        else
        {
            return null;
        }

        var author = GetString(element, "uploader")
                     ?? GetString(element, "channel")
                     ?? "YouTube";

        TimeSpan? duration = null;
        if (element.TryGetProperty("duration", out var durationProp)
            && durationProp.ValueKind == JsonValueKind.Number
            && durationProp.TryGetDouble(out var seconds)
            && seconds > 0)
        {
            duration = TimeSpan.FromSeconds(seconds);
        }

        var thumbnail = GetString(element, "thumbnail");
        if (string.IsNullOrWhiteSpace(thumbnail)
            && element.TryGetProperty("thumbnails", out var thumbnailsProp)
            && thumbnailsProp.ValueKind == JsonValueKind.Array)
        {
            for (var i = thumbnailsProp.GetArrayLength() - 1; i >= 0; i--)
            {
                var candidate = GetString(thumbnailsProp[i], "url");
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    thumbnail = candidate;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(thumbnail) && !string.IsNullOrWhiteSpace(id))
        {
            thumbnail = $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";
        }

        return new MusicTrack
        {
            Id = id,
            Title = title,
            Url = trackUrl,
            Author = author,
            Duration = duration,
            ThumbnailUrl = thumbnail,
            RequestedBy = requestedBy,
            RequestedById = requestedById
        };
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }
}
