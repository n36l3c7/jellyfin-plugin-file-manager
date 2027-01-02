using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Api;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Runs the endpoints on the real web server, which refuses synchronous writes
/// and decides how a broken response looks to the client.
/// </summary>
public sealed class ArchiveHttpTests : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();
    private readonly FakeScans _scans = new();
    private readonly HttpClient _client = new();
    private WebApplication? _server;
    private int _nameCharacterLimit = int.MaxValue;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(FileManagerController).Assembly);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy(Policies.RequiresElevation, policy => policy.RequireAssertion(_ => true)));
        new PluginServiceRegistrator().RegisterServices(builder.Services, null!);
        var roots = new FakeRootProvider();
        roots.Roots.Add(new RootFolder { Id = "a", Name = "Média", Path = _temp.CreateDirectory("a") });
        builder.Services.AddSingleton<IRootProvider>(roots);
        builder.Services.AddSingleton<ILibraryScanScheduler>(_scans);

        // Created by the first request, so a test can still set the limit.
        builder.Services.AddSingleton(_ => new ArchiveDownloadService(roots, NullLogger<ArchiveDownloadService>.Instance)
        {
            NameCharacterLimit = _nameCharacterLimit,
        });

        _server = builder.Build();
        _server.UseAuthorization();
        _server.MapControllers();
        await _server.StartAsync(TestContext.Current.CancellationToken);
        _client.BaseAddress = new Uri(_server.Urls.Single() + "/FileManager/");
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _server!.DisposeAsync();
        _temp.Dispose();
    }

    [Theory]
    [InlineData("x", "x")]
    [InlineData("", "Média")]
    [InlineData(null, "Média")]
    public async Task Archive_IsStreamed(string? path, string name)
    {
        _temp.CreateFile("a/x/big", new string('x', 3_000_000));
        _temp.CreateFile("a/x/small", "hello");

        using var response = await _client.GetAsync("Archives/" + await CreateTicketAsync(path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(name + ".zip", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.True(response.Headers.CacheControl is { NoStore: true, Private: true });
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        using var archive = new ZipArchive(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3_000_000, archive.Entries.Single(entry => entry.Name == "big").Length);
        Assert.Contains(archive.Entries, entry => entry.Name == "small");
    }

    [Fact]
    public async Task Archive_SourceGone_IsAnOrdinaryError()
    {
        _temp.CreateFile("a/file");
        var ticket = await CreateTicketAsync("file");
        File.Delete(_temp.Combine("a", "file"));

        using var response = await _client.GetAsync("Archives/" + ticket, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }

    [Fact]
    public async Task Archive_SourceUnreadable_IsAnOrdinaryError()
    {
        NamedPipes.Create(_temp.Combine("a", "pipe"));
        var ticket = await CreateTicketAsync("pipe");

        using var response = await _client.GetAsync("Archives/" + ticket, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Contains("json", response.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Archive_FailureWhileSending_BreaksTheConnection()
    {
        // Larger than all the buffers between server and client, so the server
        // cannot have read the locked part yet when the lock is taken.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Reading a locked part of a file only fails on Windows.");
        const int Size = 100 * 1024 * 1024;
        var path = _temp.CreateFile("a/big");
        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        writer.SetLength(Size);
        Lock(writer, Size - 1);
        var ticket = await CreateTicketAsync("big");

        using var response = await _client.GetAsync(
            "Archives/" + ticket, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => response.Content.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Archive_LimitReachedWhileSending_BreaksTheConnection()
    {
        // Whichever file comes first is sent, the other one exceeds the limit.
        _temp.CreateFile("a/x/1", new string('x', 3_000_000));
        _temp.CreateFile("a/x/2", new string('x', 3_000_000));
        _nameCharacterLimit = "x".Length + "x/1".Length;
        var ticket = await CreateTicketAsync("x");

        using var response = await _client.GetAsync(
            "Archives/" + ticket, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => response.Content.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Archive_TicketInUse_IsRefusedUntilTheDownloadEnds()
    {
        // Larger than all the buffers, so the download is still running until it is read.
        using (var file = File.Create(_temp.Combine("a", "big")))
        {
            file.SetLength(100 * 1024 * 1024);
        }

        var url = "Archives/" + await CreateTicketAsync("big");
        using (var first = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(url));
        }

        // The server notices a little later that the client is gone.
        var status = HttpStatusCode.NotFound;
        for (var attempt = 0; attempt < 100 && status == HttpStatusCode.NotFound; attempt++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            status = await GetStatusAsync(url);
        }

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Tickets_OnlyWorkForTheirKind()
    {
        _temp.CreateFile("a/file", "hello");
        var archiveTicket = await CreateTicketAsync("file");
        using var issued = await _client.PostAsJsonAsync(
            "DownloadTickets", new { RootId = "a", Path = "file" }, TestContext.Current.CancellationToken);
        var fileTicket = (await issued.Content.ReadFromJsonAsync<DownloadTicket>(TestContext.Current.CancellationToken))!.Ticket;

        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync("Downloads/" + archiveTicket));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync("Archives/" + fileTicket));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync("Archives/unknown"));
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync("Downloads/" + fileTicket));
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync("Archives/" + archiveTicket));
    }

    [Fact]
    public async Task Search_ReturnsMatches()
    {
        _temp.CreateFile("a/x/Film.mkv");

        var result = await _client.GetFromJsonAsync<SearchResult>("Search?rootId=a&query=film", TestContext.Current.CancellationToken);

        Assert.Equal("x/Film.mkv", Assert.Single(result!.Entries).Path);
        Assert.Equal(HttpStatusCode.BadRequest, await GetStatusAsync("Search?rootId=a&query="));
    }

    [Fact]
    public async Task SuccessfulChanges_AreReportedToTheLibrary()
    {
        await SendAsync(HttpMethod.Post, "Folders", new { RootId = "a", Name = "dir" }, HttpStatusCode.OK, 1);
        await SendAsync(HttpMethod.Post, "Folders", new { RootId = "a", Name = "dir" }, HttpStatusCode.Conflict, 0);
        await SendAsync(HttpMethod.Post, "Uploads?rootId=a&name=file.txt", null, HttpStatusCode.OK, 1);
        await SendAsync(HttpMethod.Post, "Items/Rename", new { RootId = "a", Path = "file.txt", NewName = "b.txt" }, HttpStatusCode.OK, 1);
        var toDir = new { RootId = "a", Path = "b.txt", DestinationRootId = "a", DestinationPath = "dir" };
        await SendAsync(HttpMethod.Post, "Items/Copy", toDir, HttpStatusCode.OK, 1);
        await SendAsync(HttpMethod.Post, "Items/Move", toDir, HttpStatusCode.Conflict, 0);
        await SendAsync(HttpMethod.Delete, "Items?rootId=a&path=dir/b.txt", null, HttpStatusCode.NoContent, 1);
        await SendAsync(HttpMethod.Post, "Items/Move", toDir, HttpStatusCode.OK, 1);
        await SendAsync(HttpMethod.Delete, "Items?rootId=a&path=dir/b.txt&permanent=true", null, HttpStatusCode.NoContent, 1);

        var trash = await _client.GetFromJsonAsync<TrashItem[]>("Trash?rootId=a", TestContext.Current.CancellationToken);
        await SendAsync(HttpMethod.Post, $"Trash/{Assert.Single(trash!).Id}/Restore?rootId=a", null, HttpStatusCode.OK, 1);

        var text = await _client.GetFromJsonAsync<TextFile>("Text?rootId=a&path=dir/b.txt", TestContext.Current.CancellationToken);
        await SendAsync(
            HttpMethod.Put,
            "Text",
            new { RootId = "a", Path = "dir/b.txt", Content = "x", ExpectedModified = text!.Modified },
            HttpStatusCode.OK,
            1);

        using (var archive = new ZipArchive(File.Create(_temp.Combine("a", "pack.zip")), ZipArchiveMode.Create))
        {
            archive.CreateEntry("empty/");
        }

        var pack = new { RootId = "a", Path = "pack.zip", DestinationRootId = "a" };
        await SendAsync(HttpMethod.Post, "Archives/Extract", pack, HttpStatusCode.OK, 1);
        await SendAsync(HttpMethod.Post, "Archives/Extract", pack, HttpStatusCode.Conflict, 0);
    }

    [Fact]
    public async Task LibraryScan_IsQueued()
    {
        await SendAsync(HttpMethod.Post, "LibraryScan", null, HttpStatusCode.NoContent, 0);

        Assert.Equal(1, _scans.Scans);
    }

    [Fact]
    public void Endpoints_RequireAnAdministratorExceptTicketDownloads()
    {
        var controller = typeof(FileManagerController);
        var authorize = Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
        Assert.Equal(Policies.RequiresElevation, authorize.Policy);

        var anonymous = controller.GetMethods()
            .Where(method => method.IsDefined(typeof(HttpMethodAttribute), true) && method.IsDefined(typeof(AllowAnonymousAttribute), true))
            .Select(method => method.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal([nameof(FileManagerController.Download), nameof(FileManagerController.DownloadArchive)], anonymous);
    }

    private static void Lock(FileStream file, long position)
    {
        if (OperatingSystem.IsWindows())
        {
            file.Lock(position, 1);
        }
    }

    private async Task SendAsync(HttpMethod method, string url, object? body, HttpStatusCode expected, int expectedChanges)
    {
        var before = _scans.Changes;
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        else if (method == HttpMethod.Post)
        {
            request.Content = new ByteArrayContent("text"u8.ToArray());
            request.Content.Headers.ContentType = new("application/octet-stream");
        }

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expectedChanges, _scans.Changes - before);
    }

    private async Task<HttpStatusCode> GetStatusAsync(string url)
    {
        using var response = await _client.GetAsync(url, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private async Task<string> CreateTicketAsync(string? path)
    {
        using var response = await _client.PostAsJsonAsync(
            "ArchiveTickets", new { RootId = "a", Path = path }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DownloadTicket>(TestContext.Current.CancellationToken))!.Ticket;
    }

    private sealed class FakeScans : ILibraryScanScheduler
    {
        public int Changes { get; private set; }

        public int Scans { get; private set; }

        public void NotifyChanged() => Changes++;

        public void ScanNow() => Scans++;
    }
}
