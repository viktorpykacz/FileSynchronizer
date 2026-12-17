using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

/// <summary>
/// A plan that would delete an unusually large part of one side must be confirmed before execution
/// (empty source folder, wrong pendrive mounted, accidental mass delete).
/// </summary>
public class MassDeletionProtectionTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly JsonSyncStateStore _stateStore;
    private readonly MockUsbDeviceWatcher _usbWatcher;
    private readonly SyncEngine _engine;

    public MassDeletionProtectionTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        _leftDir = Path.Combine(_testDir, "Left");
        _rightDir = Path.Combine(_testDir, "Right");
        Directory.CreateDirectory(_leftDir);
        Directory.CreateDirectory(_rightDir);

        _stateStore = new JsonSyncStateStore(Path.Combine(_testDir, "Snapshots"));
        _usbWatcher = new MockUsbDeviceWatcher();
        _engine = new SyncEngine(_usbWatcher, _stateStore);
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

    private static void CreateFiles(string dir, int count, string prefix = "f")
    {
        for (int i = 0; i < count; i++)
        {
            File.WriteAllText(Path.Combine(dir, $"{prefix}{i:D2}.txt"), $"content {i}");
        }
    }

    private SyncJob OneWayJob() => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.OneWayBackup,
        DeleteOrphanFilesOnTarget = true
    };

    [Fact]
    public async Task OneWay_EmptySource_RequiresConfirmation_AndExecuteRefusesWithoutIt()
    {
        CreateFiles(_rightDir, 3);
        var job = OneWayJob();

        var plan = await _engine.AnalyzeAsync(job);

        Assert.True(plan.RequiresDeletionConfirmation);
        Assert.NotEmpty(plan.Warnings);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _engine.ExecuteAsync(job, plan));
        Assert.Equal(3, Directory.GetFiles(_rightDir).Length);
    }

    [Fact]
    public async Task OneWay_ConfirmedPlan_DeletesFiles()
    {
        CreateFiles(_rightDir, 3);
        var job = OneWayJob();

        var plan = await _engine.AnalyzeAsync(job);
        plan.DeletionsConfirmed = true;
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        Assert.Empty(Directory.GetFiles(_rightDir));
    }

    [Fact]
    public async Task OneWay_DeletingMostOfTarget_RequiresConfirmation()
    {
        CreateFiles(_leftDir, 5);
        CreateFiles(_rightDir, 5);
        CreateFiles(_rightDir, 15, prefix: "orphan");

        var plan = await _engine.AnalyzeAsync(OneWayJob());

        Assert.Equal(15, plan.DeleteCount);
        Assert.True(plan.RequiresDeletionConfirmation);
    }

    [Fact]
    public async Task OneWay_FewDeletions_DoNotRequireConfirmation()
    {
        CreateFiles(_leftDir, 2);
        CreateFiles(_rightDir, 2);
        CreateFiles(_rightDir, 2, prefix: "orphan");

        var plan = await _engine.AnalyzeAsync(OneWayJob());

        Assert.Equal(2, plan.DeleteCount);
        Assert.False(plan.RequiresDeletionConfirmation);
    }

    [Fact]
    public async Task OneWay_KeepOrphans_EmptySource_DoesNotRequireConfirmation()
    {
        CreateFiles(_rightDir, 3);
        var job = OneWayJob();
        job.DeleteOrphanFilesOnTarget = false;

        var plan = await _engine.AnalyzeAsync(job);

        Assert.Equal(0, plan.DeleteCount);
        Assert.False(plan.RequiresDeletionConfirmation);
    }

    [Fact]
    public async Task TwoWay_MassDeletionOnOneSide_RequiresConfirmation()
    {
        CreateFiles(_leftDir, 12);
        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, Direction = SyncDirection.TwoWaySync };
        var baseline = await _engine.AnalyzeAsync(job);
        await _engine.ExecuteAsync(job, baseline);

        // 11 of 12 files deleted on the right (not all - the empty-side safety is a different case)
        foreach (var f in Directory.GetFiles(_rightDir).Skip(1)) File.Delete(f);

        var plan = await _engine.AnalyzeAsync(job);

        Assert.Equal(11, plan.Items.Count(i => i.Action == SyncActionType.DeleteLeft));
        Assert.True(plan.RequiresDeletionConfirmation);
    }

    [Fact]
    public async Task AutoSync_PlanRequiringConfirmation_IsNotExecuted_AndReportsFailure()
    {
        CreateFiles(_rightDir, 3);
        var job = OneWayJob();
        job.AutoSyncOnUsbConnect = true;
        job.TargetUsbVolumeSerial = "ABCD1234";

        var jobManager = new JobManager(Path.Combine(_testDir, "jobs.json"));
        await jobManager.AddJobAsync(job);

        using var service = new UsbAutoSyncService(_usbWatcher, jobManager, _engine);
        var failed = new TaskCompletionSource<UsbAutoSyncEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.AutoSyncFailed += (_, e) => failed.TrySetResult(e);
        service.AutoSyncCompleted += (_, e) => failed.TrySetException(new Exception("Auto-sync wykonał plan bez potwierdzenia"));
        service.Start();

        _usbWatcher.SimulateConnect(new DriveDeviceInfo
        {
            RootPath = @"Z:\",
            VolumeName = "TEST",
            VolumeSerialNumber = "ABCD1234",
            DriveType = DriveType.Removable,
            DriveFormat = "FAT32",
            IsReady = true
        });

        var args = await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(args.Plan);
        Assert.True(args.Plan.RequiresDeletionConfirmation);
        Assert.False(string.IsNullOrWhiteSpace(args.ErrorMessage));
        Assert.Equal(3, Directory.GetFiles(_rightDir).Length);
    }
}
