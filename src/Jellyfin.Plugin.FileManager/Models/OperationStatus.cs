using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// What a long-running operation does.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<OperationKind>))]
public enum OperationKind
{
    /// <summary>A file or folder is copied.</summary>
    Copy,

    /// <summary>A file or folder is moved.</summary>
    Move,

    /// <summary>An archive is extracted.</summary>
    Extract,
}

/// <summary>
/// How far a long-running operation got.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<OperationState>))]
public enum OperationState
{
    /// <summary>The operation has not ended yet.</summary>
    Running,

    /// <summary>The operation succeeded.</summary>
    Completed,

    /// <summary>The operation failed.</summary>
    Failed,

    /// <summary>The operation was cancelled, or the client that started it disconnected.</summary>
    Cancelled,
}

/// <summary>
/// The progress of a long-running operation.
/// </summary>
/// <param name="Id">The identifier chosen by the client.</param>
/// <param name="Kind">What the operation does.</param>
/// <param name="State">How far the operation got.</param>
/// <param name="BytesDone">The number of bytes written so far.</param>
/// <param name="BytesTotal">The number of bytes to write, or null if unknown.</param>
/// <param name="ItemsDone">The number of finished files and folders.</param>
/// <param name="ItemsTotal">The number of files and folders, or null if unknown.</param>
/// <param name="CurrentName">The name of the file being written, if any. Never a path.</param>
public sealed record OperationStatus(
    string Id,
    OperationKind Kind,
    OperationState State,
    long BytesDone,
    long? BytesTotal,
    int ItemsDone,
    int? ItemsTotal,
    string? CurrentName);
