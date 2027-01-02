using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileManager.ScheduledTasks;

/// <summary>
/// Permanently deletes trash items older than the configured retention, and keeps
/// the thumbnail cache within its size.
/// The server discovers scheduled tasks by itself, so it is not registered as a service.
/// </summary>
public sealed partial class TrashPurgeTask : IScheduledTask
{
    /// <summary>
    /// The longest retention applied, which keeps absurd settings within the range of a time span.
    /// </summary>
    private const int MaxRetentionDays = 36500;

    private readonly TrashService _trash;
    private readonly ThumbnailCache _thumbnails;
    private readonly IPluginSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TrashPurgeTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrashPurgeTask"/> class.
    /// </summary>
    /// <param name="trash">The trash.</param>
    /// <param name="thumbnails">The thumbnail cache.</param>
    /// <param name="settings">The plugin settings.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    public TrashPurgeTask(
        TrashService trash,
        ThumbnailCache thumbnails,
        IPluginSettings settings,
        TimeProvider timeProvider,
        ILogger<TrashPurgeTask> logger)
    {
        _trash = trash;
        _thumbnails = thumbnails;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Purge file manager trash";

    /// <inheritdoc />
    public string Key => "FileManagerTrashPurge";

    /// <inheritdoc />
    public string Description => "Permanently deletes items that have been in the file manager trash longer than the configured number of days, and cleans up the thumbnail cache.";

    /// <inheritdoc />
    public string Category => "Maintenance";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _thumbnails.Trim();

        var days = Math.Min(_settings.TrashRetentionDays, MaxRetentionDays);
        if (days > 0)
        {
            var purged = _trash.PurgeExpired(TimeSpan.FromDays(days), _timeProvider.GetUtcNow());
            LogPurged(purged);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks,
        };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} items from the file manager trash")]
    private partial void LogPurged(int count);
}
