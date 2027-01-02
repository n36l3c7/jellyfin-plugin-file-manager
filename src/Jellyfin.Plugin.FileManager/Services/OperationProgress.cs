using System.Threading;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// The counters of a running operation. One operation writes them while any number
/// of requests read them, so they are published without a lock.
/// </summary>
public sealed class OperationProgress
{
    /// <summary>
    /// The number of bytes collected before they are published.
    /// </summary>
    internal const int ReportInterval = 256 * 1024;

    private const int Unknown = -1;

    // Only used by the operation itself.
    private long _unreportedBytes;

    private long _bytesDone;
    private long _bytesTotal = Unknown;
    private int _itemsDone;
    private int _itemsTotal = Unknown;
    private volatile string? _currentName;

    /// <summary>
    /// Gets the number of bytes written so far.
    /// </summary>
    internal long BytesDone => Volatile.Read(ref _bytesDone);

    /// <summary>
    /// Gets the number of bytes to write, or null if unknown.
    /// </summary>
    internal long? BytesTotal => Volatile.Read(ref _bytesTotal) is >= 0 and var total ? total : null;

    /// <summary>
    /// Gets the number of finished files and folders.
    /// </summary>
    internal int ItemsDone => Volatile.Read(ref _itemsDone);

    /// <summary>
    /// Gets the number of files and folders, or null if unknown.
    /// </summary>
    internal int? ItemsTotal => Volatile.Read(ref _itemsTotal) is >= 0 and var total ? total : null;

    /// <summary>
    /// Gets the name of the file being written, if any.
    /// </summary>
    internal string? CurrentName => _currentName;

    /// <summary>
    /// Announces how much there is to do.
    /// </summary>
    /// <param name="bytes">The number of bytes.</param>
    /// <param name="items">The number of files and folders.</param>
    internal void SetTotals(long bytes, int items)
    {
        Volatile.Write(ref _bytesTotal, bytes);
        Volatile.Write(ref _itemsTotal, items);
    }

    /// <summary>
    /// Announces the next file.
    /// </summary>
    /// <param name="name">The name of the file, without its folder.</param>
    internal void StartFile(string name)
    {
        _currentName = name;
    }

    /// <summary>
    /// Counts bytes that were written.
    /// </summary>
    /// <param name="count">The number of bytes.</param>
    internal void AddBytes(int count)
    {
        _unreportedBytes += count;
        if (_unreportedBytes >= ReportInterval)
        {
            PublishBytes();
        }
    }

    /// <summary>
    /// Counts a finished file or folder.
    /// </summary>
    internal void FinishItem()
    {
        PublishBytes();
        Volatile.Write(ref _itemsDone, _itemsDone + 1);
    }

    private void PublishBytes()
    {
        if (_unreportedBytes > 0)
        {
            Volatile.Write(ref _bytesDone, _bytesDone + _unreportedBytes);
            _unreportedBytes = 0;
        }
    }
}
