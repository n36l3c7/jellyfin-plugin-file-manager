using System;
using Jellyfin.Plugin.FileManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class LibraryScanSchedulerTests : IDisposable
{
    private readonly FakeClock _clock = new();
    private readonly FakeSettings _settings = new();
    private readonly LibraryScanScheduler _scheduler;
    private int _scans;
    private bool _failing;

    public LibraryScanSchedulerTests()
    {
        var manager = FakeLibraryManager.Create(() =>
        {
            _scans++;
            if (_failing)
            {
                throw new InvalidOperationException();
            }
        });
        _scheduler = new LibraryScanScheduler(manager, _settings, _clock, NullLogger<LibraryScanScheduler>.Instance);
    }

    public void Dispose()
    {
        _scheduler.Dispose();
    }

    [Fact]
    public void NotifyChanged_ScansOnceAfterTheLastChange()
    {
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(59));
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, _scans);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _scans);

        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _scans);

        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(2, _scans);
    }

    [Fact]
    public void NotifyChanged_SteadyChanges_DoNotPostponeTheScanForever()
    {
        // A change every 50 seconds never leaves a quiet period.
        for (var elapsed = 0; elapsed < 600; elapsed += 50)
        {
            _scheduler.NotifyChanged();
            Assert.Equal(0, _scans);
            _clock.Advance(TimeSpan.FromSeconds(50));
        }

        Assert.Equal(1, _scans);

        // The next change starts a new delay.
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, _scans);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, _scans);
    }

    [Fact]
    public void ScanNow_RestartsTheMaximumDelay()
    {
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(30));
        _scheduler.ScanNow();
        _clock.Advance(TimeSpan.FromMinutes(20));

        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, _scans);
    }

    [Fact]
    public void NotifyChanged_DoesNothingWhenDisabled()
    {
        _settings.ScanLibraryAfterChanges = false;

        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, _scans);
    }

    [Fact]
    public void NotifyChanged_SurvivesAFailedScan()
    {
        _failing = true;
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(60));
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromSeconds(60));

        Assert.Equal(2, _scans);
    }

    [Fact]
    public void NotifyChanged_AfterDispose_DoesNothing()
    {
        _scheduler.NotifyChanged();
        _scheduler.Dispose();
        _scheduler.NotifyChanged();
        _clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, _scans);
    }

    [Fact]
    public void ScanNow_ReplacesThePendingScanAndIgnoresTheSetting()
    {
        _scheduler.NotifyChanged();
        _settings.ScanLibraryAfterChanges = false;

        _scheduler.ScanNow();
        Assert.Equal(1, _scans);

        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _scans);
    }
}
