using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// Free space is checked before execution, so a pendrive is not filled up halfway through a sync.
/// The free-space source is injected: tests never depend on the real disk.
/// </summary>
public class DiskSpaceTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly JsonSyncStateStore _stateStore;

    // Free bytes reported per side; null = unknown (check skipped).
    private long? _leftFree;
    private long? _rightFree;

    public DiskSpaceTests()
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

    private SyncEngine CreateEngine() => new(new MockUsbDeviceWatcher(), _stateStore, FreeSpace);

    private long? FreeSpace(string folder)
    {
        if (folder.StartsWith(_leftDir, StringComparison.OrdinalIgnoreCase)) return _leftFree;
        if (folder.StartsWith(_rightDir, StringComparison.OrdinalIgnoreCase)) return _rightFree;
        return null;
    }

    private static void WriteBytes(string path, int size) => File.WriteAllBytes(path, new byte[size]);

    private SyncJob OneWayJob(bool atomic = true) => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.OneWayBackup,
        UseSafeAtomicCopy = atomic,
        UseTrash = false // space accounting without trash; with trash see TrashTests
    };

    [Fact]
    public async Task NotEnoughSpaceOnTarget_WarnsInAnalysis_AndExecuteRefuses()
    {
        for (int i = 0; i < 3; i++) WriteBytes(Path.Combine(_leftDir, $"f{i}.bin"), 1000);
        _rightFree = 2500;
        var engine = CreateEngine();
        var job = OneWayJob();

        var plan = await engine.AnalyzeAsync(job);

        Assert.Contains(plan.Warnings, w => w.Contains("miejsca", StringComparison.OrdinalIgnoreCase));
        await Assert.ThrowsAsync<IOException>(() => engine.ExecuteAsync(job, plan));
        Assert.Empty(Directory.GetFiles(_rightDir));
    }

    [Fact]
    public async Task EnoughSpace_Executes()
    {
        for (int i = 0; i < 3; i++) WriteBytes(Path.Combine(_leftDir, $"f{i}.bin"), 1000);
        _rightFree = 3000;
        var engine = CreateEngine();
        var job = OneWayJob();

        var plan = await engine.AnalyzeAsync(job);
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("miejsca", StringComparison.OrdinalIgnoreCase));

        var result = await engine.ExecuteAsync(job, plan);
        Assert.True(result.Success);
        Assert.Equal(3, Directory.GetFiles(_rightDir).Length);
    }

    [Theory]
    // Atomic copy writes the whole new file next to the old one before replacing it: peak = new size.
    [InlineData(true, 1100, false)]
    [InlineData(true, 1200, true)]
    // In-place copy truncates the old file first: peak = only the growth.
    [InlineData(false, 150, false)]
    [InlineData(false, 200, true)]
    public async Task OverwritingFile_NeedsSpaceAccordingToCopyMode(bool atomic, long free, bool expectedOk)
    {
        WriteBytes(Path.Combine(_rightDir, "a.bin"), 1000);
        WriteBytes(Path.Combine(_leftDir, "a.bin"), 1200);
        _rightFree = free;
        var engine = CreateEngine();
        var job = OneWayJob(atomic);

        var plan = await engine.AnalyzeAsync(job);

        if (expectedOk)
        {
            var result = await engine.ExecuteAsync(job, plan);
            Assert.True(result.Success);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => engine.ExecuteAsync(job, plan));
        }
    }

    [Fact]
    public async Task DeletionsBeforeCopies_FreeSpaceForThem()
    {
        // Items run in path order: "a-old.bin" is deleted before "b-new.bin" is copied.
        WriteBytes(Path.Combine(_leftDir, "keep.bin"), 10);
        WriteBytes(Path.Combine(_rightDir, "keep.bin"), 10);
        WriteBytes(Path.Combine(_rightDir, "a-old.bin"), 1000);
        WriteBytes(Path.Combine(_leftDir, "b-new.bin"), 1000);
        _rightFree = 100;
        var engine = CreateEngine();
        var job = OneWayJob();

        var plan = await engine.AnalyzeAsync(job);
        var result = await engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_rightDir, "b-new.bin")));
    }

    [Fact]
    public async Task UnknownFreeSpace_SkipsCheck()
    {
        WriteBytes(Path.Combine(_leftDir, "a.bin"), 1000);
        _rightFree = null;
        var engine = CreateEngine();
        var job = OneWayJob();

        var plan = await engine.AnalyzeAsync(job);
        var result = await engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
    }

    [Fact]
    public async Task TwoWay_ChecksEachSideSeparately()
    {
        WriteBytes(Path.Combine(_rightDir, "from-right.bin"), 1000);
        WriteBytes(Path.Combine(_leftDir, "from-left.bin"), 10);
        _leftFree = 500;     // too little for the copy Right -> Left
        _rightFree = 1_000_000;
        var engine = CreateEngine();
        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, Direction = SyncDirection.TwoWaySync };

        var plan = await engine.AnalyzeAsync(job);

        Assert.Contains(plan.Warnings, w => w.Contains("Left"));
        await Assert.ThrowsAsync<IOException>(() => engine.ExecuteAsync(job, plan));
    }
}
