using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class ConflictPolicyTests : IDisposable
{
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly string _snapshotsDir;
    private readonly JsonSyncStateStore _stateStore;
    private readonly SyncEngine _engine;

    public ConflictPolicyTests()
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

    private SyncJob TwoWayJob(ConflictResolutionPolicy policy) => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.TwoWaySync,
        ConflictPolicy = policy
    };

    private static async Task WriteAsync(string path, string content, DateTime mtimeUtc)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir is { Length: > 0 })
        {
            Directory.CreateDirectory(dir);
        }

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
        await WriteAsync(Path.Combine(_leftDir, relPath), content, BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, relPath), content, BaseTimeUtc);
        await SyncAsync(job);
    }

    [Fact]
    public async Task LeftWins_BothModified_CopiesLeftToRight()
    {
        var job = TwoWayJob(ConflictResolutionPolicy.LeftWins);
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit", BaseTimeUtc.AddMinutes(5));
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right edit longer", BaseTimeUtc.AddMinutes(10));

        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyLeftToRight, Assert.Single(plan.Items).Action);

        await _engine.ExecuteAsync(job, plan);

        Assert.Equal("left edit", await File.ReadAllTextAsync(Path.Combine(_rightDir, "doc.txt")));
    }

    [Fact]
    public async Task RightWins_BothModified_CopiesRightToLeft()
    {
        var job = TwoWayJob(ConflictResolutionPolicy.RightWins);
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit longer", BaseTimeUtc.AddMinutes(10));
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right edit", BaseTimeUtc.AddMinutes(5));

        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyRightToLeft, Assert.Single(plan.Items).Action);

        await _engine.ExecuteAsync(job, plan);

        Assert.Equal("right edit", await File.ReadAllTextAsync(Path.Combine(_leftDir, "doc.txt")));
    }

    [Theory]
    [InlineData(10, SyncActionType.CopyRightToLeft)]
    [InlineData(-10, SyncActionType.CopyLeftToRight)]
    public async Task NewerWins_BothModified_CopiesFromNewerSide(int rightOffsetMinutes, SyncActionType expectedAction)
    {
        var job = TwoWayJob(ConflictResolutionPolicy.NewerWins);
        await EstablishBaselineAsync(job, "doc.txt", "base");

        var leftTime = BaseTimeUtc.AddMinutes(20);
        var rightTime = leftTime.AddMinutes(rightOffsetMinutes);

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit", leftTime);
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right edit longer", rightTime);

        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(expectedAction, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task NewerWins_BothModifiedWithEqualTimestamp_LeftWins()
    {
        var job = TwoWayJob(ConflictResolutionPolicy.NewerWins);
        await EstablishBaselineAsync(job, "doc.txt", "base");

        var editTime = BaseTimeUtc.AddMinutes(10);
        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit", editTime);
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right edit longer", editTime);

        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.CopyLeftToRight, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task NewerWins_LeftModifiedRightDeleted_KeepsModifiedVersionOnBothSides()
    {
        var job = TwoWayJob(ConflictResolutionPolicy.NewerWins);
        await EstablishBaselineAsync(job, "other.txt", "unchanged");
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left modified", BaseTimeUtc.AddMinutes(10));
        File.Delete(Path.Combine(_rightDir, "doc.txt"));

        var plan = await _engine.AnalyzeAsync(job);
        var item = plan.Items.Single(i => i.RelativePath == "doc.txt");

        Assert.Equal(SyncActionType.CopyLeftToRight, item.Action);
        var description = item.StatusDescription;
        Assert.NotNull(description);
        Assert.Contains("zachowano zmodyfikowaną wersję", description);

        await _engine.ExecuteAsync(job, plan);

        Assert.True(File.Exists(Path.Combine(_leftDir, "doc.txt")));
        Assert.True(File.Exists(Path.Combine(_rightDir, "doc.txt")));
        Assert.Equal("left modified", await File.ReadAllTextAsync(Path.Combine(_rightDir, "doc.txt")));
    }

    [Fact]
    public async Task KeepBoth_BothModified_FlagsConflictLeavesFilesUntouchedAndPersistsConflict()
    {
        var job = TwoWayJob(ConflictResolutionPolicy.KeepBoth);
        await EstablishBaselineAsync(job, "doc.txt", "base");

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left edit", BaseTimeUtc.AddMinutes(5));
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right edit longer", BaseTimeUtc.AddMinutes(10));

        var plan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, Assert.Single(plan.Items).Action);

        var result = await _engine.ExecuteAsync(job, plan);

        Assert.Equal(0, result.FilesSkipped);
        Assert.Equal("left edit", await File.ReadAllTextAsync(Path.Combine(_leftDir, "doc.txt")));
        Assert.Equal("right edit longer", await File.ReadAllTextAsync(Path.Combine(_rightDir, "doc.txt")));

        var nextPlan = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, Assert.Single(nextPlan.Items).Action);
    }

    [Theory]
    [InlineData(ConflictResolutionPolicy.Manual, SyncActionType.Conflict)]
    [InlineData(ConflictResolutionPolicy.LeftWins, SyncActionType.CopyLeftToRight)]
    [InlineData(ConflictResolutionPolicy.RightWins, SyncActionType.CopyRightToLeft)]
    [InlineData(ConflictResolutionPolicy.NewerWins, SyncActionType.CopyRightToLeft)]
    [InlineData(ConflictResolutionPolicy.KeepBoth, SyncActionType.Conflict)]
    public async Task NoHistory_DifferentFileOnBothSides_ResolvesAccordingToPolicy(
        ConflictResolutionPolicy policy,
        SyncActionType expectedAction)
    {
        var job = TwoWayJob(policy);

        await WriteAsync(Path.Combine(_leftDir, "doc.txt"), "left initial", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "doc.txt"), "right initial newer", BaseTimeUtc.AddMinutes(10));

        var plan = await _engine.AnalyzeAsync(job);

        Assert.Equal(expectedAction, Assert.Single(plan.Items).Action);
    }
}
