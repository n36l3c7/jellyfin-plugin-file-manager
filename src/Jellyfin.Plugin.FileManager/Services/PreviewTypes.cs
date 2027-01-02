using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// The file types that may be shown in the browser. Nothing that can carry
/// scripts, such as HTML or SVG, belongs here: it would run with the origin of the server.
/// </summary>
internal static class PreviewTypes
{
    private const int MaxLeadingBytes = 4096;

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".avif"] = "image/avif",
        [".mp4"] = "video/mp4",
        [".m4v"] = "video/mp4",
        [".webm"] = "video/webm",
        [".mkv"] = "video/x-matroska",
        [".mov"] = "video/quicktime",
        [".mp3"] = "audio/mpeg",
        [".flac"] = "audio/flac",
        [".ogg"] = "audio/ogg",
        [".oga"] = "audio/ogg",
        [".opus"] = "audio/ogg",
        [".m4a"] = "audio/mp4",
        [".wav"] = "audio/wav",
        [".aac"] = "audio/aac",
    };

    /// <summary>
    /// Finds the content type to show a file with.
    /// </summary>
    /// <param name="path">The file name or path.</param>
    /// <returns>The content type, or null if the file must not be shown.</returns>
    internal static string? Find(string path)
    {
        return ContentTypes.GetValueOrDefault(Path.GetExtension(path));
    }

    /// <summary>
    /// Checks whether a file is a streaming playlist, whatever its name says. A
    /// player would fetch the addresses listed in it on behalf of the viewer.
    /// </summary>
    /// <param name="file">The open file. Its position does not change.</param>
    /// <returns><c>true</c> if the file must not be shown.</returns>
    internal static bool IsPlaylist(SafeFileHandle file)
    {
        var buffer = new byte[MaxLeadingBytes];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = RandomAccess.Read(file, buffer.AsSpan(length), length)) > 0)
        {
            length += read;
        }

        ReadOnlySpan<byte> start = buffer.AsSpan(0, length);
        if (start.StartsWith("\uFEFF"u8))
        {
            start = start["\uFEFF"u8.Length..];
        }

        start = start.TrimStart(" \t\r\n\v\f"u8);

        // No media file starts with this much white space, so it is hiding something.
        return start.StartsWith("#EXTM3U"u8) || (start.Length < "#EXTM3U"u8.Length && length == buffer.Length);
    }
}
