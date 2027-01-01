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

        Assert.Equal(("media", "dir/file.txt"), _store.Redeem(ticket));
        Assert.Equal(("media", "dir/file.txt"), _store.Redeem(ticket));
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

    private void AssertInvalid(string ticket)
    {
        var exception = Assert.Throws<FileManagerException>(() => _store.Redeem(ticket));

        Assert.Equal(FileManagerError.TicketInvalid, exception.Error);
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
