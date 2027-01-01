using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class FileBrowserServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FileBrowserService _service;

    public FileBrowserServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "media", Name = "Media", Path = _temp.Path });
        _service = new FileBrowserService(_provider);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public void GetRoots_ReportsAvailabilityAndOmitsBlankIds()
    {
        _provider.Roots.Add(new RootFolder { Id = "gone", Name = "Gone", Path = _temp.Combine("nope") });
        _provider.Roots.Add(new RootFolder { Id = " ", Name = "Blank", Path = _temp.Path });

        var roots = _service.GetRoots();

        Assert.Equal(["media", "gone"], roots.Select(root => root.Id));
        Assert.Equal([true, false], roots.Select(root => root.Available));
        Assert.Equal("Media", roots[0].Name);
        Assert.Equal(_temp.Path, roots[0].Path);
    }

    [Fact]
    public void List_Root_ReturnsFilesFoldersAndDotFiles()
    {
        _temp.CreateDirectory("folder");
        _temp.CreateFile("file.txt", "12345");
        _temp.CreateFile(".hidden");

        var listing = _service.List("media", null);

        Assert.Equal(string.Empty, listing.Path);
        var entries = listing.Entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList();
        Assert.Equal([".hidden", "file.txt", "folder"], entries.Select(entry => entry.Name));
        Assert.Equal([".hidden", "file.txt", "folder"], entries.Select(entry => entry.Path));
        Assert.Equal([false, false, true], entries.Select(entry => entry.IsDirectory));
        Assert.Equal([0L, 5L, null], entries.Select(entry => entry.Size));
    }

    [Fact]
    public void List_NestedFolder_PrefixesEntryPaths()
    {
        _temp.CreateFile("parent/inner/name");

        var listing = _service.List("media", "parent/inner");

        Assert.Equal("parent/inner", listing.Path);
        Assert.Equal("parent/inner/name", Assert.Single(listing.Entries).Path);
    }

    [Theory]
    [InlineData("media", "missing", FileManagerError.NotFound)]
    [InlineData("media", "file.txt", FileManagerError.NotADirectory)]
    [InlineData("unknown", "", FileManagerError.RootNotFound)]
    public void List_Rejected_Throws(string rootId, string path, FileManagerError expected)
    {
        _temp.CreateFile("file.txt");

        var exception = Assert.Throws<FileManagerException>(() => _service.List(rootId, path));

        Assert.Equal(expected, exception.Error);
    }

    [Fact]
    public void ResolveFile_ExistingFile_ReturnsPath()
    {
        var file = _temp.CreateFile("dir/file.txt");

        var resolved = _service.ResolveFile("media", "dir/file.txt");

        Assert.Equal("dir/file.txt", resolved.RelativePath);
        Assert.Equal(file, resolved.FullPath);
    }

    [Theory]
    [InlineData("dir", FileManagerError.NotAFile)]
    [InlineData("missing", FileManagerError.NotFound)]
    public void ResolveFile_NotAFile_Throws(string path, FileManagerError expected)
    {
        _temp.CreateDirectory("dir");

        var exception = Assert.Throws<FileManagerException>(() => _service.ResolveFile("media", path));

        Assert.Equal(expected, exception.Error);
    }

    [Theory]
    [InlineData(".trash")]
    [InlineData(".Trash")]
    public void List_HidesTheTrashOnlyAtRootLevel(string name)
    {
        _temp.CreateDirectory(name);
        _temp.CreateDirectory("dir", ".trash");

        Assert.Equal("dir", Assert.Single(_service.List("media", null).Entries).Name);
        Assert.Equal(".trash", Assert.Single(_service.List("media", "dir").Entries).Name);
    }

    [Fact]
    public void List_LinksLeavingTheRoot_RevealNothingAboutTheTarget()
    {
        using var outside = new TempDirectory();
        Links.Directory(_temp.Combine("folder"), outside.CreateDirectory("target"));
        Links.File(_temp.Combine("file"), outside.CreateFile("secret", "12345"));

        var entries = _service.List("media", null).Entries;

        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry =>
        {
            Assert.True(entry.IsLink);
            Assert.False(entry.IsDirectory);
            Assert.Null(entry.Size);
        });
    }

    [Fact]
    public void List_LinksInsideTheRoot_DescribeTheTarget()
    {
        Links.Directory(_temp.Combine("folder-link"), _temp.CreateDirectory("folder"));
        Links.File(_temp.Combine("file-link"), _temp.CreateFile("file", "12345"));

        var entries = _service.List("media", null).Entries.ToDictionary(entry => entry.Name);

        Assert.True(entries["folder-link"].IsDirectory);
        Assert.False(entries["file-link"].IsDirectory);
        Assert.Equal(5, entries["file-link"].Size);
    }

    [Fact]
    public void OpenFile_ExistingFile_ReturnsContent()
    {
        _temp.CreateFile("dir/file.txt", "hello");

        var (path, content) = _service.OpenFile("media", "dir/file.txt");
        using var reader = new StreamReader(content);

        Assert.Equal("dir/file.txt", path.RelativePath);
        Assert.Equal("hello", reader.ReadToEnd());
    }
}
