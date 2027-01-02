using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class OperationStoreTests
{
    private readonly FakeClock _clock = new();
    private readonly OperationStore _store;

    public OperationStoreTests()
    {
        _store = new OperationStore(_clock);
    }

    [Fact]
    public async Task Run_ReportsProgressAndOutcome()
    {
        var id = Guid.NewGuid();

        var result = await _store.RunAsync(
            id,
            OperationKind.Extract,
            (progress, _) =>
            {
                Assert.Equal(new OperationStatus(id.ToString(), OperationKind.Extract, OperationState.Running, 0, null, 0, null, null), _store.Get(id));
                progress!.SetTotals(500_000, 2);
                progress.StartFile("file");
                progress.AddBytes(OperationProgress.ReportInterval - 1);
                Assert.Equal(0, _store.Get(id).BytesDone);
                progress.AddBytes(1);
                Assert.Equal(
                    new OperationStatus(id.ToString(), OperationKind.Extract, OperationState.Running, OperationProgress.ReportInterval, 500_000, 0, 2, "file"),
                    _store.Get(id));
                progress.AddBytes(1);
                progress.FinishItem();
                return Task.FromResult(42);
            },
            Token);

        Assert.Equal(42, result);
        Assert.Equal(
            new OperationStatus(id.ToString(), OperationKind.Extract, OperationState.Completed, OperationProgress.ReportInterval + 1, 500_000, 1, 2, null),
            _store.Get(id));
    }

    [Fact]
    public async Task Run_WithoutIdentifier_IsNotTracked()
    {
        var result = await _store.RunAsync(
            null,
            OperationKind.Copy,
            (progress, token) =>
            {
                Assert.Null(progress);
                Assert.Equal(Token, token);
                return Task.FromResult(1);
            },
            Token);

        Assert.Equal(1, result);
    }

    [Fact]
    public async Task Cancel_EndsTheOperationWithItsOwnError()
    {
        var id = Guid.NewGuid();
        var run = RunUntilCancelledAsync(id, Token);

        _store.Cancel(id);

        Assert.Equal(FileManagerError.Cancelled, (await Assert.ThrowsAsync<FileManagerException>(() => run)).Error);
        Assert.Equal(OperationState.Cancelled, _store.Get(id).State);

        // Too late, but not an error.
        _store.Cancel(id);
    }

    [Fact]
    public async Task ClientGone_CancelsWithoutAnotherError()
    {
        var id = Guid.NewGuid();
        using var client = new CancellationTokenSource();
        var run = RunUntilCancelledAsync(id, client.Token);

        await client.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(OperationState.Cancelled, _store.Get(id).State);
    }

    [Fact]
    public async Task Failure_IsPassedOn()
    {
        var id = Guid.NewGuid();

        await Assert.ThrowsAsync<FileManagerException>(
            () => _store.RunAsync<int>(id, OperationKind.Move, (_, _) => throw new FileManagerException("no"), Token));

        Assert.Equal(OperationState.Failed, _store.Get(id).State);
    }

    [Fact]
    public async Task Cancel_IgnoredByTheOperation_StillCompletes()
    {
        var id = Guid.NewGuid();

        await _store.RunAsync(
            id,
            OperationKind.Move,
            (_, _) =>
            {
                _store.Cancel(id);
                return Task.FromResult(1);
            },
            Token);

        Assert.Equal(OperationState.Completed, _store.Get(id).State);
    }

    [Fact]
    public async Task Identifier_CannotBeReusedUntilItExpires()
    {
        var id = Guid.NewGuid();
        await FinishAsync(id);

        await AssertErrorAsync(FileManagerError.AlreadyExists, () => FinishAsync(id));
        _clock.Now += OperationStore.Lifetime - TimeSpan.FromTicks(1);
        Assert.Equal(OperationState.Completed, _store.Get(id).State);
        _clock.Now += TimeSpan.FromTicks(1);

        AssertUnknown(id);
        await FinishAsync(id);
    }

    [Fact]
    public async Task RunningOperation_NeverExpires()
    {
        var id = Guid.NewGuid();
        var run = RunUntilCancelledAsync(id, Token);

        _clock.Now += TimeSpan.FromDays(1);

        Assert.Equal(OperationState.Running, _store.Get(id).State);
        await AssertErrorAsync(FileManagerError.AlreadyExists, () => FinishAsync(id));
        _store.Cancel(id);
        await Assert.ThrowsAsync<FileManagerException>(() => run);
    }

    [Fact]
    public void UnknownIdentifier_IsNotFound()
    {
        AssertUnknown(Guid.NewGuid());
    }

    [Fact]
    public async Task Capacity_DropsTheOldestFinishedButNeverARunningOperation()
    {
        var running = new List<(Guid Id, Task Run)>();
        for (var i = 0; i < OperationStore.MaxOperations - 2; i++)
        {
            var id = Guid.NewGuid();
            running.Add((id, RunUntilCancelledAsync(id, Token)));
        }

        var older = Guid.NewGuid();
        var newer = Guid.NewGuid();
        await FinishAsync(older);
        _clock.Now += TimeSpan.FromSeconds(1);
        await FinishAsync(newer);

        StartAnother();
        AssertUnknown(older);
        Assert.Equal(OperationState.Completed, _store.Get(newer).State);
        StartAnother();
        AssertUnknown(newer);
        await AssertErrorAsync(FileManagerError.IoError, () => FinishAsync(Guid.NewGuid()));

        foreach (var (id, run) in running)
        {
            Assert.Equal(OperationState.Running, _store.Get(id).State);
            _store.Cancel(id);
            await Assert.ThrowsAsync<FileManagerException>(() => run);
        }

        void StartAnother()
        {
            var id = Guid.NewGuid();
            running.Add((id, RunUntilCancelledAsync(id, Token)));
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task AssertErrorAsync(FileManagerError expected, Func<Task> action)
    {
        Assert.Equal(expected, (await Assert.ThrowsAsync<FileManagerException>(action)).Error);
    }

    private void AssertUnknown(Guid id)
    {
        Assert.Equal(FileManagerError.NotFound, Assert.Throws<FileManagerException>(() => _store.Get(id)).Error);
        Assert.Equal(FileManagerError.NotFound, Assert.Throws<FileManagerException>(() => _store.Cancel(id)).Error);
    }

    private Task<int> FinishAsync(Guid id)
    {
        return _store.RunAsync(id, OperationKind.Copy, (_, _) => Task.FromResult(1), Token);
    }

    private Task<int> RunUntilCancelledAsync(Guid id, CancellationToken cancellationToken)
    {
        return _store.RunAsync(
            id,
            OperationKind.Copy,
            async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return 0;
            },
            cancellationToken);
    }
}
