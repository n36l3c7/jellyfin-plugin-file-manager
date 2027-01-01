using System;
using System.Collections.Generic;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Services;

namespace Jellyfin.Plugin.FileManager.Tests;

internal sealed class FakeRootProvider : IRootProvider
{
    public List<RootFolder> Roots { get; } = [];

    public IReadOnlyList<RootFolder> GetRoots() => Roots;
}

internal sealed class FakeSettings : IPluginSettings
{
    public int TrashRetentionDays { get; set; }

    public long MaxUploadSizeBytes { get; set; }
}

internal sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
