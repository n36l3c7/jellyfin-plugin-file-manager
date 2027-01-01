using System;
using System.IO;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class PathGuardTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _rootPath;
    private readonly RootFolder _root;

    public PathGuardTests()
    {
        _rootPath = _temp.CreateDirectory("root");
        _root = new RootFolder { Id = "media", Name = "Media", Path = _rootPath };
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/")]
    public void Resolve_EmptyPath_ReturnsRoot(string? relativePath)
    {
        var resolved = PathGuard.Resolve(_root, relativePath);

        Assert.Equal("media", resolved.RootId);
        Assert.Equal(string.Empty, resolved.RelativePath);
        Assert.Equal(_rootPath, resolved.FullPath);
    }

    [Theory]
    [InlineData("a/b/c")]
    [InlineData("a//b///c")]
    [InlineData("/a/b/c/")]
    public void Resolve_NestedPath_IsNormalized(string relativePath)
    {
        var resolved = PathGuard.Resolve(_root, relativePath);

        Assert.Equal("a/b/c", resolved.RelativePath);
        Assert.Equal(Path.Combine(_rootPath, "a", "b", "c"), resolved.FullPath);
    }

    [Theory]
    [InlineData("a\\b\\c")]
    [InlineData("a//b\\\\c")]
    [InlineData("\\a\\b/c\\")]
    public void Resolve_BackslashSeparators_AreNormalizedOnWindows(string relativePath)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Backslash is a path separator only on Windows.");

        var resolved = PathGuard.Resolve(_root, relativePath);

        Assert.Equal("a/b/c", resolved.RelativePath);
        Assert.Equal(Path.Combine(_rootPath, "a", "b", "c"), resolved.FullPath);
    }

    [Fact]
    public void Resolve_BackslashParentSegment_ThrowsOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Backslash is a path separator only on Windows.");

        AssertRejected(_root, "..\\x", FileManagerError.InvalidPath);
    }

    [Fact]
    public void Resolve_Backslash_IsPartOfTheFileNameOnUnix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash is a file name character only on Unix.");

        var resolved = PathGuard.Resolve(_root, "a\\b/c");

        Assert.Equal("a\\b/c", resolved.RelativePath);
        Assert.Equal(Path.Combine(_rootPath, "a\\b", "c"), resolved.FullPath);
    }

    [Fact]
    public void Resolve_OverlongPath_Throws()
    {
        AssertRejected(_root, new string('a', 4097), FileManagerError.InvalidPath);
    }

    [Fact]
    public void Resolve_AbsoluteLookingPath_IsRelativeToRoot()
    {
        var resolved = PathGuard.Resolve(_root, "/etc/passwd");

        Assert.Equal("etc/passwd", resolved.RelativePath);
        Assert.Equal(Path.Combine(_rootPath, "etc", "passwd"), resolved.FullPath);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/../b")]
    [InlineData("a/..")]
    [InlineData("./a")]
    [InlineData("a/./b")]
    [InlineData("/..")]
    [InlineData("a\0b")]
    [InlineData("a/b\0")]
    public void Resolve_InvalidSegment_Throws(string relativePath)
    {
        AssertRejected(_root, relativePath, FileManagerError.InvalidPath);
    }

    [Fact]
    public void Resolve_MissingTarget_Succeeds()
    {
        var resolved = PathGuard.Resolve(_root, "missing/file.txt");

        Assert.Equal(Path.Combine(_rootPath, "missing", "file.txt"), resolved.FullPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("media")]
    public void Resolve_RootPathNotAbsolute_Throws(string rootPath)
    {
        AssertRejected(new RootFolder { Id = "x", Path = rootPath }, null, FileManagerError.RootUnavailable);
    }

    [Fact]
    public void Resolve_MissingRootFolder_Throws()
    {
        var root = new RootFolder { Id = "x", Path = _temp.Combine("nope") };

        AssertRejected(root, null, FileManagerError.RootUnavailable);
    }

    [Fact]
    public void Resolve_NullRoot_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => PathGuard.Resolve(null!, null));
    }

    [Theory]
    [InlineData("link")]
    [InlineData("link/child.txt")]
    public void Resolve_DirectoryLinkOutsideRoot_Throws(string relativePath)
    {
        _temp.CreateFile("outside/child.txt");
        Links.Directory(Path.Combine(_rootPath, "link"), _temp.Combine("outside"));

        AssertRejected(_root, relativePath, FileManagerError.OutsideRoot);
    }

    [Fact]
    public void Resolve_FileLinkOutsideRoot_Throws()
    {
        var target = _temp.CreateFile("outside/secret.txt");
        Links.File(Path.Combine(_rootPath, "link.txt"), target);

        AssertRejected(_root, "link.txt", FileManagerError.OutsideRoot);
    }

    [Fact]
    public void Resolve_LinkInsideRoot_ReturnsRealTarget()
    {
        var target = _temp.CreateDirectory("root", "real");
        Links.Directory(Path.Combine(_rootPath, "link"), target);

        var resolved = PathGuard.Resolve(_root, "link/file.txt");

        Assert.Equal("link/file.txt", resolved.RelativePath);
        Assert.Equal(Path.Combine(target, "file.txt"), resolved.FullPath);
    }

    [Fact]
    public void Resolve_LinkedRoot_ResolvesChildren()
    {
        _temp.CreateFile("root/dir/file.txt");
        var link = _temp.Combine("root-link");
        Links.Directory(link, _rootPath);

        var resolved = PathGuard.Resolve(new RootFolder { Id = "x", Path = link }, "dir/file.txt");

        Assert.Equal(Path.Combine(_rootPath, "dir", "file.txt"), resolved.FullPath);
    }

    [Fact]
    public void Resolve_DanglingLinkOutsideRoot_Throws()
    {
        Links.File(Path.Combine(_rootPath, "dangling"), _temp.Combine("outside", "gone"));

        var exception = Assert.Throws<FileManagerException>(() => PathGuard.Resolve(_root, "dangling"));

        Assert.Contains(exception.Error, new[] { FileManagerError.OutsideRoot, FileManagerError.InvalidPath });
    }

    [Fact]
    public void Resolve_LinkTargetTraversingAnotherLink_Throws()
    {
        // "inner" escapes the root; "outer" points through it, so its textual target looks contained.
        _temp.CreateFile("outside/secret/file.txt");
        var inner = Path.Combine(_rootPath, "inner");
        Links.Directory(inner, _temp.Combine("outside"));
        Links.Directory(Path.Combine(_rootPath, "outer"), Path.Combine(inner, "secret"));

        AssertRejected(_root, "outer/file.txt", FileManagerError.OutsideRoot);
    }

    [Fact]
    public void Resolve_RelativeLinkTargetLeavingRoot_Throws()
    {
        _temp.CreateFile("outside/file.txt");
        Directory.CreateDirectory(Path.Combine(_rootPath, "sub"));
        Links.Directory(Path.Combine(_rootPath, "sub", "up"), Path.Combine("..", "..", "outside"));

        AssertRejected(_root, "sub/up/file.txt", FileManagerError.OutsideRoot);
    }

    [Fact]
    public void Resolve_RelativeLinkTargetInsideRoot_ResolvesToRealTarget()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "real"));
        Directory.CreateDirectory(Path.Combine(_rootPath, "sub"));
        Links.Directory(Path.Combine(_rootPath, "sub", "alias"), Path.Combine("..", "real"));

        var resolved = PathGuard.Resolve(_root, "sub/alias/file.txt");

        Assert.Equal(Path.Combine(_rootPath, "real", "file.txt"), resolved.FullPath);
    }

    [Fact]
    public void Resolve_LinkLoop_Throws()
    {
        Links.Directory(Path.Combine(_rootPath, "a"), Path.Combine(_rootPath, "b"));
        Links.Directory(Path.Combine(_rootPath, "b"), Path.Combine(_rootPath, "a"));

        AssertRejected(_root, "a/file.txt", FileManagerError.InvalidPath);
    }

    [Fact]
    public void Resolve_ExponentialLinkChain_IsRejectedQuickly()
    {
        // Each level visits the previous one twice; without a global limit the
        // work doubles per level.
        Directory.CreateDirectory(Path.Combine(_rootPath, "c0"));
        for (var level = 1; level <= 30; level++)
        {
            var previous = "c" + (level - 1);
            Links.Directory(Path.Combine(_rootPath, "c" + level), Path.Combine(previous, "..", previous));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        AssertRejected(_root, "c30", FileManagerError.InvalidPath);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "Resolution took " + watch.Elapsed);
    }

    [Theory]
    [InlineData("root", "root")]
    [InlineData("root", "root/child")]
    [InlineData("root/", "root")]
    [InlineData("root", "root/")]
    [InlineData("root/", "root/child/")]
    public void IsWithin_SameOrChild_IsTrue(string root, string path)
    {
        Assert.True(PathGuard.IsWithin(Absolute(root), Absolute(path)));
    }

    [Theory]
    [InlineData("root", "root2/file")]
    [InlineData("root", "root2")]
    [InlineData("root/child", "root")]
    public void IsWithin_SiblingOrParent_IsFalse(string root, string path)
    {
        Assert.False(PathGuard.IsWithin(Absolute(root), Absolute(path)));
    }

    private static void AssertRejected(RootFolder root, string? relativePath, FileManagerError expected)
    {
        var exception = Assert.Throws<FileManagerException>(() => PathGuard.Resolve(root, relativePath));

        Assert.Equal(expected, exception.Error);
    }

    private string Absolute(string relativePath)
    {
        return _temp.Path + Path.DirectorySeparatorChar + relativePath.Replace('/', Path.DirectorySeparatorChar);
    }
}
