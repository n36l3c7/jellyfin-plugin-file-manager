using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.FileManager.Security;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Moves on file systems that lack some of the system calls, simulated by their errors.
/// </summary>
public sealed class EntryMoverTests : IDisposable
{
    private const int Exists = 17;
    private const int CrossDevice = 18;

    private readonly TempDirectory _temp = new();

    public EntryMoverTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
    }

    public static TheoryData<int, int?> Unsupported()
    {
        // The error of the exclusive rename and, unless it works, the one of the link.
        var data = new TheoryData<int, int?>();
        foreach (var rename in new[] { 22, 38, 95 })
        {
            data.Add(rename, null);
            foreach (var link in new[] { 1, 18, 22, 31, 38, 95 })
            {
                data.Add(rename, link);
            }
        }

        return data;
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void File_IsMovedWithoutReplacing(int renameError, int? linkError)
    {
        var source = _temp.CreateFile("source", "new");
        var taken = _temp.CreateFile("taken", "old");
        var calls = Calls(renameError, linkError);

        Assert.Equal(MoveOutcome.TargetExists, EntryMover.Move(source, taken, calls));
        Assert.Equal(("new", "old"), (File.ReadAllText(source), File.ReadAllText(taken)));

        Assert.Equal(MoveOutcome.Moved, EntryMover.Move(source, _temp.Combine("target"), calls));
        Assert.Equal(["taken", "target"], Names());
        Assert.Equal("new", File.ReadAllText(_temp.Combine("target")));
    }

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void Folder_IsMovedWithoutReplacing(int renameError, int? linkError)
    {
        _temp.CreateFile("source/file", "new");
        _temp.CreateFile("taken/file", "old");
        _temp.CreateDirectory("empty");
        var calls = Calls(renameError, linkError);

        Assert.Equal(MoveOutcome.TargetExists, EntryMover.Move(_temp.Combine("source"), _temp.Combine("taken"), calls));
        Assert.Equal(MoveOutcome.TargetExists, EntryMover.Move(_temp.Combine("source"), _temp.Combine("empty"), calls));
        Assert.Equal("old", File.ReadAllText(_temp.Combine("taken", "file")));

        Assert.Equal(MoveOutcome.Moved, EntryMover.Move(_temp.Combine("source"), _temp.Combine("target"), calls));
        Assert.False(Directory.Exists(_temp.Combine("source")));
        Assert.Equal("new", File.ReadAllText(_temp.Combine("target", "file")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(95)]
    public void Link_IsMovedItself(int? linkError)
    {
        Links.File(_temp.Combine("link"), _temp.CreateFile("file", "x"));

        Assert.Equal(MoveOutcome.Moved, EntryMover.Move(_temp.Combine("link"), _temp.Combine("moved"), Calls(22, linkError)));

        Assert.Equal(_temp.Combine("file"), new FileInfo(_temp.Combine("moved")).LinkTarget);
        Assert.Equal(["file", "moved"], Names());
    }

    [Fact]
    public void File_TakenAtTheLastMoment_IsNotReplacedWhereLinksWork()
    {
        var source = _temp.CreateFile("source", "new");
        var calls = new EntryMover.UnixCalls
        {
            RenameExclusively = (_, target) =>
            {
                File.WriteAllText(target, "other");
                return 22;
            },
            Rename = (_, _) => throw new InvalidOperationException("Would replace the target."),
        };

        Assert.Equal(MoveOutcome.TargetExists, EntryMover.Move(source, _temp.Combine("target"), calls));
        Assert.Equal(("new", "other"), (File.ReadAllText(source), File.ReadAllText(_temp.Combine("target"))));
    }

    [Fact]
    public void Folder_TakenAtTheLastMoment_IsNotReplacedUnlessEmpty()
    {
        _temp.CreateFile("source/file", "new");
        var calls = new EntryMover.UnixCalls
        {
            RenameExclusively = (_, _) => 22,
            Rename = (source, target) =>
            {
                _temp.CreateFile("target/other", "other");
                return EntryMover.UnixCalls.System.Rename(source, target);
            },
        };

        Assert.Equal(MoveOutcome.TargetExists, EntryMover.Move(_temp.Combine("source"), _temp.Combine("target"), calls));
        Assert.Equal("other", File.ReadAllText(_temp.Combine("target", "other")));
        Assert.True(File.Exists(_temp.Combine("source", "file")));
    }

    [Fact]
    public void File_ThatCannotLeaveItsFolder_DoesNotKeepTheNewName()
    {
        // The copy stands for the second name, which not every file system offers.
        var source = _temp.CreateFile("source", "x");
        var calls = new EntryMover.UnixCalls
        {
            RenameExclusively = (_, _) => 22,
            Link = (from, to) =>
            {
                File.Copy(from, to);
                return 0;
            },
            Unlink = path => path == source ? 13 : EntryMover.UnixCalls.System.Unlink(path),
        };

        Assert.Throws<UnauthorizedAccessException>(() => EntryMover.Move(source, _temp.Combine("target"), calls));
        Assert.Equal(["source"], Names());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(13)]
    [InlineData(28)]
    [InlineData(116)]
    public void OtherErrors_AreReportedWithoutAFallback(int error)
    {
        var source = _temp.CreateFile("source");
        var calls = new EntryMover.UnixCalls
        {
            RenameExclusively = (_, _) => error,
            Link = (_, _) => throw new InvalidOperationException("Must not be tried."),
            Rename = (_, _) => throw new InvalidOperationException("Must not be tried."),
        };

        var exception = Assert.ThrowsAny<Exception>(() => EntryMover.Move(source, _temp.Combine("target"), calls));

        Assert.NotNull(FileSystemErrors.Translate(exception));
        Assert.Equal(["source"], Names());
    }

    [Fact]
    public void SeparateFileSystems_AreReported()
    {
        var source = _temp.CreateFile("source");
        var calls = new EntryMover.UnixCalls
        {
            RenameExclusively = (_, _) => 22,
            Link = (_, _) => CrossDevice,
            Rename = (_, _) => CrossDevice,
        };

        Assert.Equal(MoveOutcome.DifferentFileSystem, EntryMover.Move(source, _temp.Combine("target"), calls));
        Assert.Equal(MoveOutcome.TargetExists, EntryMover.Move(source, source, new EntryMover.UnixCalls { RenameExclusively = (_, _) => Exists }));
    }

    private static EntryMover.UnixCalls Calls(int renameError, int? linkError)
    {
        return linkError is { } error
            ? new EntryMover.UnixCalls { RenameExclusively = (_, _) => renameError, Link = (_, _) => error }
            : new EntryMover.UnixCalls { RenameExclusively = (_, _) => renameError };
    }

    private IEnumerable<string> Names()
    {
        return Directory.EnumerateFileSystemEntries(_temp.Path).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal);
    }
}
