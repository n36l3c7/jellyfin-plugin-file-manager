using System;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class SafeFileTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly RootFolder _root;

    public SafeFileTests()
    {
        _root = new RootFolder { Id = "media", Path = _temp.CreateDirectory("root") };
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public void CreateNewThenOpenRead_InsideRoot_RoundTrips()
    {
        var path = PathGuard.Resolve(_root, "file.txt");

        using (var output = SafeFile.CreateNew(path))
        {
            output.Write("hello"u8);
        }

        using var reader = new StreamReader(SafeFile.OpenRead(path));
        Assert.Equal("hello", reader.ReadToEnd());
    }

    [Fact]
    public void OpenRead_FileInUseByAWriter_Works()
    {
        var file = _temp.CreateFile("root/file.txt", "hello");
        using var writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        using var stream = SafeFile.OpenRead(PathGuard.Resolve(_root, "file.txt"));

        Assert.Equal(5, stream.Length);
    }

    [Fact]
    public void CreateNew_ExistingFile_ThrowsAndKeepsIt()
    {
        var file = _temp.CreateFile("root/file.txt", "old");

        AssertError(FileManagerError.AlreadyExists, () => SafeFile.CreateNew(PathGuard.Resolve(_root, "file.txt")));
        Assert.Equal("old", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missing/file")]
    public void OpenRead_Missing_Throws(string path)
    {
        AssertError(FileManagerError.NotFound, () => SafeFile.OpenRead(PathGuard.Resolve(_root, path)));
    }

    [Fact]
    public void OpenRead_Folder_Throws()
    {
        // Windows reports a folder opened as a file like an unreadable file.
        _temp.CreateDirectory("root", "dir");

        AssertError(
            OperatingSystem.IsLinux() ? FileManagerError.NotAFile : FileManagerError.AccessDenied,
            () => SafeFile.OpenRead(PathGuard.Resolve(_root, "dir")));
    }

    [Theory]
    [InlineData(2, FileManagerError.NotFound)]
    [InlineData(20, FileManagerError.NotFound)]
    [InlineData(1, FileManagerError.AccessDenied)]
    [InlineData(13, FileManagerError.AccessDenied)]
    [InlineData(28, FileManagerError.IoError)]
    public void UnixErrors_AreTranslated(int error, FileManagerError expected)
    {
        Assert.Equal(expected, FileSystemErrors.Translate(FileSystemErrors.FromUnixError(error))?.Error);
    }

    [Fact]
    public async Task OpenRead_NamedPipe_ThrowsWithoutBlocking()
    {
        NamedPipes.Create(_temp.Combine("root", "pipe"));

        var open = Task.Run(
            () => AssertError(FileManagerError.NotAFile, () => SafeFile.OpenRead(PathGuard.Resolve(_root, "pipe"))),
            TestContext.Current.CancellationToken);

        await open.WaitAsync(NamedPipes.Timeout, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void CreateNew_OverDanglingLink_ThrowsAlreadyExists()
    {
        Links.File(_temp.Combine("root", "link"), _temp.Combine("root", "gone"));
        var path = PathGuard.ResolveEntry(_root, "link");

        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows creates the target of the link.");
        AssertError(FileManagerError.AlreadyExists, () => SafeFile.CreateNew(path));
    }

    [Fact]
    public void CreateNew_IsPrivateOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix only.");
            return;
        }

        FileSystemFeatures.RequireUnixModes();

        using var stream = SafeFile.CreateNew(PathGuard.Resolve(_root, "file"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(stream.SafeFileHandle));
    }

    [Fact]
    public void Open_HandleOutsideTheRoot_Throws()
    {
        // A stale path: the handle ends up outside the root the path claims to be in.
        var file = _temp.CreateFile("outside/file.txt", "secret");
        var realRoot = PathGuard.Resolve(_root, null).RealRoot;

        AssertError(
            FileManagerError.OutsideRoot,
            () => SafeFile.OpenRead(new ResolvedPath("media", "file.txt", file, realRoot)));
    }

    [Fact]
    public void OpenRead_ParentReplacedByLink_Throws()
    {
        _temp.CreateFile("root/dir/file.txt", "public");
        _temp.CreateFile("outside/file.txt", "secret");
        var path = PathGuard.Resolve(_root, "dir/file.txt");
        ReplaceWithLink("dir");

        AssertError(FileManagerError.OutsideRoot, () => SafeFile.OpenRead(path));
    }

    [Fact]
    public void OpenRead_FileReplacedByLink_Throws()
    {
        var file = _temp.CreateFile("root/file.txt", "public");
        var path = PathGuard.Resolve(_root, "file.txt");
        File.Delete(file);
        Links.File(file, _temp.CreateFile("outside/file.txt", "secret"));

        AssertError(FileManagerError.OutsideRoot, () => SafeFile.OpenRead(path));
    }

    [Fact]
    public void CreateNew_ParentReplacedByLink_Throws()
    {
        _temp.CreateDirectory("root", "dir");
        _temp.CreateDirectory("outside");
        var path = PathGuard.Resolve(_root, "dir/file.txt");
        ReplaceWithLink("dir");

        AssertError(FileManagerError.OutsideRoot, () => SafeFile.CreateNew(path));
    }

    [Fact]
    public void VerifyUnchanged_ParentReplacedByLink_Throws()
    {
        _temp.CreateDirectory("root", "dir", "sub");
        _temp.CreateDirectory("outside", "sub");
        var path = PathGuard.Resolve(_root, "dir/sub");
        PathGuard.VerifyUnchanged(path);
        ReplaceWithLink("dir");

        var exception = Assert.Throws<FileManagerException>(() => PathGuard.VerifyUnchanged(path));
        Assert.Equal(FileManagerError.OutsideRoot, exception.Error);
    }

    [Fact]
    public void Errors_NeverContainServerPaths()
    {
        var exception = Assert.Throws<FileManagerException>(() => SafeFile.OpenRead(PathGuard.Resolve(_root, "missing")));

        Assert.DoesNotContain(_temp.Path, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertError(FileManagerError expected, Func<FileStream> open)
    {
        var exception = Assert.Throws<FileManagerException>(() =>
        {
            using var stream = open();
        });

        Assert.Equal(expected, exception.Error);
    }

    private void ReplaceWithLink(string folder)
    {
        Directory.Move(_temp.Combine("root", folder), _temp.Combine("moved-away"));
        Links.Directory(_temp.Combine("root", folder), _temp.Combine("outside"));
    }
}
