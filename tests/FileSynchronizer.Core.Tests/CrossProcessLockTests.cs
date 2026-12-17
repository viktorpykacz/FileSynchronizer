using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// UI, interactive CLI and CLI --run must never synchronize the same job at once, and only one process
/// reacts to USB insertions. A second holder in the same process behaves like another process
/// (the lock file is opened with FileShare.None).
/// </summary>
public class CrossProcessLockTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _lockDir;
    private readonly string _leftDir;
    private readonly string _rightDir;

    public CrossProcessLockTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        _lockDir = Path.Combine(_testDir, "locks");
        _leftDir = Path.Combine(_testDir, "Left");
        _rightDir = Path.Combine(_testDir, "Right");
        Directory.CreateDirectory(_leftDir);
        Directory.CreateDirectory(_rightDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
        }
        catch { }
    }

    [Fact]
    public void Lock_IsExclusive_AndReleasedOnDispose()
    {
        var first = CrossProcessLock.TryAcquire(_lockDir, "x");
        Assert.NotNull(first);
        Assert.Null(CrossProcessLock.TryAcquire(_lockDir, "x"));
        Assert.NotNull(CrossProcessLock.TryAcquire(_lockDir, "other"));

        first.Dispose();
        first.Dispose(); // idempotent

        using var again = CrossProcessLock.TryAcquire(_lockDir, "x");
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Execute_WhenJobLockedElsewhere_Refuses_WithoutTouchingFiles_ThenWorksAfterRelease()
    {
        File.WriteAllText(Path.Combine(_leftDir, "a.txt"), "a");
        var engine = new SyncEngine(new MockUsbDeviceWatcher(), new JsonSyncStateStore(Path.Combine(_testDir, "snapshots")),
            lockDirectory: _lockDir);
        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir };
        var plan = await engine.AnalyzeAsync(job);

        using (CrossProcessLock.TryAcquire(_lockDir, $"job-{job.Id:N}"))
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ExecuteAsync(job, plan));
            Assert.Contains("inny proces", ex.Message);
            Assert.False(File.Exists(Path.Combine(_rightDir, "a.txt")));
        }

        var result = await engine.ExecuteAsync(job, plan);
        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_rightDir, "a.txt")));
    }

    [Fact]
    public void AutoSync_OnlyFirstServiceBecomesActive_SecondTakesOverAfterFirstStops()
    {
        var watcher = new MockUsbDeviceWatcher();
        var jobs = new JobManager(Path.Combine(_testDir, "jobs.json"));
        var engine = new SyncEngine(watcher, new JsonSyncStateStore(Path.Combine(_testDir, "snapshots")), lockDirectory: _lockDir);
        using var first = new UsbAutoSyncService(watcher, jobs, engine, _lockDir);
        using var second = new UsbAutoSyncService(watcher, jobs, engine, _lockDir);

        Assert.True(first.Start());
        Assert.True(first.IsActive);
        Assert.False(second.Start());
        Assert.False(second.IsActive);

        first.Stop();
        Assert.True(second.Start());
    }

    [Fact]
    public async Task SyncServices_KeepAllDataInTheGivenDirectory()
    {
        using var services = SyncServices.Create(_testDir);
        File.WriteAllText(Path.Combine(_leftDir, "a.txt"), "a");
        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, Direction = SyncDirection.TwoWaySync };
        await services.JobManager.AddJobAsync(job);

        var plan = await services.Engine.AnalyzeAsync(job);
        await services.Engine.ExecuteAsync(job, plan);

        Assert.True(File.Exists(Path.Combine(_testDir, "jobs.json")));
        Assert.True(File.Exists(Path.Combine(_testDir, "snapshots", $"{job.Id}.json")));
        Assert.Equal(_testDir, services.DataDirectory);
    }
}
