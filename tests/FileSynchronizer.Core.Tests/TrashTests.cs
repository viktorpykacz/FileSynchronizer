using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// Deleted and overwritten files go to "&lt;side&gt;/.sync/Kosz/&lt;run stamp&gt;/&lt;relative path&gt;" instead of
/// being lost, and old trash runs are removed after the retention period.
/// </summary>
public class TrashTests : IDisposable
{
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly JsonSyncStateStore _stateStore;
    private long? _rightFree;

    public TrashTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        _leftDir = Path.Combine(_testDir, "Left");
        _rightDir = Path.Combine(_testDir, "Right");
        Directory.CreateDirectory(_leftDir);
        Directory.CreateDirectory(_rightDir);
        _stateStore = new JsonSyncStateStore(Path.Combine(_testDir, "Snapshots"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, true);
            }
        }
        catch { }
    }

    private SyncEngine CreateEngine() => new(new MockUsbDeviceWatcher(), _stateStore,
        folder => folder.StartsWith(_rightDir, StringComparison.OrdinalIgnoreCase) ? _rightFree : null);

    private static async Task WriteAsync(string path, string content, DateTime mtimeUtc)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, mtimeUtc);
    }

    private SyncJob OneWayJob(bool useTrash = true) => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.OneWayBackup,
        DeleteOrphanFilesOnTarget = true,
        UseTrash = useTrash
    };

    private static string TrashRoot(string side) => Path.Combine(side, ".sync", "Kosz");

    private static string[] TrashFiles(string side) =>
        Directory.Exists(TrashRoot(side)) ? Directory.GetFiles(TrashRoot(side), "*", SearchOption.AllDirectories) : Array.Empty<string>();

    private async Task<SyncResult> SyncAsync(SyncJob job)
    {
        var engine = CreateEngine();
        var plan = await engine.AnalyzeAsync(job);
        return await engine.ExecuteAsync(job, plan);
    }

    [Fact]
    public async Task DeletedOrphan_IsMovedToTrash_WithRelativePath()
    {
        await WriteAsync(Path.Combine(_leftDir, "keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "sub", "dir", "orphan.txt"), "orphan content", BaseTimeUtc);

        var result = await SyncAsync(OneWayJob());

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_rightDir, "sub", "dir", "orphan.txt")));
        var trashed = Assert.Single(TrashFiles(_rightDir));
        Assert.EndsWith(Path.Combine("sub", "dir", "orphan.txt"), trashed);
        Assert.Equal("orphan content", await File.ReadAllTextAsync(trashed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverwrittenFile_OldVersionGoesToTrash_NewKeepsSourceTimestamps(bool atomicCopy)
    {
        var newTime = BaseTimeUtc.AddDays(1);
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "old version", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "new version!", newTime);
        var job = OneWayJob();
        job.UseSafeAtomicCopy = atomicCopy;

        var result = await SyncAsync(job);

        Assert.True(result.Success);
        var target = Path.Combine(_rightDir, "doc.txt");
        Assert.Equal("new version!", await File.ReadAllTextAsync(target));
        Assert.InRange((File.GetLastWriteTimeUtc(target) - newTime).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
        var trashed = Assert.Single(TrashFiles(_rightDir));
        Assert.Equal("old version", await File.ReadAllTextAsync(trashed));
    }

    [Fact]
    public async Task NewFile_DoesNotCreateTrash()
    {
        await WriteAsync(Path.Combine(_leftDir, "new.txt"), "new", BaseTimeUtc);

        await SyncAsync(OneWayJob());

        Assert.False(Directory.Exists(Path.Combine(_rightDir, ".sync")));
    }

    [Fact]
    public async Task TrashDisabled_DeletesPermanently()
    {
        await WriteAsync(Path.Combine(_leftDir, "keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "orphan.txt"), "orphan", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "new version!", BaseTimeUtc.AddDays(1));
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "old version", BaseTimeUtc);

        var result = await SyncAsync(OneWayJob(useTrash: false));

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_rightDir, "orphan.txt")));
        Assert.False(Directory.Exists(Path.Combine(_rightDir, ".sync")));
    }

    [Fact]
    public async Task TrashFolder_IsNeverSynchronized_EvenWithoutExcludePatterns()
    {
        await WriteAsync(Path.Combine(_leftDir, "keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "orphan.txt"), "orphan", BaseTimeUtc);
        var job = new SyncJob
        {
            LeftPath = _leftDir,
            RightPath = _rightDir,
            Direction = SyncDirection.TwoWaySync,
            ExcludePatterns = new List<string>()
        };
        await SyncAsync(job); // orphan.txt copied to left (two-way, new on right)
        File.Delete(Path.Combine(_rightDir, "orphan.txt"));
        await SyncAsync(job); // deleted on right -> moved to left trash

        Assert.Single(TrashFiles(_leftDir));
        var plan = await CreateEngine().AnalyzeAsync(job);
        Assert.DoesNotContain(plan.Items, i => i.RelativePath.StartsWith(".sync", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, plan.ActionRequiredCount);
    }

    [Fact]
    public async Task TwoWay_DeleteLeft_GoesToLeftTrash()
    {
        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, Direction = SyncDirection.TwoWaySync };
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "a", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "b.txt"), "b", BaseTimeUtc);
        await SyncAsync(job);

        File.Delete(Path.Combine(_rightDir, "a.txt"));
        var result = await SyncAsync(job);

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_leftDir, "a.txt")));
        var trashed = Assert.Single(TrashFiles(_leftDir));
        Assert.Equal("a", await File.ReadAllTextAsync(trashed));
    }

    [Fact]
    public async Task OldTrashRuns_AreRemovedAfterRetention_RecentAndForeignFoldersKept()
    {
        var oldRun = Path.Combine(TrashRoot(_rightDir), "2000-01-01_000000");
        var recentRun = Path.Combine(TrashRoot(_rightDir), DateTime.Now.AddDays(-2).ToString("yyyy-MM-dd_HHmmss"));
        var foreign = Path.Combine(TrashRoot(_rightDir), "moje-rzeczy");
        await WriteAsync(Path.Combine(oldRun, "x.txt"), "old", BaseTimeUtc);
        await WriteAsync(Path.Combine(recentRun, "y.txt"), "recent", BaseTimeUtc);
        await WriteAsync(Path.Combine(foreign, "z.txt"), "foreign", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "new.txt"), "new", BaseTimeUtc);
        var job = OneWayJob();
        job.TrashRetentionDays = 30;

        await SyncAsync(job);

        Assert.False(Directory.Exists(oldRun));
        Assert.True(Directory.Exists(recentRun));
        Assert.True(Directory.Exists(foreign));
    }

    [Fact]
    public async Task WithTrash_DeletionsDoNotFreeSpace()
    {
        // Same as DiskSpaceTests.DeletionsBeforeCopies_FreeSpaceForThem, but the deleted file only moves to
        // the trash on the same volume - it still occupies the space, so the copy does not fit.
        await WriteAsync(Path.Combine(_leftDir, "keep.bin"), "k", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "keep.bin"), "k", BaseTimeUtc);
        File.WriteAllBytes(Path.Combine(_rightDir, "a-old.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(_leftDir, "b-new.bin"), new byte[1000]);
        _rightFree = 100;
        var engine = CreateEngine();
        var job = OneWayJob();

        var plan = await engine.AnalyzeAsync(job);

        await Assert.ThrowsAsync<IOException>(() => engine.ExecuteAsync(job, plan));
    }
}
