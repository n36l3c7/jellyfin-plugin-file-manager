using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Follows and cancels operations while the request that started them is still running.
/// </summary>
public sealed class OperationHttpTests : IAsyncLifetime
{
    private const int FileSize = 300_000;

    private readonly TempDirectory _temp = new();
    private readonly HttpClient _client = new();
    private readonly ManualResetEventSlim _continue = new();
    private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebApplication? _server;

    public async ValueTask InitializeAsync()
    {
        var roots = new FakeRootProvider();
        roots.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        roots.Roots.Add(new RootFolder { Id = "b", Path = _temp.CreateDirectory("b") });
        var settings = new FakeSettings();
        _server = await TestServer.StartAsync(roots, _temp.Combine("cache"), services =>
        {
            services.AddSingleton<IPluginSettings>(settings);
            services.AddSingleton(provider => new FileOperationsService(roots, settings, provider.GetRequiredService<TrashService>())
            {
                Mover = (_, _) => MoveOutcome.DifferentFileSystem,
                ContentsCopied = _ => Pause(),
            });
            services.AddSingleton(new ArchiveExtractionService(roots, settings) { FileExtracted = _ => Pause() });
        });
        _client.BaseAddress = TestServer.AddressOf(_server);
    }

    public async ValueTask DisposeAsync()
    {
        _continue.Set();
        _client.Dispose();
        await _server!.DisposeAsync();
        _continue.Dispose();
        _temp.Dispose();
    }

    [Theory]
    [InlineData("Items/Copy", "Copy")]
    [InlineData("Items/Move", "Move")]
    [InlineData("Archives/Extract", "Extract")]
    public async Task Progress_IsVisibleWhileRunning(string url, string kind)
    {
        var source = CreateSource(kind);
        var id = Guid.NewGuid();
        var request = StartAsync(url, source, id);
        await _paused.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        var running = await GetAsync(id);
        Assert.Equal(id.ToString(), running.GetProperty("id").GetString());
        Assert.Equal(kind, running.GetProperty("kind").GetString());
        Assert.Equal("Running", running.GetProperty("state").GetString());
        Assert.InRange(running.GetProperty("bytesDone").GetInt64(), 1, FileSize);
        Assert.Equal(FileSize, running.GetProperty("bytesTotal").GetInt64());
        Assert.Equal(0, running.GetProperty("itemsDone").GetInt32());
        Assert.Equal(1, running.GetProperty("itemsTotal").GetInt32());
        Assert.Equal("file", running.GetProperty("currentName").GetString());
        using (var duplicate = await StartAsync(url, source, id))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.Equal("AlreadyExists", await TitleAsync(duplicate));
        }

        _continue.Set();
        using var response = await request;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var completed = await GetAsync(id);
        Assert.Equal("Completed", completed.GetProperty("state").GetString());
        Assert.Equal(FileSize, completed.GetProperty("bytesDone").GetInt64());
        Assert.Equal(1, completed.GetProperty("itemsDone").GetInt32());
        Assert.Equal(JsonValueKind.Null, completed.GetProperty("currentName").ValueKind);
        if (kind == "Move")
        {
            // Network shares list a deleted file until every program has closed it.
            var gone = SpinWait.SpinUntil(() => !File.Exists(_temp.Combine("a", source)), TimeSpan.FromSeconds(10));
            Assert.True(gone);
        }
        else
        {
            Assert.True(File.Exists(_temp.Combine("a", source)));
        }
    }

    [Theory]
    [InlineData("Items/Copy", "Copy")]
    [InlineData("Items/Move", "Move")]
    [InlineData("Archives/Extract", "Extract")]
    public async Task Cancel_RemovesThePartialResultAndKeepsTheSource(string url, string kind)
    {
        var source = CreateSource(kind);
        var id = Guid.NewGuid();
        var request = StartAsync(url, source, id);
        await _paused.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.EndsWith(".part", Assert.Single(Directory.GetFileSystemEntries(_temp.Combine("b"))), StringComparison.Ordinal);

        using (var cancelled = await _client.DeleteAsync("Operations/" + id, Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        _continue.Set();
        using var response = await request;

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Cancelled", await TitleAsync(response));
        Assert.Equal("Cancelled", (await GetAsync(id)).GetProperty("state").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b")));
        Assert.True(File.Exists(_temp.Combine("a", source)));
    }

    [Fact]
    public async Task FolderTotals_AreUnknown()
    {
        _temp.CreateFile("a/dir/file", "x");
        var id = Guid.NewGuid();
        _continue.Set();

        using var response = await StartAsync("Items/Copy", "dir", id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = await GetAsync(id);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("bytesTotal").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("itemsTotal").ValueKind);
        Assert.Equal(2, status.GetProperty("itemsDone").GetInt32());
        Assert.Equal(1, status.GetProperty("bytesDone").GetInt64());
    }

    [Fact]
    public async Task Identifiers_AreValidated()
    {
        _temp.CreateFile("a/file", "x");

        using var malformed = await _client.PostAsJsonAsync("Items/Copy?operationId=1", Body("file"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Combine("b")));

        foreach (var (id, expected) in new[] { ("1", HttpStatusCode.BadRequest), (Guid.NewGuid().ToString(), HttpStatusCode.NotFound) })
        {
            using var read = await _client.GetAsync("Operations/" + id, Token);
            Assert.Equal(expected, read.StatusCode);
            using var cancelled = await _client.DeleteAsync("Operations/" + id, Token);
            Assert.Equal(expected, cancelled.StatusCode);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static object Body(string path) => new { RootId = "a", Path = path, DestinationRootId = "b" };

    private static async Task<string?> TitleAsync(HttpResponseMessage response)
    {
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("title").GetString();
    }

    private void Pause()
    {
        _paused.TrySetResult();
        _continue.Wait(TimeSpan.FromMinutes(1));
    }

    private string CreateSource(string kind)
    {
        var content = new string('x', FileSize);
        if (kind != "Extract")
        {
            _temp.CreateFile("a/file", content);
            return "file";
        }

        using var archive = new ZipArchive(File.Create(_temp.Combine("a", "pack.zip")), ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("dir/file").Open());
        writer.Write(content);
        return "pack.zip";
    }

    private Task<HttpResponseMessage> StartAsync(string url, string path, Guid id)
    {
        return _client.PostAsJsonAsync(url + "?operationId=" + id, Body(path), Token);
    }

    private async Task<JsonElement> GetAsync(Guid id)
    {
        return await _client.GetFromJsonAsync<JsonElement>("Operations/" + id, Token);
    }
}
