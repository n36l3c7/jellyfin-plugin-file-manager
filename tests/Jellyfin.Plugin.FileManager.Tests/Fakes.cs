using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

internal sealed class FakeRootProvider : IRootProvider
{
    public List<RootFolder> Roots { get; } = [];

    public IReadOnlyList<RootFolder> GetRoots() => Roots;
}

internal sealed class FakeSettings : IPluginSettings
{
    public int TrashRetentionDays { get; set; }

    public long MaxUploadSizeBytes { get; set; }

    public long MaxExtractSizeBytes { get; set; }

    public bool ScanLibraryAfterChanges { get; set; } = true;
}

internal sealed class FakeClock : TimeProvider
{
    private readonly List<FakeTimer> _timers = [];

    public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Gets or sets how much time passes each time the clock is read.
    /// </summary>
    public TimeSpan Step { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => Now;

    public override long GetTimestamp()
    {
        Now += Step;
        return Now.Ticks;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan time)
    {
        Now += time;
        _timers.ForEach(timer => timer.Fire());
    }

    private sealed class FakeTimer(FakeClock clock, Action callback) : ITimer
    {
        private DateTimeOffset? _due;
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _due = _disposed || dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            return !_disposed;
        }

        public void Fire()
        {
            if (_due <= clock.Now)
            {
                _due = null;
                callback();
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _due = null;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A library manager that only knows how to queue a scan.
/// </summary>
public class FakeLibraryManager : DispatchProxy
{
    private Action _queue = () => { };

    public static ILibraryManager Create(Action queue)
    {
        var manager = Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)manager)._queue = queue;
        return manager;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Assert.Equal(nameof(ILibraryManager.QueueLibraryScan), targetMethod?.Name);
        _queue();
        return null;
    }
}
