namespace LapisBot.Infrastructure.Music;

using Discord.LibDave;
using Discord.LibDave.Binding;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class DaveNativeCompat
{
    private const string UnrecognizedUserMarker = "unrecognized user ID:";

    private static readonly ConcurrentDictionary<ulong, byte> LearnedUsers = new();
    private static ILogger? _logger;
    private static int _initialized;
    private static DaveLogSinkDelegate? _logSinkDelegate;

    [DllImport("libdave", EntryPoint = "lapisDaveSetKnownUsers", ExactSpelling = true)]
    private static extern void LapisDaveSetKnownUsers([MarshalAs(UnmanagedType.LPUTF8Str)] string csvUserIds);

    [DllImport("libdave", EntryPoint = "lapisDaveAddKnownUser", ExactSpelling = true)]
    private static extern void LapisDaveAddKnownUser([MarshalAs(UnmanagedType.LPUTF8Str)] string userId);

    public static void ConfigureLogSink(ILogger logger)
    {
        _logger = logger;

        if (Interlocked.Exchange(ref _initialized, 1) != 0)
        {
            return;
        }

        try
        {
            _logSinkDelegate = OnDaveLog;
            Dave.SetLogSink(_logSinkDelegate);
        }
        catch (DllNotFoundException)
        {
            // libdave is not available in this environment (e.g. local build/dev without native binaries).
        }
        catch (TypeInitializationException)
        {
            // Native library failed to load; audio connection will surface a clear error when attempted.
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not configure libdave log sink.");
        }
    }

    public static void AddKnownUser(ulong userId)
    {
        if (userId == 0)
        {
            return;
        }

        LearnedUsers.TryAdd(userId, 0);

        try
        {
            LapisDaveAddKnownUser(userId.ToString(CultureInfo.InvariantCulture));
        }
        catch (DllNotFoundException)
        {
            // libdave shim not present (e.g. local Windows environment).
        }
        catch (EntryPointNotFoundException)
        {
            // Running with unshimmed libdave binary.
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not register voice user {UserId} with libdave shim.", userId);
        }
    }

    public static void SyncKnownUsers(IEnumerable<ulong> userIds)
    {
        HashSet<ulong> allIds = [.. LearnedUsers.Keys];
        foreach (var id in userIds)
        {
            if (id != 0)
            {
                allIds.Add(id);
            }
        }

        var csv = string.Join(
            ',',
            allIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));

        try
        {
            LapisDaveSetKnownUsers(csv);
        }
        catch (DllNotFoundException)
        {
            // libdave shim not present (e.g. local Windows environment).
        }
        catch (EntryPointNotFoundException)
        {
            // Running with unshimmed libdave binary.
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not sync known voice users with libdave shim.");
        }
    }

    private static void OnDaveLog(LoggingSeverity severity, string filePath, int lineNumber, string message)
    {
        if (!string.IsNullOrEmpty(message))
        {
            var markerIdx = message.IndexOf(UnrecognizedUserMarker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx >= 0)
            {
                var idPart = message[(markerIdx + UnrecognizedUserMarker.Length)..].Trim();
                var digitLen = 0;
                while (digitLen < idPart.Length && char.IsAsciiDigit(idPart[digitLen]))
                {
                    digitLen++;
                }

                if (digitLen > 0
                    && ulong.TryParse(idPart.AsSpan(0, digitLen), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedId)
                    && parsedId != 0)
                {
                    AddKnownUser(parsedId);
                }
            }
        }

        if (severity == LoggingSeverity.Error)
        {
            _logger?.LogWarning("[libdave {File}:{Line}] {Message}", Path.GetFileName(filePath), lineNumber, message);
        }
        else if (severity == LoggingSeverity.Warning)
        {
            _logger?.LogDebug("[libdave {File}:{Line}] {Message}", Path.GetFileName(filePath), lineNumber, message);
        }
    }
}
