namespace LapisBot.Infrastructure.Music;

using Discord.LibDave;
using Discord.LibDave.Binding;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class DaveNativeCompat
{
    private static ILogger? _logger;
    private static int _initialized;
    private static DaveLogSinkDelegate? _logSinkDelegate;

    [DllImport("libdave", EntryPoint = "lapisDaveSetKnownUsers", ExactSpelling = true)]
    private static extern void LapisDaveSetKnownUsers([MarshalAs(UnmanagedType.LPUTF8Str)] string csvUserIds);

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

    public static void SyncKnownUsers(IEnumerable<ulong> userIds)
    {
        var csv = string.Join(
            ',',
            userIds
                .Where(id => id != 0)
                .Distinct()
                .Select(id => id.ToString(CultureInfo.InvariantCulture)));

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
