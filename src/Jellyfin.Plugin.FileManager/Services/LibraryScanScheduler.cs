using System;
using System.Threading;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Queues library scans, a single one for changes that follow each other closely.
/// </summary>
public sealed partial class LibraryScanScheduler : ILibraryScanScheduler, IDisposable
{
    /// <summary>
    /// How long to wait for further changes before scanning.
    /// </summary>
    internal static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a change waits at most, even if others keep following.
    /// </summary>
    internal static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly ILibraryManager _libraryManager;
    private readonly IPluginSettings _settings;
    private readonly ILogger<LibraryScanScheduler> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _timer;

    // When the first change was reported that no scan covers yet.
    private long? _firstChange;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryScanScheduler"/> class.
    /// </summary>
    /// <param name="libraryManager">The server's library manager.</param>
    /// <param name="settings">The plugin settings.</param>
    /// <param name="timeProvider">The source of the timer.</param>
    /// <param name="logger">The logger.</param>
    public LibraryScanScheduler(
        ILibraryManager libraryManager,
        IPluginSettings settings,
        TimeProvider timeProvider,
        ILogger<LibraryScanScheduler> logger)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        _libraryManager = libraryManager;
        _settings = settings;
        _logger = logger;
        _timeProvider = timeProvider;
        _timer = timeProvider.CreateTimer(_ => ScanAfterChanges(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <inheritdoc />
    public void NotifyChanged()
    {
        if (!_settings.ScanLibraryAfterChanges)
        {
            return;
        }

        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            _firstChange ??= now;
            var remaining = MaxDelay - _timeProvider.GetElapsedTime(_firstChange.Value, now);
            var delay = remaining < QuietPeriod ? remaining : QuietPeriod;
            _timer.Change(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    /// <inheritdoc />
    public void ScanNow()
    {
        // This scan covers the changes so far.
        lock (_gate)
        {
            _firstChange = null;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        _libraryManager.QueueLibraryScan();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer.Dispose();
    }

    // Runs on a timer thread, where an exception would end the server process.
    private void ScanAfterChanges()
    {
        lock (_gate)
        {
            _firstChange = null;
        }

        try
        {
            _libraryManager.QueueLibraryScan();
        }
#pragma warning disable CA1031 // Any failure is only worth a log entry.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogScanFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The library scan after file changes could not be queued.")]
    private partial void LogScanFailed(Exception exception);
}
