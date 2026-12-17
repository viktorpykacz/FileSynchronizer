using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// Execution-phase tests for <see cref="SyncEngine.ExecuteAsync"/>: cancellation, read-only targets,
/// timestamps, atomic copy temporary files, source read failures, and job status updates.
/// </summary>
public class ExecutionTests : IDisposable
{
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly string _snapshotsDir;
    private readonly JsonSyncStateStore _stateStore;
    private readonly SyncEngine _engine;

    public ExecutionTests()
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
                foreach (var file in Directory.EnumerateFiles(_testDir, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                }

                Directory.Delete(_testDir, true);
            }
        }
        catch { }
    }

    private SyncJob OneWayJob(bool deleteOrphans = true, bool useSafeAtomicCopy = true) => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.OneWayBackup,
        DeleteOrphanFilesOnTarget = deleteOrphans,
        UseSafeAtomicCopy = useSafeAtomicCopy
    };

    private SyncJob TwoWayJob() => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.TwoWaySync,
        ConflictPolicy = ConflictResolutionPolicy.Manual
    };

    private static async Task WriteAsync(string path, string content, DateTime mtimeUtc)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, mtimeUtc);
    }

    private static void SetReadOnly(string path)
    {
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
    }

    private sealed class CancelOnFirstReport : IProgress<SyncProgressReport>
    {
        private readonly CancellationTokenSource _cts;
        private int _cancelled;

        public CancelOnFirstReport(CancellationTokenSource cts)
        {
            _cts = cts;
        }

        public void Report(SyncProgressReport value)
        {
            if (value.BytesTransferred > 0 && Interlocked.Exchange(ref _cancelled, 1) == 0)
            {
                _cts.Cancel();
            }
        }
    }

    [Fact]
    public async Task TwoWay_CancelAfterFirstFile_PersistsCompletedFileInSnapshotAndLeavesRemainingForNextRun()
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "content a", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "b.txt"), "content b", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "c.txt"), "content c", BaseTimeUtc);

        var job = TwoWayJob();
        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(3, plan.Items.Count);

        using var cts = new CancellationTokenSource();
        var progress = new CancelOnFirstReport(cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _engine.ExecuteAsync(job, plan, progress, cts.Token));

        var rightFiles = Directory.GetFiles(_rightDir, "*", SearchOption.AllDirectories);
        var copiedFullPath = Assert.Single(rightFiles);
        var copiedName = Path.GetFileName(copiedFullPath);
        Assert.Equal("a.txt", copiedName);
        Assert.Equal("content a", await File.ReadAllTextAsync(copiedFullPath));

        var snapshot = await _stateStore.LoadSnapshotAsync(job.Id);
        Assert.NotNull(snapshot);
        Assert.Single(snapshot.Entries);
        Assert.True(snapshot.Entries.ContainsKey(copiedName));

        var nextPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(3, nextPlan.Items.Count);
        Assert.Equal(SyncActionType.InSync, nextPlan.Items.Single(i => i.RelativePath == copiedName).Action);
        var remaining = nextPlan.Items.Where(i => i.RelativePath != copiedName).ToList();
        Assert.Equal(2, remaining.Count);
        Assert.All(remaining, i => Assert.Equal(SyncActionType.CopyLeftToRight, i.Action));
    }

    [Fact]
    public async Task OneWay_ReadOnlyTargetFile_ClearsReadOnlyAndOverwritesWithLeftContent()
    {
        var leftPath = Path.Combine(_leftDir, "doc.txt");
        var rightPath = Path.Combine(_rightDir, "doc.txt");

        await WriteAsync(rightPath, "older right content", BaseTimeUtc);
        SetReadOnly(rightPath);

        await WriteAsync(leftPath, "newer left content!", BaseTimeUtc.AddMinutes(10));

        var job = OneWayJob();
        var plan = await _engine.AnalyzeAsync(job);
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        Assert.Equal("newer left content!", await File.ReadAllTextAsync(rightPath));
    }

    [Fact]
    public async Task OneWay_DeleteOrphans_DeletesReadOnlyOrphanOnTarget()
    {
        await WriteAsync(Path.Combine(_leftDir, "keep1.txt"), "keep 1", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "keep2.txt"), "keep 2", BaseTimeUtc);

        await WriteAsync(Path.Combine(_rightDir, "keep1.txt"), "keep 1", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "keep2.txt"), "keep 2", BaseTimeUtc);
        var orphanPath = Path.Combine(_rightDir, "orphan.txt");
        await WriteAsync(orphanPath, "read-only orphan", BaseTimeUtc);
        SetReadOnly(orphanPath);

        var job = OneWayJob(deleteOrphans: true);
        var plan = await _engine.AnalyzeAsync(job);
        Assert.False(plan.RequiresDeletionConfirmation);

        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        Assert.Equal(1, result.FilesDeleted);
        Assert.False(File.Exists(orphanPath));
        Assert.True(File.Exists(Path.Combine(_rightDir, "keep1.txt")));
        Assert.True(File.Exists(Path.Combine(_rightDir, "keep2.txt")));
    }

    [Fact]
    public async Task Copy_PreservesCreationTimeUtcAndLastWriteTimeUtc()
    {
        var creationUtc = new DateTime(2020, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var lastWriteUtc = new DateTime(2021, 6, 2, 11, 30, 0, DateTimeKind.Utc);

        var leftPath = Path.Combine(_leftDir, "dated.txt");
        await File.WriteAllTextAsync(leftPath, "file with explicit timestamps");
        File.SetCreationTimeUtc(leftPath, creationUtc);
        File.SetLastWriteTimeUtc(leftPath, lastWriteUtc);

        var job = OneWayJob();
        var plan = await _engine.AnalyzeAsync(job);
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        var rightPath = Path.Combine(_rightDir, "dated.txt");
        Assert.True(File.Exists(rightPath));

        var copiedCreationDiff = (File.GetCreationTimeUtc(rightPath) - creationUtc).Duration();
        var copiedLastWriteDiff = (File.GetLastWriteTimeUtc(rightPath) - lastWriteUtc).Duration();
        Assert.InRange(copiedCreationDiff, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Assert.InRange(copiedLastWriteDiff, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Execute_MultipleFilesInSubfolders_LeavesNoSyncTmpFiles()
    {
        var relativePaths = new[]
        {
            "a/file1.txt",
            "a/file2.txt",
            "a/deep/file3.txt",
            "b/file4.txt",
            "b/nested/more/file5.txt"
        };

        foreach (var relPath in relativePaths)
        {
            await WriteAsync(Path.Combine(_leftDir, relPath), $"content of {relPath}", BaseTimeUtc);
        }

        var job = OneWayJob(useSafeAtomicCopy: true);
        var plan = await _engine.AnalyzeAsync(job);
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        Assert.Equal(5, result.FilesCopied);

        var rightFiles = Directory.GetFiles(_rightDir, "*", SearchOption.AllDirectories);
        Assert.Equal(5, rightFiles.Length);
        Assert.DoesNotContain(
            rightFiles,
            path => Path.GetFileName(path).Contains(SyncEngine.TempFileMarker, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OneWay_LockedSourceFile_MarksItemFailedContinuesOtherFilesAndRetriesOnNextAnalyze()
    {
        var lockedLeftPath = Path.Combine(_leftDir, "locked.txt");
        var okLeftPath = Path.Combine(_leftDir, "ok.txt");
        await WriteAsync(lockedLeftPath, "locked content", BaseTimeUtc);
        await WriteAsync(okLeftPath, "ok content", BaseTimeUtc);

        var job = OneWayJob();
        var plan = await _engine.AnalyzeAsync(job);

        SyncResult result;
        await using (var lockStream = new FileStream(lockedLeftPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await _engine.ExecuteAsync(job, plan);
        }

        Assert.False(result.Success);
        Assert.Equal(1, result.ErrorsCount);

        var lockedItem = plan.Items.Single(i => i.RelativePath == "locked.txt");
        Assert.Equal(ItemSyncStatus.Failed, lockedItem.Status);
        Assert.False(string.IsNullOrWhiteSpace(lockedItem.ErrorMessage));

        var okRightPath = Path.Combine(_rightDir, "ok.txt");
        Assert.True(File.Exists(okRightPath));
        Assert.Equal("ok content", await File.ReadAllTextAsync(okRightPath));

        Assert.False(File.Exists(Path.Combine(_rightDir, "locked.txt")));
        var rightFiles = Directory.GetFiles(_rightDir, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(
            rightFiles,
            path => Path.GetFileName(path).Contains(SyncEngine.TempFileMarker, StringComparison.OrdinalIgnoreCase));

        var nextPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyLeftToRight, nextPlan.Items.Single(i => i.RelativePath == "locked.txt").Action);
    }

    [Fact]
    public async Task Execute_UseSafeAtomicCopyFalse_CopiesContentWithoutSyncTmpFiles()
    {
        await WriteAsync(Path.Combine(_leftDir, "plain.txt"), "non-atomic copy content", BaseTimeUtc);

        var job = OneWayJob(useSafeAtomicCopy: false);
        var plan = await _engine.AnalyzeAsync(job);
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        var rightPath = Path.Combine(_rightDir, "plain.txt");
        Assert.True(File.Exists(rightPath));
        Assert.Equal("non-atomic copy content", await File.ReadAllTextAsync(rightPath));

        var rightFiles = Directory.GetFiles(_rightDir, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(
            rightFiles,
            path => Path.GetFileName(path).Contains(SyncEngine.TempFileMarker, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Execute_Success_UpdatesJobLastSyncTimeUtcAndSuccessStatus()
    {
        await WriteAsync(Path.Combine(_leftDir, "ok.txt"), "hello", BaseTimeUtc);

        var job = OneWayJob();
        var plan = await _engine.AnalyzeAsync(job);
        await _engine.ExecuteAsync(job, plan);

        var nowUtc = DateTime.UtcNow;
        Assert.NotNull(job.LastSyncTimeUtc);
        Assert.InRange(job.LastSyncTimeUtc.Value, nowUtc.AddMinutes(-1), nowUtc.AddSeconds(5));

        Assert.NotNull(job.LastSyncStatus);
        Assert.StartsWith("Ukończono pomyślnie", job.LastSyncStatus);
    }

    [Fact]
    public async Task Execute_WithLockedFileError_UpdatesJobLastSyncTimeUtcAndErrorStatus()
    {
        var lockedLeftPath = Path.Combine(_leftDir, "locked.txt");
        await WriteAsync(lockedLeftPath, "locked content", BaseTimeUtc);
        await WriteAsync(Path.Combine(_leftDir, "ok.txt"), "ok content", BaseTimeUtc);

        var job = OneWayJob();
        var plan = await _engine.AnalyzeAsync(job);

        await using (var lockStream = new FileStream(lockedLeftPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await _engine.ExecuteAsync(job, plan);
        }

        var nowUtc = DateTime.UtcNow;
        Assert.NotNull(job.LastSyncTimeUtc);
        Assert.InRange(job.LastSyncTimeUtc.Value, nowUtc.AddMinutes(-1), nowUtc.AddSeconds(5));

        Assert.NotNull(job.LastSyncStatus);
        Assert.StartsWith("Zakończono z błędami", job.LastSyncStatus);
    }
}
