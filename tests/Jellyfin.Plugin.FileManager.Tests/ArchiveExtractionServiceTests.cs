using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class ArchiveExtractionServiceTests : IDisposable
{
    private const int SymbolicLink = 0xA1FF;
    private const int NamedPipe = 0x11FF;
    private const int Folder = 0x41FF;

    // Offsets inside a record of the archive index.
    private const int IndexFlags = 8;
    private const int IndexMethod = 10;
    private const int IndexLength = 24;

    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FakeSettings _settings = new();
    private readonly ArchiveExtractionService _service;

    public ArchiveExtractionServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        _provider.Roots.Add(new RootFolder { Id = "b", Path = _temp.CreateDirectory("b") });
        _service = new ArchiveExtractionService(_provider, _settings);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public async Task Extract_CreatesTheTree(CompressionLevel level)
    {
        var modified = new DateTimeOffset(new DateTime(2020, 5, 6, 7, 8, 10, DateTimeKind.Local));
        var big = new string('x', 300_000);
        CreateZip("a/x/My film.ZIP", archive =>
        {
            Add(archive, "dir/sub/file.txt", "hello", level, modified);
            Add(archive, "dir/", string.Empty);
            Add(archive, "empty/", string.Empty);
            Add(archive, "back\\slash.txt", "1", level);
            Add(archive, "big", big, level);
        });
        _temp.CreateDirectory("b", "out");

        var result = await ExtractAsync("x/My film.ZIP", "out");

        Assert.Equal(("My film", "out/My film", true), (result.Entry.Name, result.Entry.Path, result.Entry.IsDirectory));
        Assert.Equal(0, result.SkippedLinks);
        Assert.Equal(
            ["back", "back/slash.txt", "big", "dir", "dir/sub", "dir/sub/file.txt", "empty"],
            Tree(_temp.Combine("b", "out", "My film")));
        var file = _temp.Combine("b", "out", "My film", "dir", "sub", "file.txt");
        Assert.Equal("hello", File.ReadAllText(file));
        Assert.Equal(modified.UtcDateTime, File.GetLastWriteTimeUtc(file));
        Assert.Equal(big, File.ReadAllText(_temp.Combine("b", "out", "My film", "big")));
        Assert.Single(Directory.GetFileSystemEntries(_temp.Combine("b", "out")));
    }

    [Fact]
    public async Task Extract_AppliesDefaultPermissionsOnly()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix only.");
        CreateZip("a/x.zip", archive => Add(archive, "dir/file", "1").ExternalAttributes = unchecked((int)0x8FFF0000));
        var reference = _temp.CreateFile("reference/file");

        await ExtractAsync("x.zip");

        Assert.Equal(Permissions.Get(reference), Permissions.Get(_temp.Combine("b", "x", "dir", "file")));
        Assert.Equal(Permissions.Get(_temp.Combine("reference")), Permissions.Get(_temp.Combine("b", "x", "dir")));
        Assert.Equal(Permissions.Get(_temp.Combine("reference")), Permissions.Get(_temp.Combine("b", "x")));
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("dir/../../evil")]
    [InlineData("..\\evil")]
    [InlineData("/evil")]
    [InlineData("\\evil")]
    [InlineData("//server/share/evil")]
    [InlineData("C:/evil")]
    [InlineData("C:\\evil")]
    [InlineData("dir//evil")]
    [InlineData("./evil")]
    [InlineData("/")]
    [InlineData("evil\n")]
    [InlineData("nul\0l")]
    [InlineData("CON")]
    [InlineData("aux.txt")]
    [InlineData("evil.")]
    [InlineData("evil ")]
    [InlineData("dir /evil")]
    public async Task Extract_InvalidName_FailsWithoutATrace(string name)
    {
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "good", "1");
            Add(archive, name, "1");
        });

        var exception = await AssertFailsAsync(FileManagerError.InvalidPath);

        Assert.Equal("The archive contains an invalid path.", exception.Message);
        Assert.Equal(["a", "a/x.zip", "b"], Tree(_temp.Path));
    }

    [Fact]
    public async Task Extract_LinksAndSpecialFiles_AreSkipped()
    {
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "link", "../../outside").ExternalAttributes = SymbolicLink << 16;
            Add(archive, "pipe", string.Empty).ExternalAttributes = NamedPipe << 16;
            Add(archive, "folder", string.Empty).ExternalAttributes = Folder << 16;
            Add(archive, "link/file", "1");
        });

        var result = await ExtractAsync("x.zip");

        Assert.Equal(2, result.SkippedLinks);
        Assert.Equal(["folder", "link", "link/file"], Tree(_temp.Combine("b", "x")));
        Assert.False(File.GetAttributes(_temp.Combine("b", "x", "link")).HasFlag(FileAttributes.ReparsePoint));
    }

    [Theory]
    [InlineData("same", "same")]
    [InlineData("name", "name/file")]
    [InlineData("name/file", "name")]
    [InlineData("name/", "name")]
    public async Task Extract_DuplicateNames_Fail(string first, string second)
    {
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, first, "1");
            Add(archive, second, "2");
        });

        var exception = await AssertFailsAsync(FileManagerError.AlreadyExists);

        Assert.Equal("The archive contains duplicate names.", exception.Message);
    }

    [Theory]
    [InlineData("Name", "name")]
    [InlineData("Dir/a", "dir/b")]
    [InlineData("Name/a", "name")]
    public async Task Extract_NamesDifferingInCase_FailWhereTheyCollide(string first, string second)
    {
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, first, "1");
            Add(archive, second, "2");
        });

        if (File.Exists(_temp.Combine("A", "X.ZIP")))
        {
            await AssertFailsAsync(FileManagerError.AlreadyExists);
        }
        else
        {
            await ExtractAsync("x.zip");
            Assert.Equal(2, Directory.GetFiles(_temp.Combine("b", "x"), "*", SearchOption.AllDirectories).Length);
        }
    }

    [Fact]
    public async Task Extract_ExistingFolder_FailsOrPicksAFreeName()
    {
        CreateZip("a/x.1.zip", archive => Add(archive, "file", "new"));
        _temp.CreateFile("b/x.1/file", "old");

        var exception = await Assert.ThrowsAsync<FileManagerException>(() => ExtractAsync("x.1.zip"));
        Assert.Equal(FileManagerError.AlreadyExists, exception.Error);

        var result = await ExtractAsync("x.1.zip", keepBoth: true);
        Assert.Equal("x.1 (1)", result.Entry.Name);
        Assert.Equal("old", File.ReadAllText(_temp.Combine("b", "x.1", "file")));
        Assert.Equal("new", File.ReadAllText(_temp.Combine("b", "x.1 (1)", "file")));
    }

    [Theory]
    [InlineData("film.rar", FileManagerError.Unsupported)]
    [InlineData("garbage.zip", FileManagerError.Unsupported)]
    [InlineData("empty.zip", FileManagerError.Unsupported)]
    [InlineData("folder.zip", FileManagerError.NotAFile)]
    [InlineData("gone.zip", FileManagerError.NotFound)]
    [InlineData(".zip", FileManagerError.InvalidName)]
    [InlineData(".trash.zip", FileManagerError.InvalidName)]
    [InlineData("...zip", FileManagerError.InvalidName)]
    public async Task Extract_UnusableArchive_Fails(string name, FileManagerError expected)
    {
        _temp.CreateFile("a/film.rar", "Rar!");
        _temp.CreateFile("a/garbage.zip", "this is not an archive");
        _temp.CreateFile("a/empty.zip");
        _temp.CreateDirectory("a", "folder.zip");
        CreateZip("a/.zip", archive => Add(archive, "file", "1"));
        CreateZip("a/.trash.zip", archive => Add(archive, "file", "1"));
        CreateZip("a/...zip", archive => Add(archive, "file", "1"));

        var exception = await Assert.ThrowsAsync<FileManagerException>(() => ExtractAsync(name));

        Assert.Equal(expected, exception.Error);
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b")));
    }

    [Fact]
    public async Task Extract_ArchiveWithoutEntries_CreatesAnEmptyFolder()
    {
        CreateZip("a/x.zip", _ => { });

        await ExtractAsync("x.zip");

        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b", "x")));
    }

    [Theory]
    [InlineData(IndexFlags, 1)]
    [InlineData(IndexMethod, 99)]
    [InlineData(IndexLength, 2)]
    [InlineData(IndexLength, 200)]
    public async Task Extract_EncryptedUnsupportedOrWrongSize_Fails(int offset, byte value)
    {
        var path = CreateZip("a/x.zip", archive =>
        {
            Add(archive, "a", "first");
            Add(archive, "b", "hello");
        });
        PatchLastIndexRecord(path, offset, value);

        await AssertFailsAsync(FileManagerError.Unsupported);
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public async Task Extract_DamagedContents_Fail(CompressionLevel level)
    {
        var path = CreateZip("a/x.zip", archive => Add(archive, "a", "hello hello hello hello", level));
        var bytes = File.ReadAllBytes(path);
        bytes[33] ^= 1;
        File.WriteAllBytes(path, bytes);

        await AssertFailsAsync(FileManagerError.Unsupported);
    }

    [Fact]
    public async Task Extract_RandomDamage_NeverEscapesAsAnotherError()
    {
        var path = CreateZip("a/x.zip", archive =>
        {
            Add(archive, "dir/a", "hello hello hello hello");
            Add(archive, "b", "hello", CompressionLevel.NoCompression);
        });
        var original = File.ReadAllBytes(path);
        var random = new Random(1);
        for (var i = 0; i < 400; i++)
        {
            var bytes = (byte[])original.Clone();
            for (var changes = random.Next(1, 4); changes > 0; changes--)
            {
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            }

            File.WriteAllBytes(path, i % 10 == 0 ? bytes[..random.Next(bytes.Length)] : bytes);
            try
            {
                await ExtractAsync("x.zip");
                Directory.Delete(_temp.Combine("b", "x"), recursive: true);
            }
            catch (FileManagerException)
            {
            }

            Assert.Equal(["a", "a/x.zip", "b"], Tree(_temp.Path));
        }
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(9, false)]
    [InlineData(0, true)]
    public async Task Extract_SizeLimit_CountsAllFiles(long limit, bool accepted)
    {
        _settings.MaxExtractSizeBytes = limit;
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "a", "12345");
            Add(archive, "b", "12345");
        });

        if (accepted)
        {
            await ExtractAsync("x.zip");
        }
        else
        {
            await AssertFailsAsync(FileManagerError.TooLarge);
        }
    }

    [Fact]
    public async Task Extract_UnderstatedSize_DoesNotEvadeTheLimit()
    {
        _settings.MaxExtractSizeBytes = 1000;
        var path = CreateZip("a/x.zip", archive => Add(archive, "a", new string('x', 1_000_000), CompressionLevel.NoCompression));
        PatchLastIndexRecord(path, IndexLength, 1, 0, 0, 0);

        // Some versions of the runtime library notice the contradiction themselves.
        var exception = await Assert.ThrowsAsync<FileManagerException>(() => ExtractAsync("x.zip"));
        Assert.True(exception.Error is FileManagerError.TooLarge or FileManagerError.Unsupported);
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b")));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(3, false)]
    public async Task Extract_ItemLimit_CountsImpliedFolders(int limit, bool accepted)
    {
        var service = new ArchiveExtractionService(_provider, _settings) { ItemLimit = limit };
        CreateZip("a/x.zip", archive => Add(archive, "1/2/3/file", "1"));

        if (accepted)
        {
            await ExtractAsync("x.zip", service: service);
        }
        else
        {
            await AssertFailsAsync(FileManagerError.TooLarge, service);
        }
    }

    [Fact]
    public async Task Extract_ItemLimit_CountsEntries()
    {
        var service = new ArchiveExtractionService(_provider, _settings) { ItemLimit = 1 };
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "1", "1");
            Add(archive, "2", "1");
        });

        await AssertFailsAsync(FileManagerError.TooLarge, service);
    }

    [Theory]
    [InlineData(13, true)]
    [InlineData(12, false)]
    public async Task Extract_PathCharacters_AreLimited(int limit, bool accepted)
    {
        // Created: /1, /1/2 and /1/2/33.
        var service = new ArchiveExtractionService(_provider, _settings) { PathCharacterLimit = limit };
        CreateZip("a/x.zip", archive => Add(archive, "1/2/33", "1"));

        if (accepted)
        {
            await ExtractAsync("x.zip", service: service);
        }
        else
        {
            await AssertFailsAsync(FileManagerError.TooLarge, service);
        }
    }

    [Theory]
    [InlineData("d/")]
    [InlineData("d\\")]
    [InlineData("/")]
    public async Task Extract_TooManySegments_FailsBeforeWriting(string part)
    {
        var service = new ArchiveExtractionService(_provider, _settings) { FileExtracted = _ => Assert.Fail("Extracted.") };
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "good", "1");
            Add(archive, string.Concat(Enumerable.Repeat(part, EntryOperations.MaxDepth)) + "file", "1");
        });

        await AssertFailsAsync(FileManagerError.InvalidPath, service);
    }

    [Fact]
    public async Task Extract_OverlappingEntries_FailBeforeWriting()
    {
        // Every record of the index refers to the same data.
        const byte Count = 5;
        var path = CreateZip("a/x.zip", archive => Add(archive, "0", new string('x', 1000), CompressionLevel.NoCompression));
        var bytes = File.ReadAllBytes(path);
        var index = bytes.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        var end = bytes.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        var record = bytes[index..end];
        var trailer = bytes[end..];
        trailer[8] = trailer[10] = Count;
        BinaryPrimitives.WriteInt32LittleEndian(trailer.AsSpan(12), Count * record.Length);
        using (var file = File.Create(path))
        {
            file.Write(bytes.AsSpan(0, index));
            for (var i = 0; i < Count; i++)
            {
                record[46] = (byte)('0' + i);
                file.Write(record);
            }

            file.Write(trailer);
        }

        var service = new ArchiveExtractionService(_provider, _settings) { FileExtracted = _ => Assert.Fail("Extracted.") };
        var exception = await AssertFailsAsync(FileManagerError.Unsupported, service);

        Assert.Equal("The archive is damaged.", exception.Message);
    }

    [Fact]
    public async Task Extract_TooDeep_FailsAndCleansUp()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Deep folder trees are too slow on Windows.");
        var deepest = string.Concat(Enumerable.Repeat("d/", EntryOperations.MaxDepth - 1));
        CreateZip("a/x.zip", archive => Add(archive, deepest + "file", "1"));
        await ExtractAsync("x.zip");
        Directory.Delete(_temp.Combine("b", "x"), recursive: true);

        CreateZip("a/x.zip", archive => Add(archive, deepest + "d/file", "1"));
        await AssertFailsAsync(FileManagerError.InvalidPath);
    }

    [Fact]
    public async Task Extract_Cancelled_RemovesWhatWasWritten()
    {
        using var cancellation = new CancellationTokenSource();
        string[] staged = [];
        var service = new ArchiveExtractionService(_provider, _settings)
        {
            FileExtracted = _ =>
            {
                staged = Directory.GetFileSystemEntries(_temp.Combine("b"));
                cancellation.Cancel();
            },
        };
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "1", "1");
            Add(archive, "2", "1");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ExtractAsync("a", "x.zip", "b", null, false, cancellation.Token));

        Assert.Matches("^\\.x\\.[0-9a-f]{32}\\.part$", Path.GetFileName(Assert.Single(staged)));
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b")));
    }

    [Fact]
    public async Task Extract_FolderReplacedByLink_WritesAndDeletesNothingOutside()
    {
        _temp.CreateFile("outside/precious", "1");
        var service = new ArchiveExtractionService(_provider, _settings)
        {
            FileExtracted = file =>
            {
                var folder = Path.GetDirectoryName(file.FullPath)!;
                Directory.Delete(folder, recursive: true);
                Links.Directory(folder, _temp.Combine("outside"));
            },
        };
        CreateZip("a/x.zip", archive =>
        {
            Add(archive, "dir/1", "1");
            Add(archive, "dir/2", "1");
        });

        await AssertFailsAsync(FileManagerError.OutsideRoot, service);

        Assert.Equal(["precious"], Tree(_temp.Combine("outside")).Where(path => new FileInfo(_temp.Combine("outside", path)).Length > 0));
        Assert.Equal("1", File.ReadAllText(_temp.Combine("outside", "precious")));
    }

    [Fact]
    public async Task Extract_TemporaryNameTaken_IsNotCleanedUp()
    {
        _temp.CreateFile("b/taken/file");
        var service = new ArchiveExtractionService(_provider, _settings) { TemporaryNamer = _ => "taken" };
        CreateZip("a/x.zip", archive => Add(archive, "1", "1"));

        await Assert.ThrowsAsync<FileManagerException>(() => ExtractAsync("x.zip", service: service));

        Assert.True(File.Exists(_temp.Combine("b", "taken", "file")));
    }

    [Fact]
    public async Task Extract_HugeIndex_IsNotLoaded()
    {
        // An index that claims to go on for far longer than any accepted archive.
        var record = new byte[46 + 60_000];
        "PK\u0001\u0002"u8.CopyTo(record);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(32), 59_999);
        record[46] = (byte)'a';
        const int Count = 1000;
        var end = new byte[22];
        "PK\u0005\u0006"u8.CopyTo(end);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), Count);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), Count);
        BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(12), Count * record.Length);
        using (var file = File.Create(_temp.Combine("a", "x.zip")))
        {
            for (var i = 0; i < Count; i++)
            {
                file.Write(record);
            }

            file.Write(end);
        }

        await AssertFailsAsync(FileManagerError.TooLarge);
    }

    [Theory]
    [InlineData("", 0u)]
    [InlineData("123456789", 0xCBF43926u)]
    public void Crc32_MatchesTheReferenceValue(string text, uint expected)
    {
        var bytes = Encoding.ASCII.GetBytes(text);

        Assert.Equal(expected, Crc32.Append(0, bytes));
        Assert.Equal(expected, Crc32.Append(Crc32.Append(0, bytes.AsSpan(0, bytes.Length / 2)), bytes.AsSpan(bytes.Length / 2)));
    }

    private async Task<FileManagerException> AssertFailsAsync(FileManagerError expected, ArchiveExtractionService? service = null)
    {
        var exception = await Assert.ThrowsAsync<FileManagerException>(() => ExtractAsync("x.zip", service: service));

        Assert.Equal(expected, exception.Error);
        Assert.DoesNotContain(_temp.Path, exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b")));
        return exception;
    }

    private Task<TransferResult> ExtractAsync(
        string path,
        string? destination = null,
        bool keepBoth = false,
        ArchiveExtractionService? service = null)
    {
        return (service ?? _service).ExtractAsync("a", path, "b", destination, keepBoth, TestContext.Current.CancellationToken);
    }

    private string CreateZip(string relativePath, Action<ZipArchive> fill)
    {
        var path = _temp.CreateFile(relativePath);
        using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        fill(archive);
        return path;
    }

    private static ZipArchiveEntry Add(
        ZipArchive archive,
        string name,
        string content,
        CompressionLevel level = CompressionLevel.Optimal,
        DateTimeOffset? modified = null)
    {
        var entry = archive.CreateEntry(name, level);
        entry.ExternalAttributes = 0;
        entry.LastWriteTime = modified ?? new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = new StreamWriter(entry.Open());
        stream.Write(content);
        return entry;
    }

    private static void PatchLastIndexRecord(string path, int offset, params byte[] values)
    {
        var bytes = File.ReadAllBytes(path);
        var record = bytes.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        values.CopyTo(bytes, record + offset);
        File.WriteAllBytes(path, bytes);
    }

    private static IEnumerable<string> Tree(string path)
    {
        return Directory.GetFileSystemEntries(path, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(path, entry).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);
    }
}
