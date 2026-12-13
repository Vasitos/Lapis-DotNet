namespace LapisBot.Infrastructure.Music;

using Domain.Music.Services;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Diagnostics;

internal sealed class FfmpegPcmAudioStream : IPcmAudioStream
{
    private readonly Process _ytDlpProcess;
    private readonly Process _ffmpegProcess;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _pipeTask;
    private readonly Task _ytDlpErrorTask;
    private readonly Task _ffmpegErrorTask;
    private int _disposed;

    public FfmpegPcmAudioStream(
        string ytDlpPath,
        string ffmpegPath,
        string? cookiesFilePath,
        string trackUrl,
        ILogger logger)
    {
        _logger = logger;

        var ytDlpInfo = new ProcessStartInfo
        {
            FileName = ytDlpPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ytDlpInfo.ArgumentList.Add("-f");
        ytDlpInfo.ArgumentList.Add("bestaudio[acodec=opus]/bestaudio/best");
        ytDlpInfo.ArgumentList.Add("--no-playlist");
        ytDlpInfo.ArgumentList.Add("--quiet");
        ytDlpInfo.ArgumentList.Add("--no-warnings");
        ytDlpInfo.ArgumentList.Add("--no-progress");
        ytDlpInfo.ArgumentList.Add("-o");
        ytDlpInfo.ArgumentList.Add("-");

        if (!string.IsNullOrWhiteSpace(cookiesFilePath) && File.Exists(cookiesFilePath))
        {
            ytDlpInfo.ArgumentList.Add("--cookies");
            ytDlpInfo.ArgumentList.Add(cookiesFilePath);
        }

        ytDlpInfo.ArgumentList.Add("--");
        ytDlpInfo.ArgumentList.Add(trackUrl);

        var ffmpegInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ffmpegInfo.ArgumentList.Add("-hide_banner");
        ffmpegInfo.ArgumentList.Add("-loglevel");
        ffmpegInfo.ArgumentList.Add("error");
        ffmpegInfo.ArgumentList.Add("-threads");
        ffmpegInfo.ArgumentList.Add("1");
        ffmpegInfo.ArgumentList.Add("-i");
        ffmpegInfo.ArgumentList.Add("pipe:0");
        ffmpegInfo.ArgumentList.Add("-vn");
        ffmpegInfo.ArgumentList.Add("-ac");
        ffmpegInfo.ArgumentList.Add("2");
        ffmpegInfo.ArgumentList.Add("-f");
        ffmpegInfo.ArgumentList.Add("s16le");
        ffmpegInfo.ArgumentList.Add("-ar");
        ffmpegInfo.ArgumentList.Add("48000");
        ffmpegInfo.ArgumentList.Add("pipe:1");

        try
        {
            _ytDlpProcess = Process.Start(ytDlpInfo)
                ?? throw new InvalidOperationException($"Failed to start yt-dlp process ('{ytDlpPath}').");
        }
        catch (Win32Exception ex)
        {
            _disposeCts.Dispose();
            throw new InvalidOperationException(
                $"yt-dlp executable ('{ytDlpPath}') was not found. Make sure yt-dlp is installed and available in PATH.",
                ex);
        }

        try
        {
            _ffmpegProcess = Process.Start(ffmpegInfo)
                ?? throw new InvalidOperationException($"Failed to start FFmpeg process ('{ffmpegPath}').");
        }
        catch (Win32Exception ex)
        {
            SafeKillAndDispose(_ytDlpProcess);
            _disposeCts.Dispose();
            throw new InvalidOperationException(
                $"FFmpeg executable ('{ffmpegPath}') was not found. Make sure FFmpeg is installed and available in PATH.",
                ex);
        }
        catch
        {
            SafeKillAndDispose(_ytDlpProcess);
            _disposeCts.Dispose();
            throw;
        }

        // Keep the gateway/audio heartbeats ahead of the helpers on a 1-shared-CPU host.
        TryLowerPriority(_ytDlpProcess);
        TryLowerPriority(_ffmpegProcess);

        _ytDlpErrorTask = DrainErrorStreamAsync(_ytDlpProcess.StandardError, "yt-dlp", _disposeCts.Token);
        _ffmpegErrorTask = DrainErrorStreamAsync(_ffmpegProcess.StandardError, "ffmpeg", _disposeCts.Token);
        _pipeTask = PumpAudioAsync(_ytDlpProcess.StandardOutput.BaseStream, _ffmpegProcess.StandardInput.BaseStream, _disposeCts.Token);
    }

    public Stream Stream => _ffmpegProcess.StandardOutput.BaseStream;

    private async Task PumpAudioAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = new byte[65536];
        try
        {
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stream cancelled due to skip, stop, or dispose.
        }
        catch (IOException)
        {
            // Destination pipe closed early when playback stopped/skipped.
        }
        catch (ObjectDisposedException)
        {
            // Process disposed concurrently.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error while piping audio stream from yt-dlp to ffmpeg.");
        }
        finally
        {
            try
            {
                destination.Close();
            }
            catch
            {
                // Ignore close failures on already-terminated pipes.
            }
        }
    }

    private async Task DrainErrorStreamAsync(StreamReader errorReader, string processName, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await errorReader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    _logger.LogWarning("[{Process}] {Message}", processName, line);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on dispose.
        }
        catch (ObjectDisposedException)
        {
            // Expected on dispose.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error draining stderr for {Process}.", processName);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _disposeCts.CancelAsync().ConfigureAwait(false);

        SafeKill(_ytDlpProcess);
        SafeKill(_ffmpegProcess);

        try
        {
            await Task.WhenAll(_pipeTask, _ytDlpErrorTask, _ffmpegErrorTask)
                .WaitAsync(TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
        }
        catch
        {
            // Ignore timeout or cancellation while tearing down helper tasks.
        }

        _ytDlpProcess.Dispose();
        _ffmpegProcess.Dispose();
        _disposeCts.Dispose();
    }

    private static void TryLowerPriority(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            // Process may have exited already or the OS denied the change.
        }
    }

    private static void SafeKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore process already exited or permission errors.
        }
    }

    private static void SafeKillAndDispose(Process process)
    {
        SafeKill(process);
        process.Dispose();
    }
}
