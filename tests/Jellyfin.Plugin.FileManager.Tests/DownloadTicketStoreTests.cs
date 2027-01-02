using System;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class DownloadTicketStoreTests
{
    private readonly FakeClock _clock = new();
    private readonly DownloadTicketStore _store;

    public DownloadTicketStoreTests()
    {
        _store = new DownloadTicketStore(_clock);
    }

    [Fact]
    public void Issue_ReturnsHexTokenWithExpiry()
    {
        var ticket = _store.Issue("media", "file.txt");

        Assert.Matches("^[0-9A-F]{64}$", ticket.Ticket);
        Assert.Equal(_clock.Now + DownloadTicketStore.Lifetime, ticket.Expires);
    }

    [Fact]
    public void Issue_Twice_ReturnsDistinctTokens()
    {
        Assert.NotEqual(_store.Issue("media", "a").Ticket, _store.Issue("media", "a").Ticket);
    }

    [Fact]
    public void Redeem_BeforeExpiry_WorksRepeatedly()
    {
        var ticket = _store.Issue("media", "dir/file.txt").Ticket;
        _clock.Now += DownloadTicketStore.Lifetime - TimeSpan.FromTicks(1);

        Assert.Equal(("media", "dir/file.txt", false), _store.Redeem(ticket));
        Assert.Equal(("media", "dir/file.txt", false), _store.Redeem(ticket));
    }

    [Fact]
    public void RedeemArchive_OnlyAcceptsArchiveTicketsUntilTheyExpire()
    {
        var archive = _store.IssueArchive("media", "dir").Ticket;
        var file = _store.Issue("media", "dir").Ticket;
        var inline = _store.Issue("media", "dir", inline: true).Ticket;

        using (var lease = _store.RedeemArchive(archive))
        {
            Assert.Equal(("media", "dir"), (lease.RootId, lease.RelativePath));
        }

        AssertInvalid(archive);
        Assert.Equal(FileManagerError.TicketInvalid, Assert.Throws<FileManagerException>(() => _store.RedeemArchive(file)).Error);
        Assert.Equal(FileManagerError.TicketInvalid, Assert.Throws<FileManagerException>(() => _store.RedeemArchive(inline)).Error);

        _clock.Now += DownloadTicketStore.Lifetime;
        Assert.Equal(FileManagerError.TicketInvalid, Assert.Throws<FileManagerException>(() => _store.RedeemArchive(archive)).Error);
    }

    [Fact]
    public void RedeemArchive_CarriesTheSelectionOneDownloadAtATime()
    {
        string[] paths = ["dir/a", "dir/b"];
        var ticket = _store.IssueArchive("media", paths).Ticket;

        using var lease = _store.RedeemArchive(ticket);

        Assert.Equal(paths, lease.Paths!);
        Assert.Equal(FileManagerError.TicketInvalid, Assert.Throws<FileManagerException>(() => _store.RedeemArchive(ticket)).Error);
    }

    [Fact]
    public void RedeemArchive_AllowsOneDownloadAtATime()
    {
        var ticket = _store.IssueArchive("media", "dir").Ticket;
        var other = _store.IssueArchive("media", "dir").Ticket;

        var first = _store.RedeemArchive(ticket);
        AssertInUse();
        _store.RedeemArchive(other).Dispose();

        first.Dispose();
        using var second = _store.RedeemArchive(ticket);
        first.Dispose();
        AssertInUse();

        void AssertInUse()
        {
            var exception = Assert.Throws<FileManagerException>(() => _store.RedeemArchive(ticket));
            Assert.Equal(FileManagerError.TicketInvalid, exception.Error);
        }
    }

    [Fact]
    public void Redeem_UnknownToken_Throws()
    {
        AssertInvalid(new string('0', 64));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Redeem_AtOrAfterExpiry_Throws(int ticksPastExpiry)
    {
        var ticket = _store.Issue("media", "file.txt").Ticket;
        _clock.Now += DownloadTicketStore.Lifetime + TimeSpan.FromTicks(ticksPastExpiry);

        AssertInvalid(ticket);
    }

    [Fact]
    public void Issue_WhenFull_DropsTheOldestTicket()
    {
        var first = _store.Issue("media", "first").Ticket;
        _clock.Now += TimeSpan.FromSeconds(1);
        var second = _store.Issue("media", "second").Ticket;
        _clock.Now += TimeSpan.FromSeconds(1);
        for (var i = 2; i < DownloadTicketStore.MaxTickets; i++)
        {
            _store.Issue("media", "filler");
        }

        Assert.Equal(("media", "first", false), _store.Redeem(first));

        var newest = _store.Issue("media", "newest").Ticket;

        AssertInvalid(first);
        Assert.Equal(("media", "second", false), _store.Redeem(second));
        Assert.Equal(("media", "newest", false), _store.Redeem(newest));
    }

    [Fact]
    public void InlineTickets_KeepTheFlagAndLiveLonger()
    {
        var download = _store.Issue("media", "film.mkv").Ticket;
        var preview = _store.Issue("media", "film.mkv", inline: true);
        Assert.Equal(_clock.Now + TimeSpan.FromHours(6), preview.Expires);

        _clock.Now += DownloadTicketStore.InlineLifetime - TimeSpan.FromTicks(1);
        AssertInvalid(download);
        Assert.Equal(("media", "film.mkv", true), _store.Redeem(preview.Ticket));

        _clock.Now += TimeSpan.FromTicks(1);
        AssertInvalid(preview.Ticket);
    }

    [Fact]
    public void Issue_WhenFullOfPreviews_KeepsNewDownloads()
    {
        for (var i = 0; i < DownloadTicketStore.MaxTickets; i++)
        {
            _store.Issue("media", "image.png", inline: true);
        }

        var download = _store.Issue("media", "file").Ticket;
        _store.Issue("media", "image.png", inline: true);

        Assert.Equal(("media", "file", false), _store.Redeem(download));
    }

    private void AssertInvalid(string ticket)
    {
        var exception = Assert.Throws<FileManagerException>(() => _store.Redeem(ticket));

        Assert.Equal(FileManagerError.TicketInvalid, exception.Error);
    }
}
