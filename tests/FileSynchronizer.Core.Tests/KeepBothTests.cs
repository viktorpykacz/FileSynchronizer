using System.IO;
using System.Text.RegularExpressions;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// ConflictResolutionPolicy.KeepBoth: the newer version keeps the name on both sides, the older one is kept
/// on both sides as "name (konflikt yyyy-MM-dd HHmm).ext" next to it.
/// </summary>
public class KeepBothTests : IDisposable
{
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Regex ConflictName = new(@"^doc \(konflikt \d{4}-\d{2}-\d{2} \d{4}\)\.txt$");

    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly SyncEngine _engine;

    public KeepBothTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        _leftDir = Path.Combine(_testDir, "Left");
        _rightDir = Path.Combine(_testDir, "Right");
        Directory.CreateDirectory(_leftDir);
        Directory.CreateDirectory(_rightDir);
        _engine = new SyncEngine(new MockUsbDeviceWatcher(), new JsonSyncStateStore(Path.Combine(_testDir, "Snapshots")));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
        }
        catch { }
    }

    private SyncJob Job() => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.TwoWaySync,
        ConflictPolicy = ConflictResolutionPolicy.KeepBoth
    };

    private static async Task WriteAsync(string path, string content, DateTime mtimeUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, mtimeUtc);
    }

    private async Task<SyncPlan> SyncAsync(SyncJob job)
    {
        var plan = await _engine.AnalyzeAsync(job);
        await _engine.ExecuteAsync(job, plan);
        return plan;
    }

    /// <summary>Synced "sub/doc.txt" plus an unrelated file, then both sides modify doc.txt.</summary>
    private async Task<SyncJob> ModifiedOnBothSidesAsync(bool leftIsNewer)
    {
        var job = Job();
        await WriteAsync(Path.Combine(_leftDir, "sub", "doc.txt"), "base", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "other.txt"), "other", BaseTimeUtc);
        await SyncAsync(job);

        await WriteAsync(Path.Combine(_leftDir, "sub", "doc.txt"), "left version", BaseTimeUtc.AddHours(leftIsNewer ? 2 : 1));
        await WriteAsync(Path.Combine(_rightDir, "sub", "doc.txt"), "right version!", BaseTimeUtc.AddHours(leftIsNewer ? 1 : 2));
        return job;
    }

    private static string SingleConflictCopy(string side)
    {
        var copies = Directory.GetFiles(Path.Combine(side, "sub")).Select(Path.GetFileName).Where(n => n != "doc.txt").ToList();
        var name = Assert.Single(copies);
        Assert.Matches(ConflictName, name);
        return Path.Combine(side, "sub", name!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ModifiedOnBothSides_NewerKeepsName_OlderKeptAsConflictCopyOnBothSides(bool leftIsNewer)
    {
        var job = await ModifiedOnBothSidesAsync(leftIsNewer);
        var (newer, older) = leftIsNewer ? ("left version", "right version!") : ("right version!", "left version");

        var plan = await _engine.AnalyzeAsync(job);
        var item = plan.Items.Single(i => i.RelativePath == "sub/doc.txt");
        Assert.Equal(SyncActionType.KeepBoth, item.Action);
        Assert.True(item.RequiresAction);
        Assert.Equal(0, plan.ConflictCount);
        Assert.Equal("left version".Length + "right version!".Length, plan.TotalBytesToTransfer);

        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        foreach (var side in new[] { _leftDir, _rightDir })
        {
            Assert.Equal(newer, await File.ReadAllTextAsync(Path.Combine(side, "sub", "doc.txt")));
            Assert.Equal(older, await File.ReadAllTextAsync(SingleConflictCopy(side)));
        }
        Assert.Equal(Path.GetFileName(SingleConflictCopy(_leftDir)), Path.GetFileName(SingleConflictCopy(_rightDir)));

        var next = await _engine.AnalyzeAsync(job);
        Assert.Equal(0, next.ActionRequiredCount);
        Assert.Equal(0, next.ConflictCount);
    }

    [Fact]
    public async Task NoHistory_DifferentFiles_KeepsBoth()
    {
        await WriteAsync(Path.Combine(_leftDir, "sub", "doc.txt"), "left", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "sub", "doc.txt"), "right side", BaseTimeUtc.AddHours(1));

        var plan = await SyncAsync(Job());

        Assert.Equal(SyncActionType.KeepBoth, plan.Items.Single().Action);
        Assert.Equal("right side", await File.ReadAllTextAsync(Path.Combine(_leftDir, "sub", "doc.txt")));
        Assert.Equal("left", await File.ReadAllTextAsync(SingleConflictCopy(_rightDir)));
    }

    [Fact]
    public async Task ModifiedLeft_DeletedRight_KeepsModifiedVersion()
    {
        var job = Job();
        await WriteAsync(Path.Combine(_leftDir, "sub", "doc.txt"), "base", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "other.txt"), "other", BaseTimeUtc);
        await SyncAsync(job);
        await WriteAsync(Path.Combine(_leftDir, "sub", "doc.txt"), "modified", BaseTimeUtc.AddHours(1));
        File.Delete(Path.Combine(_rightDir, "sub", "doc.txt"));

        var plan = await SyncAsync(job);

        Assert.Equal(SyncActionType.CopyLeftToRight, plan.Items.Single(i => i.RelativePath == "sub/doc.txt").Action);
        Assert.Equal("modified", await File.ReadAllTextAsync(Path.Combine(_rightDir, "sub", "doc.txt")));
    }

    [Fact]
    public async Task WinnerUnreadable_ItemFails_LoserStaysInPlace_AndConflictRemainsForNextRun()
    {
        var job = await ModifiedOnBothSidesAsync(leftIsNewer: true);
        var plan = await _engine.AnalyzeAsync(job);

        SyncResult result;
        await using (new FileStream(Path.Combine(_leftDir, "sub", "doc.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await _engine.ExecuteAsync(job, plan);
        }

        Assert.False(result.Success);
        Assert.Equal(ItemSyncStatus.Failed, plan.Items.Single(i => i.RelativePath == "sub/doc.txt").Status);
        Assert.Equal("right version!", await File.ReadAllTextAsync(Path.Combine(_rightDir, "sub", "doc.txt")));
        Assert.Equal(new[] { "doc.txt" }, Directory.GetFiles(Path.Combine(_rightDir, "sub")).Select(Path.GetFileName));

        var next = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.KeepBoth, next.Items.Single(i => i.RelativePath == "sub/doc.txt").Action);
    }
}
