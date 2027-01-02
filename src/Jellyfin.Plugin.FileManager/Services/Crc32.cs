using System;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// The checksum zip archives store for each file. The runtime library does not verify it.
/// </summary>
internal static class Crc32
{
    private static readonly uint[] Table = CreateTable();

    /// <summary>
    /// Continues a checksum.
    /// </summary>
    /// <param name="checksum">The checksum of the data so far, zero at the beginning.</param>
    /// <param name="data">The data that follows.</param>
    /// <returns>The checksum including the new data.</returns>
    internal static uint Append(uint checksum, ReadOnlySpan<byte> data)
    {
        var state = ~checksum;
        foreach (var value in data)
        {
            state = Table[(byte)(state ^ value)] ^ (state >> 8);
        }

        return ~state;
    }

    private static uint[] CreateTable()
    {
        const uint Polynomial = 0xEDB88320;

        var table = new uint[256];
        for (var i = 0u; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) == 0 ? value >> 1 : (value >> 1) ^ Polynomial;
            }

            table[i] = value;
        }

        return table;
    }
}
