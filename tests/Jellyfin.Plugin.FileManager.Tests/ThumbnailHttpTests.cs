using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class ThumbnailHttpTests : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();
    private readonly HttpClient _client = new();
    private WebApplication? _server;

    public async ValueTask InitializeAsync()
    {
        var roots = new FakeRootProvider();
        roots.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        _server = await TestServer.StartAsync(roots, _temp.Combine("cache"), _ => { });
        _client.BaseAddress = TestServer.AddressOf(_server);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _server!.DisposeAsync();
        _temp.Dispose();
    }

    [Fact]
    public async Task Thumbnail_IsCachedByTheBrowser()
    {
        _temp.CreateFile("a/x.png", "image");

        using var response = await _client.GetAsync("Thumbnails?rootId=a&path=x.png", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("image", await response.Content.ReadAsStringAsync(Token));
        Assert.True(response.Headers.CacheControl is { Private: true, NoCache: true, MaxAge: null });
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.NotNull(response.Headers.ETag);

        Assert.Equal(HttpStatusCode.NotModified, await GetStatusAsync("x.png", response.Headers.ETag));
        _temp.CreateFile("a/x.png", "another image");
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync("x.png", response.Headers.ETag));
    }

    [Theory]
    [InlineData("x.png&size=160", HttpStatusCode.OK)]
    [InlineData("x.png&size=200", HttpStatusCode.BadRequest)]
    [InlineData("x.png&size=big", HttpStatusCode.BadRequest)]
    [InlineData("", HttpStatusCode.BadRequest)]
    [InlineData("missing.png", HttpStatusCode.NotFound)]
    [InlineData("x.txt", HttpStatusCode.UnsupportedMediaType)]
    public async Task Thumbnail_Errors(string path, HttpStatusCode expected)
    {
        _temp.CreateFile("a/x.png", "image");
        _temp.CreateFile("a/x.txt", "text");

        Assert.Equal(expected, await GetStatusAsync(path));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<HttpStatusCode> GetStatusAsync(string path, EntityTagHeaderValue? known = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "Thumbnails?rootId=a&path=" + path);
        if (known is not null)
        {
            request.Headers.IfNoneMatch.Add(known);
        }

        using var response = await _client.SendAsync(request, Token);
        return response.StatusCode;
    }
}
