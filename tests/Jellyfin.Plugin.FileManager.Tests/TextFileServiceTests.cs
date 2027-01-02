using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class TextFileServiceTests : IDisposable
{
    private const string Mark = "\uFEFF";

    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly TextFileService _service;

    public TextFileServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "media", Path = _temp.CreateDirectory("root") });
        _service = new TextFileService(_provider);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("a\r\nb\nc", "a\r\nb\nc")]
    [InlineData("\u00E8 \u65E5 \U0001F600", "\u00E8 \u65E5 \U0001F600")]
    [InlineData(Mark + "text", "text")]
    public void Read_ReturnsTextWithOriginalLineEndings(string stored, string expected)
    {
        var bytes = Write("dir/file.txt", stored);

        var file = _service.Read("media", "/dir//file.txt");

        Assert.Equal(("dir/file.txt", expected, bytes.LongLength), (file.Path, file.Content, file.Size));
        Assert.Equal(File.GetLastWriteTimeUtc(InRoot("dir/file.txt")), file.Modified.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, file.Modified.Offset);
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0xFF })]
    [InlineData(new byte[] { 0xC3 })]
    [InlineData(new byte[] { 0xC0, 0x80 })]
    [InlineData(new byte[] { 0x61, 0x00, 0x62 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0x00 })]
    public void NotUtf8Text_IsNeitherReadNorReplaced(byte[] bytes)
    {
        File.WriteAllBytes(InRoot("file"), bytes);

        AssertError(FileManagerError.Unsupported, () => _service.Read("media", "file"));
        AssertError(FileManagerError.Unsupported, () => _service.Save("media", "file", "x", ModifiedOf("file")));
        Assert.Equal(bytes, File.ReadAllBytes(InRoot("file")));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void SizeLimit_AppliesToReadingAndSaving()
    {
        var largest = new string('a', TextFileService.MaxBytes);
        Write("largest", largest);
        Write("larger", largest + "a");
        Write("crlf", "\r\n");

        Assert.Equal(TextFileService.MaxBytes, _service.Read("media", "largest").Size);
        AssertError(FileManagerError.TooLarge, () => _service.Read("media", "larger"));
        AssertError(FileManagerError.TooLarge, () => _service.Save("media", "largest", largest + "a", ModifiedOf("largest")));

        // The limit counts the bytes that would be written.
        AssertError(FileManagerError.TooLarge, () => _service.Save("media", "crlf", largest[1..] + "\n", ModifiedOf("crlf")));
        AssertError(
            FileManagerError.TooLarge,
            () => _service.Save("media", "largest", new string('\u00E8', (TextFileService.MaxBytes / 2) + 1), ModifiedOf("largest")));
        _service.Save("media", "largest", largest, ModifiedOf("largest"));

        // Twice as many characters as allowed bytes, but they shrink to fit.
        Write("lf", "\n");
        var lines = string.Concat(Enumerable.Repeat("\r\n", TextFileService.MaxBytes));
        Assert.Equal(TextFileService.MaxBytes, _service.Save("media", "lf", lines, ModifiedOf("lf")).Size);
        AssertError(FileManagerError.TooLarge, () => _service.Save("media", "lf", lines + "a", ModifiedOf("lf")));
        AssertNoTemporaryFiles();
    }

    [Theory]
    [InlineData("missing", FileManagerError.NotFound)]
    [InlineData("dir", FileManagerError.NotAFile)]
    [InlineData("", FileManagerError.NotAFile)]
    [InlineData("../file", FileManagerError.InvalidPath)]
    [InlineData(".trash/file", FileManagerError.InvalidPath)]
    public void Path_Rejected(string path, FileManagerError expected)
    {
        _temp.CreateDirectory("root", "dir");

        AssertError(expected, () => _service.Read("media", path));
        AssertError(expected, () => _service.Save("media", path, "x", DateTimeOffset.UnixEpoch));
        Assert.False(File.Exists(InRoot("missing")));
    }

    [Fact]
    public async Task NamedPipe_IsRefusedWithoutBlocking()
    {
        NamedPipes.Create(InRoot("pipe"));

        await Task.Run(
            () =>
            {
                AssertError(FileManagerError.NotAFile, () => _service.Read("media", "pipe"));
                AssertError(FileManagerError.NotAFile, () => _service.Save("media", "pipe", "x", DateTimeOffset.UnixEpoch));
            },
            TestContext.Current.CancellationToken).WaitAsync(NamedPipes.Timeout, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("old\n", "a\nb", "a\nb")]
    [InlineData("old\n", "a\r\nb\rc", "a\nb\nc")]
    [InlineData("old", "a\r\nb\nc\r\n", "a\r\nb\nc\r\n")]
    [InlineData("", "a\r\nb", "a\r\nb")]
    [InlineData("old\r\n", "a\nb\r\nc", "a\r\nb\r\nc")]
    [InlineData("x\ny\r\n", "a\nb", "a\r\nb")]
    [InlineData(Mark + "old\r\n", "a\n", Mark + "a\r\n")]
    [InlineData(Mark + "old", "", Mark)]
    [InlineData("old", "", "")]
    [InlineData("old", "\u00E8 \U0001F600", "\u00E8 \U0001F600")]
    public void Save_KeepsByteOrderMarkAndLineEndings(string stored, string content, string expected)
    {
        Write("dir/file", stored);

        var entry = _service.Save("media", "dir/file", content, ModifiedOf("dir/file"));

        Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(InRoot("dir/file")));
        Assert.Equal(("file", "dir/file", false), (entry.Name, entry.Path, entry.IsDirectory));
        Assert.Equal(Encoding.UTF8.GetByteCount(expected), entry.Size);
        Assert.Equal(ModifiedOf("dir/file").UtcDateTime, entry.Modified);
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void Save_ContentThatIsNotText_Throws()
    {
        // Not inline data: attributes cannot hold half a surrogate pair.
        Write("file", "old");

        AssertError(FileManagerError.Unsupported, () => _service.Save("media", "file", "a\0b", ModifiedOf("file")));
        AssertError(FileManagerError.Unsupported, () => _service.Save("media", "file", "a\uD800", ModifiedOf("file")));
        AssertUntouched("old");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Save_WithAnotherModificationTime_Throws(int ticks)
    {
        Write("file", "old");

        AssertError(
            FileManagerError.Modified,
            () => _service.Save("media", "file", "new", ModifiedOf("file").AddTicks(ticks)));
        AssertUntouched("old");
    }

    [Fact]
    public void Save_RepeatedQuickly_AlwaysInvalidatesThePreviousVersion()
    {
        Write("file", "0");
        var modified = _service.Read("media", "file").Modified;
        for (var i = 1; i <= 30; i++)
        {
            var saved = _service.Save("media", "file", "v" + i, modified);

            AssertError(FileManagerError.Modified, () => _service.Save("media", "file", "stale", modified));
            modified = saved.Modified;
        }

        Assert.Equal("v30", _service.Read("media", "file").Content);
    }

    [Fact]
    public void Save_OverAVersionFromTheFuture_KeepsIncreasingTheTime()
    {
        // With a clock behind, a later save must not get a time seen before.
        Write("file", "old");
        File.SetLastWriteTimeUtc(InRoot("file"), DateTime.UtcNow.AddSeconds(3));
        var opened = ModifiedOf("file");

        var first = _service.Save("media", "file", "1", opened);
        var second = _service.Save("media", "file", "2", first.Modified);

        Assert.True(opened.UtcDateTime < first.Modified && first.Modified < second.Modified);
        AssertError(FileManagerError.Modified, () => _service.Save("media", "file", "stale", opened));
        AssertError(FileManagerError.Modified, () => _service.Save("media", "file", "stale", first.Modified));
        AssertUntouched("2");
    }

    [Fact]
    public void ModificationTime_SurvivesJson()
    {
        Write("file", "old");
        File.SetLastWriteTimeUtc(InRoot("file"), new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567));
        var json = JsonSerializer.Serialize(_service.Read("media", "file"));
        var first = JsonSerializer.Deserialize<TextFile>(json)!;

        var saved = JsonSerializer.Deserialize<FileEntry>(JsonSerializer.Serialize(_service.Save("media", "file", "1", first.Modified)))!;

        _service.Save("media", "file", "2", saved.Modified);
    }

    [Fact]
    public async Task Save_Concurrently_OnlyOneSucceeds()
    {
        Write("file", "old");
        var modified = ModifiedOf("file");

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            try
            {
                _service.Save("media", "file", "new" + i, modified);
                return (FileManagerError?)null;
            }
            catch (FileManagerException ex)
            {
                return ex.Error;
            }
        })));

        Assert.Single(results, error => error is null);
        Assert.Equal(7, results.Count(error => error == FileManagerError.Modified));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void Save_ChangedWhileStaging_ThrowsAndKeepsTheOtherVersion()
    {
        Write("file", "old");
        var service = new TextFileService(_provider)
        {
            Staged = () =>
            {
                Write("file", "other");
                File.SetLastWriteTimeUtc(InRoot("file"), DateTime.UtcNow.AddMinutes(1));
            },
        };

        AssertError(FileManagerError.Modified, () => service.Save("media", "file", "new", ModifiedOf("file")));
        AssertUntouched("other");
    }

    [Fact]
    public void Save_DeletedWhileStaging_ThrowsAndDoesNotRecreateIt()
    {
        Write("file", "old");
        var service = new TextFileService(_provider) { Staged = () => File.Delete(InRoot("file")) };

        AssertError(FileManagerError.NotFound, () => service.Save("media", "file", "new", ModifiedOf("file")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(InRoot(string.Empty)));
    }

    [Fact]
    public void Save_FolderReplacedByLinkWhileStaging_ChangesNothingOutside()
    {
        Write("dir/file", "old");
        var outside = _temp.CreateFile("outside/file", "outside");
        File.SetLastWriteTimeUtc(outside, File.GetLastWriteTimeUtc(InRoot("dir/file")));
        var service = new TextFileService(_provider)
        {
            Staged = () =>
            {
                Directory.Move(InRoot("dir"), InRoot("away"));
                Links.Directory(InRoot("dir"), _temp.Combine("outside"));
            },
        };

        AssertError(FileManagerError.OutsideRoot, () => service.Save("media", "dir/file", "new", ModifiedOf("dir/file")));
        Assert.Equal("outside", File.ReadAllText(outside));
        Assert.Equal("old", File.ReadAllText(InRoot("away/file")));
    }

    [Fact]
    public void Link_InsideTheRoot_EditsTheRealFile()
    {
        Write("real/file", "old");
        Links.File(InRoot("link"), InRoot("real/file"));
        var opened = _service.Read("media", "link");
        Assert.Equal(("link", "old"), (opened.Path, opened.Content));

        var entry = _service.Save("media", "link", "new", opened.Modified);

        Assert.Equal(("link", "link", true, 3L), (entry.Name, entry.Path, entry.IsLink, entry.Size));
        Assert.Equal("new", File.ReadAllText(InRoot("real/file")));
        Assert.Equal(InRoot("real/file"), new FileInfo(InRoot("link")).LinkTarget);

        // The returned time belongs to the real file, so it is valid for the next save.
        _service.Save("media", "link", "newer", entry.Modified);
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void Save_LinkRemovedMeanwhile_IsStillReportedAsSaved()
    {
        Write("real", "old");
        Links.File(InRoot("link"), InRoot("real"));
        var service = new TextFileService(_provider) { Staged = () => File.Delete(InRoot("link")) };

        var entry = service.Save("media", "link", "new", ModifiedOf("real"));

        Assert.Equal(("link", true, 3L), (entry.Path, entry.IsLink, entry.Size));
        Assert.Equal("new", File.ReadAllText(InRoot("real")));
    }

    [Fact]
    public void Link_LeavingTheRoot_IsRefused()
    {
        var secret = _temp.CreateFile("outside/secret", "s");
        Links.File(InRoot("link"), secret);

        AssertError(FileManagerError.OutsideRoot, () => _service.Read("media", "link"));
        AssertError(FileManagerError.OutsideRoot, () => _service.Save("media", "link", "x", File.GetLastWriteTimeUtc(secret)));
        Assert.Equal("s", File.ReadAllText(secret));
    }

    [Fact]
    public void Save_KeepsUnixPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix only.");
            return;
        }

        FileSystemFeatures.RequireUnixModes();

        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupWrite;
        Write("file", "old");
        File.SetUnixFileMode(InRoot("file"), Mode);

        _service.Save("media", "file", "new", ModifiedOf("file"));

        Assert.Equal(Mode, File.GetUnixFileMode(InRoot("file")));
    }

    private static void AssertError(FileManagerError expected, Action action)
    {
        Assert.Equal(expected, Assert.Throws<FileManagerException>(action).Error);
    }

    private byte[] Write(string relativePath, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Directory.CreateDirectory(Path.GetDirectoryName(InRoot(relativePath))!);
        File.WriteAllBytes(InRoot(relativePath), bytes);
        return bytes;
    }

    private DateTimeOffset ModifiedOf(string relativePath)
    {
        return File.GetLastWriteTimeUtc(InRoot(relativePath));
    }

    private string InRoot(string relativePath)
    {
        return _temp.Combine(["root", .. relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
    }

    private void AssertUntouched(string content)
    {
        Assert.Equal(content, File.ReadAllText(InRoot("file")));
        AssertNoTemporaryFiles();
    }

    private void AssertNoTemporaryFiles()
    {
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Path, "*.part", SearchOption.AllDirectories));
    }
}
