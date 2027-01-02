using System;
using System.IO;
using System.Text;
using System.Threading;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Reads and saves small UTF-8 text files.
/// </summary>
public sealed class TextFileService
{
    /// <summary>
    /// The largest file that can be edited, in bytes.
    /// </summary>
    internal const int MaxBytes = 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IRootProvider _rootProvider;

    // Two clients that opened the same version must not both save successfully.
    private readonly Lock _saveGate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TextFileService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    public TextFileService(IRootProvider rootProvider)
    {
        _rootProvider = rootProvider;
    }

    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Gets a callback invoked after the new contents were written to a temporary
    /// file, before the original is replaced. Tests use it to interfere.
    /// </summary>
    internal Action? Staged { get; init; }

    /// <summary>
    /// Reads a text file.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The file path relative to the root.</param>
    /// <returns>The file.</returns>
    /// <exception cref="FileManagerException">The file cannot be read, is too large or is not UTF-8 text.</exception>
    public TextFile Read(string rootId, string? path)
    {
        return FileSystemErrors.Run(() =>
        {
            var file = ResolveFile(rootId, path);
            using var stream = SafeFile.OpenRead(file);

            // Taken before reading: if the file changes meanwhile, saving reports a conflict.
            var modified = ModifiedOf(stream);
            var bytes = ReadAll(stream);
            return new TextFile(file.RelativePath, Decode(bytes), modified, bytes.Length);
        });
    }

    /// <summary>
    /// Replaces the contents of an existing text file, keeping its byte order mark,
    /// line endings and Unix permissions. Saving through a link changes the real file.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The file path relative to the root.</param>
    /// <param name="content">The new text.</param>
    /// <param name="expectedModified">The last write time of the version the text is based on.</param>
    /// <returns>The saved file, with the last write time to expect in the next save.</returns>
    /// <exception cref="FileManagerException">The file cannot be saved or was changed meanwhile.</exception>
    public FileEntry Save(string rootId, string? path, string content, DateTimeOffset expectedModified)
    {
        ArgumentNullException.ThrowIfNull(content);

        return FileSystemErrors.Run(() =>
        {
            lock (_saveGate)
            {
                var root = _rootProvider.FindRoot(rootId);
                var file = ResolveFile(rootId, path);
                var staging = file.Parent().Child(EntryOperations.TemporaryName(Path.GetFileName(file.FullPath)));

                // The entry the client named may be a link to the saved file. It is
                // looked up first: once the file is replaced, nothing may fail anymore.
                var requested = PathGuard.ResolveEntry(root, path);
                var name = requested.RelativePath[(requested.RelativePath.LastIndexOf('/') + 1)..];
                var isLink = KnownEntry.Of(requested).IsLink;

                var (modified, size) = Replace(file, staging, content, expectedModified);
                return new FileEntry(name, requested.RelativePath, IsDirectory: false, isLink, size, modified);
            }
        });
    }

    private static DateTimeOffset ModifiedOf(FileStream stream)
    {
        return FileTimes.ModifiedOf(stream.SafeFileHandle);
    }

    private static byte[] ReadAll(FileStream stream)
    {
        if (stream.Length > MaxBytes)
        {
            throw TooLarge();
        }

        // The file may grow while it is being read.
        var buffer = new byte[MaxBytes + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length > MaxBytes ? throw TooLarge() : buffer[..length];
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var text = StrictUtf8.GetString(HasByteOrderMark(bytes) ? bytes[ByteOrderMark.Length..] : bytes);
            return text.Contains('\0', StringComparison.Ordinal) ? throw NotText() : text;
        }
        catch (DecoderFallbackException ex)
        {
            throw NotText(ex);
        }
    }

    // Gives the text the line endings and byte order mark of the existing file.
    // Without any line break to go by, the line endings stay as sent.
    private static byte[] Encode(string content, ReadOnlySpan<byte> existing)
    {
        // Every character takes at least a byte, except that a line break may shrink to one.
        if (content.Length - content.AsSpan().Count("\r\n") > MaxBytes)
        {
            throw TooLarge();
        }

        if (content.Contains('\0', StringComparison.Ordinal))
        {
            throw NotText();
        }

        var text = content;
        if (existing.ContainsAny("\r\n"u8))
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (existing.IndexOf("\r\n"u8) >= 0)
            {
                text = text.Replace("\n", "\r\n", StringComparison.Ordinal);
            }
        }

        try
        {
            byte[] bytes = [.. HasByteOrderMark(existing) ? ByteOrderMark : [], .. StrictUtf8.GetBytes(text)];
            return bytes.Length > MaxBytes ? throw TooLarge() : bytes;
        }
        catch (EncoderFallbackException ex)
        {
            throw NotText(ex);
        }
    }

    private static bool HasByteOrderMark(ReadOnlySpan<byte> bytes)
    {
        return bytes.StartsWith(ByteOrderMark);
    }

    private static void RequireUnchanged(DateTimeOffset modified, DateTimeOffset expected)
    {
        if (modified != expected)
        {
            throw Changed();
        }
    }

    // Last check before the replacement, on the entry itself: a link or a folder
    // that took the place of the file is a change too.
    private static void RequireUnchanged(ResolvedPath file, long length, DateTimeOffset expected)
    {
        var attributes = EntryOperations.RequireAttributes(file);
        var info = new FileInfo(file.FullPath);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.Length != length)
        {
            throw Changed();
        }

        RequireUnchanged(FileTimes.ModifiedOf(info), expected);
    }

    // Times only ever grow, so none comes back after several saves. The clock of a
    // file system can be coarse or behind the time of the previous version.
    // Returns the time of the new version.
    private static DateTime EnsureNewerTime(FileStream staged, ResolvedPath staging, DateTimeOffset previous)
    {
        var step = TimeSpan.FromSeconds(2);
        if (ModifiedOf(staged) <= previous && previous < DateTimeOffset.MaxValue - step)
        {
            FileTimes.SetModified(staged, staging, previous.UtcDateTime + step);
        }

        return ModifiedOf(staged).UtcDateTime;
    }

    private static void RemoveStaging(ResolvedPath staging)
    {
        try
        {
            EntryOperations.DeleteTree(staging);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
        {
            // The error that caused the cleanup is the one worth reporting.
        }
    }

    private static FileManagerException TooLarge()
    {
        return new FileManagerException(FileManagerError.TooLarge, "The file is too large to edit.");
    }

    private static FileManagerException NotText(Exception? innerException = null)
    {
        return new FileManagerException(FileManagerError.Unsupported, "The file is not UTF-8 text.", innerException);
    }

    private static FileManagerException Changed()
    {
        return new FileManagerException(FileManagerError.Modified, "The file was changed after it was opened.");
    }

    private ResolvedPath ResolveFile(string rootId, string? path)
    {
        var file = PathGuard.Resolve(_rootProvider.FindRoot(rootId), path);
        EntryOperations.RequireFile(file);
        return file;
    }

    private (DateTime Modified, long Size) Replace(
        ResolvedPath file,
        ResolvedPath staging,
        string content,
        DateTimeOffset expectedModified)
    {
        long previousLength;
        long size;
        DateTime modified;
        try
        {
            // Closed before the replacement, which Windows refuses for open files.
            using (var input = SafeFile.OpenRead(file))
            {
                RequireUnchanged(ModifiedOf(input), expectedModified);
                var existing = ReadAll(input);
                previousLength = existing.Length;

                // Refuses to overwrite a file that could not have been opened as text.
                _ = Decode(existing);
                var bytes = Encode(content, existing);
                size = bytes.Length;

                using (var output = SafeFile.CreateNew(staging))
                {
                    output.Write(bytes);
                    output.Flush(flushToDisk: true);
                }

                // A file server sets the final time when the file is closed, by its own
                // clock. Only opening the file again is sure to show that time: for a
                // moment, the path still has a provisional one.
                using var staged = SafeFile.OpenRead(staging);
                modified = EnsureNewerTime(staged, staging, expectedModified);
                TransferAccessRights(input, staged);
            }

            Staged?.Invoke();

            PathGuard.VerifyParentUnchanged(file);
            RequireUnchanged(file, previousLength, expectedModified);
            return EntryMover.Replace(staging.FullPath, file.FullPath) == MoveOutcome.Moved
                ? (modified, size)
                : throw new FileManagerException(FileManagerError.IoError, "The file cannot be saved.");
        }
        catch (Exception ex) when (ex is not FileManagerException { Error: FileManagerError.AlreadyExists })
        {
            // If the temporary name was already taken, the entry is not ours to remove.
            RemoveStaging(staging);
            throw;
        }
    }

    private static void TransferAccessRights(FileStream original, FileStream replacement)
    {
        try
        {
            FileAccessRights.Transfer(original.SafeFileHandle, replacement.SafeFileHandle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The new file stays private to the server user.
        }
    }
}
