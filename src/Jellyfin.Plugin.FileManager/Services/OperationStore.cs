using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Tracks long-running operations under identifiers chosen by the client, so that
/// other requests can follow and cancel them.
/// </summary>
public sealed class OperationStore
{
    /// <summary>
    /// How long the outcome of an operation stays readable.
    /// </summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The number of operations kept before the oldest finished ones are dropped.
    /// </summary>
    internal const int MaxOperations = 100;

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Operation> _operations = [];
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationStore"/> class.
    /// </summary>
    /// <param name="timeProvider">The clock used for expiry.</param>
    public OperationStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Runs an operation and tracks it if it has an identifier.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="id">The identifier, or null to run the operation untracked.</param>
    /// <param name="kind">What the operation does.</param>
    /// <param name="run">The operation. It receives its progress, if tracked, and the token that cancels it.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The result of the operation.</returns>
    /// <exception cref="FileManagerException">The identifier is in use, too many operations are running, or the operation failed or was cancelled through the store.</exception>
    public async Task<T> RunAsync<T>(
        Guid? id,
        OperationKind kind,
        Func<OperationProgress?, CancellationToken, Task<T>> run,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (id is not { } key)
        {
            return await run(null, cancellationToken).ConfigureAwait(false);
        }

        var operation = Add(key, kind);
        var state = OperationState.Failed;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, operation.Cancellation.Token);
            try
            {
                var result = await run(operation.Progress, linked.Token).ConfigureAwait(false);
                state = OperationState.Completed;
                return result;
            }
            catch (OperationCanceledException ex) when (linked.IsCancellationRequested)
            {
                state = OperationState.Cancelled;
                if (operation.Cancellation.IsCancellationRequested)
                {
                    throw new FileManagerException(FileManagerError.Cancelled, "The operation was cancelled.", ex);
                }

                throw;
            }
        }
        finally
        {
            lock (_gate)
            {
                operation.State = state;
                operation.Finished = _timeProvider.GetUtcNow();
            }
        }
    }

    /// <summary>
    /// Reads the progress of an operation.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The progress.</returns>
    /// <exception cref="FileManagerException">The operation is unknown or ended too long ago.</exception>
    public OperationStatus Get(Guid id)
    {
        lock (_gate)
        {
            var operation = Find(id);
            var progress = operation.Progress;
            return new OperationStatus(
                id.ToString(),
                operation.Kind,
                operation.State,
                progress.BytesDone,
                progress.BytesTotal,
                progress.ItemsDone,
                progress.ItemsTotal,
                operation.State == OperationState.Running ? progress.CurrentName : null);
        }
    }

    /// <summary>
    /// Requests the cancellation of an operation. Does nothing if it already ended.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <exception cref="FileManagerException">The operation is unknown or ended too long ago.</exception>
    public void Cancel(Guid id)
    {
        Operation operation;
        lock (_gate)
        {
            operation = Find(id);
        }

        // Outside the lock, because this can run parts of the operation.
        operation.Cancellation.Cancel();
    }

    private Operation Add(Guid id, OperationKind kind)
    {
        lock (_gate)
        {
            foreach (var expired in _operations.Where(pair => IsExpired(pair.Value)).Select(pair => pair.Key).ToList())
            {
                _operations.Remove(expired);
            }

            if (_operations.ContainsKey(id))
            {
                throw new FileManagerException(FileManagerError.AlreadyExists, "The operation identifier is already in use.");
            }

            if (_operations.Count >= MaxOperations)
            {
                var finished = _operations.Where(pair => pair.Value.Finished is not null).ToList();
                if (finished.Count == 0)
                {
                    throw new FileManagerException(FileManagerError.IoError, "Too many operations are running. Try again later.");
                }

                _operations.Remove(finished.MinBy(pair => pair.Value.Finished).Key);
            }

            var operation = new Operation(kind);
            _operations.Add(id, operation);
            return operation;
        }
    }

    private Operation Find(Guid id)
    {
        return _operations.TryGetValue(id, out var operation) && !IsExpired(operation)
            ? operation
            : throw new FileManagerException(FileManagerError.NotFound, "The operation is unknown or ended a while ago.");
    }

    private bool IsExpired(Operation operation)
    {
        return operation.Finished + Lifetime <= _timeProvider.GetUtcNow();
    }

    private sealed class Operation(OperationKind kind)
    {
        public OperationKind Kind { get; } = kind;

        public OperationProgress Progress { get; } = new();

        // Never disposed: it has no timer, and a late request may still cancel it.
        public CancellationTokenSource Cancellation { get; } = new();

        public OperationState State { get; set; }

        public DateTimeOffset? Finished { get; set; }
    }
}
