using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// Regression tests for snapshot-handling bugs that could lead to data loss in two-way sync.
/// </summary>
public class SyncRegressionTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly string _snapshotsDir;
    private readonly JsonSyncStateStore _stateStore;
    private readonly SyncEngine _engine;

    public SyncRegressionTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        _leftDir = Path.Combine(_testDir, "Left");
        _rightDir = Path.Combine(_testDir, "Right");
        _snapshotsDir = Path.Combine(_testDir, "Snapshots");

        Directory.CreateDirectory(_leftDir);
        Directory.CreateDirectory(_rightDir);
        Directory.CreateDirectory(_snapshotsDir);

        _stateStore = new JsonSyncStateStore(_snapshotsDir);
        _engine = new SyncEngine(new MockUsbDeviceWatcher(), _stateStore);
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

    private SyncJob TwoWayJob() => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.TwoWaySync,
        ConflictPolicy = ConflictResolutionPolicy.Manual
    };

    private static async Task WriteAsync(string path, string content, DateTime mtimeUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, mtimeUtc);
    }

    private async Task SyncAsync(SyncJob job)
    {
        var plan = await _engine.AnalyzeAsync(job);
        await _engine.ExecuteAsync(job, plan);
    }

    private async Task EstablishBaselineAsync(SyncJob job, string relPath, string content)
    {
        var t0 = DateTime.UtcNow.AddHours(-1);
        await WriteAsync(Path.Combine(_leftDir, relPath), content, t0);
        await WriteAsync(Path.Combine(_rightDir, relPath), content, t0);
        await SyncAsync(job);
    }

    [Fact]
    public async Task TwoWay_UnresolvedConflict_ModifiedLeftDeletedRight_LeftFileSurvivesNextRun()
    {
        var job = TwoWayJob();
        await EstablishBaselineAsync(job, "other.txt", "unchanged"); // right side must not end up empty
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit", DateTime.UtcNow);
        File.Delete(Path.Combine(_rightDir, "doc.txt"));

        var conflictPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, conflictPlan.Items.Single(i => i.RelativePath == "doc.txt").Action);
        await _engine.ExecuteAsync(job, conflictPlan); // conflict skipped

        var nextPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, nextPlan.Items.Single(i => i.RelativePath == "doc.txt").Action);
        await _engine.ExecuteAsync(job, nextPlan);

        Assert.True(File.Exists(Path.Combine(_leftDir, "doc.txt")));
    }

    [Fact]
    public async Task TwoWay_UnresolvedConflict_BothModified_StaysConflictOnNextRun()
    {
        var job = TwoWayJob();
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit", DateTime.UtcNow.AddMinutes(-5));
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right edit!", DateTime.UtcNow);

        var conflictPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, conflictPlan.Items.Single().Action);
        await _engine.ExecuteAsync(job, conflictPlan);

        var nextPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, nextPlan.Items.Single().Action);
        Assert.Equal("left edit", await File.ReadAllTextAsync(Path.Combine(_leftDir, "doc.txt")));
    }

    [Fact]
    public async Task TwoWay_AfterCopyRightToLeft_FurtherRightEdit_IsPlainCopyNotConflict()
    {
        var job = TwoWayJob();
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right v1", DateTime.UtcNow.AddMinutes(-10));
        var plan1 = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyRightToLeft, plan1.Items.Single().Action);
        await _engine.ExecuteAsync(job, plan1);

        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right v2 longer", DateTime.UtcNow);
        var plan2 = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyRightToLeft, plan2.Items.Single().Action);
    }

    [Fact]
    public async Task TwoWay_ChangedRightFolder_DoesNotDeleteLeftFiles()
    {
        var job = TwoWayJob();
        await EstablishBaselineAsync(job, "doc.txt", "base");

        var newRight = Path.Combine(_testDir, "OtherRight");
        Directory.CreateDirectory(newRight);
        job.RightPath = newRight;

        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyLeftToRight, plan.Items.Single().Action);
    }

    [Fact]
    public async Task TwoWay_EmptyRightSideWithHistory_DoesNotDeleteLeftFiles()
    {
        var job = TwoWayJob();
        await EstablishBaselineAsync(job, "a.txt", "aaa");
        await EstablishBaselineAsync(job, "b.txt", "bbb");

        // e.g. a different / freshly formatted pendrive mounted with the same label
        foreach (var f in Directory.GetFiles(_rightDir)) File.Delete(f);

        var plan = await _engine.AnalyzeAsync(job);
        Assert.DoesNotContain(plan.Items, i => i.Action == SyncActionType.DeleteLeft);
        Assert.All(plan.Items, i => Assert.Equal(SyncActionType.CopyLeftToRight, i.Action));
    }

    [Fact]
    public async Task OneWayKeptOrphan_ThenSwitchToTwoWay_DoesNotDeleteRightOnlyFile()
    {
        await WriteAsync(Path.Combine(_rightDir, "only-right.txt"), "keep me", DateTime.UtcNow);
        await WriteAsync(Path.Combine(_leftDir, "left.txt"), "left", DateTime.UtcNow);

        var job = new SyncJob
        {
            LeftPath = _leftDir,
            RightPath = _rightDir,
            Direction = SyncDirection.OneWayBackup,
            DeleteOrphanFilesOnTarget = false
        };
        await SyncAsync(job);

        job.Direction = SyncDirection.TwoWaySync;
        var plan = await _engine.AnalyzeAsync(job);

        var item = plan.Items.Single(i => i.RelativePath == "only-right.txt");
        Assert.Equal(SyncActionType.CopyRightToLeft, item.Action);
    }

    [Fact]
    public async Task SnapshotStore_LoadedEntries_AreCaseInsensitive()
    {
        var jobId = Guid.NewGuid();
        var snapshot = new SyncStateSnapshot { JobId = jobId };
        snapshot.Entries["Folder/Doc.txt"] = new FileStateEntry { RelativePath = "Folder/Doc.txt", Size = 1 };
        await _stateStore.SaveSnapshotAsync(snapshot);

        var loaded = await _stateStore.LoadSnapshotAsync(jobId);

        Assert.NotNull(loaded);
        Assert.True(loaded.Entries.ContainsKey("folder/doc.txt"));
    }

    [Fact]
    public async Task Scanner_SkipsLeftoverTempFilesAndNestedExcludedFolders()
    {
        await WriteAsync(Path.Combine(_leftDir, "keep.txt"), "x", DateTime.UtcNow);
        await WriteAsync(Path.Combine(_leftDir, "keep.txt.synctmp_0123456789abcdef"), "partial", DateTime.UtcNow);
        await WriteAsync(Path.Combine(_leftDir, "project", ".git", "config"), "git", DateTime.UtcNow);
        await WriteAsync(Path.Combine(_leftDir, "project", "main.cs"), "code", DateTime.UtcNow);

        var files = await FileScanner.ScanDirectoryAsync(_leftDir, new SyncJob().ExcludePatterns, Array.Empty<string>());

        Assert.Equal(new[] { "keep.txt", "project/main.cs" }, files.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public async Task JobManager_ConcurrentSaves_DoNotThrow()
    {
        var manager = new JobManager(Path.Combine(_testDir, "jobs.json"));
        var jobs = Enumerable.Range(0, 20).Select(i => new SyncJob { Name = $"Job {i}" }).ToList();

        await Task.WhenAll(jobs.Select(j => Task.Run(() => manager.UpdateJobAsync(j))));

        var reloaded = new JobManager(Path.Combine(_testDir, "jobs.json"));
        await reloaded.LoadJobsAsync();
        Assert.Equal(20, reloaded.GetAllJobs().Count);
    }
}
