using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class SyncPlanDecisionsTests : IDisposable
{
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly SyncEngine _engine;

    public SyncPlanDecisionsTests()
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

    private string L(string rel) => Path.Combine(_leftDir, rel);
    private string R(string rel) => Path.Combine(_rightDir, rel);

    /// <summary>doc.txt synced (plus an unrelated file), then changed on both sides -> Manual conflict.</summary>
    private async Task<(SyncJob Job, SyncPlan Plan, SyncItem Item)> BothModifiedConflictAsync()
    {
        var job = TwoWayJob();
        await WriteAsync(L("doc.txt"), "base", BaseTimeUtc);
        await WriteAsync(L("other.txt"), "other", BaseTimeUtc);
        await _engine.ExecuteAsync(job, await _engine.AnalyzeAsync(job));

        await WriteAsync(L("doc.txt"), "left version", BaseTimeUtc.AddHours(1));
        await WriteAsync(R("doc.txt"), "right version!", BaseTimeUtc.AddHours(2));
        var plan = await _engine.AnalyzeAsync(job);
        var item = plan.Items.Single(i => i.RelativePath == "doc.txt");
        Assert.Equal(SyncActionType.Conflict, item.Action);
        return (job, plan, item);
    }

    [Theory]
    [InlineData(UserDecision.KeepLeft, "left version")]
    [InlineData(UserDecision.KeepRight, "right version!")]
    public async Task Conflict_KeepOneSide_ExecutesAndIsInSyncNextTime(UserDecision decision, string expected)
    {
        var (job, plan, item) = await BothModifiedConflictAsync();

        Assert.True(SyncPlanDecisions.Apply(plan, item, decision));
        Assert.Equal(0, plan.ConflictCount);
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.True(result.Success);
        Assert.Equal(expected, await File.ReadAllTextAsync(L("doc.txt")));
        Assert.Equal(expected, await File.ReadAllTextAsync(R("doc.txt")));
        Assert.Equal(0, (await _engine.AnalyzeAsync(job)).ActionRequiredCount);
    }

    [Fact]
    public async Task Conflict_KeepBoth_KeepsBothVersionsOnBothSides()
    {
        var (job, plan, item) = await BothModifiedConflictAsync();

        Assert.True(SyncPlanDecisions.Apply(plan, item, UserDecision.KeepBoth));
        Assert.Equal(SyncActionType.KeepBoth, item.Action);
        Assert.StartsWith("doc (konflikt ", item.ConflictCopyRelativePath);
        await _engine.ExecuteAsync(job, plan);

        foreach (var side in new[] { _leftDir, _rightDir })
        {
            Assert.Equal("right version!", await File.ReadAllTextAsync(Path.Combine(side, "doc.txt")));
            Assert.Equal("left version", await File.ReadAllTextAsync(Path.Combine(side, item.ConflictCopyRelativePath!)));
        }
        Assert.Equal(0, (await _engine.AnalyzeAsync(job)).ActionRequiredCount);
    }

    [Fact]
    public async Task ModifiedLeftDeletedRight_KeepRight_DeletesLeft_KeepBothNotAvailable()
    {
        var job = TwoWayJob();
        await WriteAsync(L("doc.txt"), "base", BaseTimeUtc);
        await WriteAsync(L("other.txt"), "other", BaseTimeUtc);
        await _engine.ExecuteAsync(job, await _engine.AnalyzeAsync(job));
        await WriteAsync(L("doc.txt"), "modified", BaseTimeUtc.AddHours(1));
        File.Delete(R("doc.txt"));
        var plan = await _engine.AnalyzeAsync(job);
        var item = plan.Items.Single(i => i.RelativePath == "doc.txt");

        Assert.False(SyncPlanDecisions.CanApply(item, UserDecision.KeepBoth));
        Assert.False(SyncPlanDecisions.Apply(plan, item, UserDecision.KeepBoth));
        Assert.True(SyncPlanDecisions.Apply(plan, item, UserDecision.KeepRight));
        Assert.Equal(SyncActionType.DeleteLeft, item.Action);
        await _engine.ExecuteAsync(job, plan);

        Assert.False(File.Exists(L("doc.txt")));
        Assert.Equal(0, (await _engine.AnalyzeAsync(job)).ActionRequiredCount);
    }

    [Fact]
    public async Task Skip_LeavesFilesAlone_AndConflictComesBack()
    {
        var (job, plan, item) = await BothModifiedConflictAsync();

        Assert.True(SyncPlanDecisions.Apply(plan, item, UserDecision.Skip));
        Assert.False(item.RequiresAction);
        await _engine.ExecuteAsync(job, plan);

        Assert.Equal("left version", await File.ReadAllTextAsync(L("doc.txt")));
        Assert.Equal("right version!", await File.ReadAllTextAsync(R("doc.txt")));
        var next = await _engine.AnalyzeAsync(job);
        Assert.Equal(SyncActionType.Conflict, next.Items.Single(i => i.RelativePath == "doc.txt").Action);
    }

    [Fact]
    public async Task Reset_RestoresProposal_AfterSeveralDecisions()
    {
        var (_, plan, item) = await BothModifiedConflictAsync();
        var proposedDescription = item.StatusDescription;
        Assert.False(SyncPlanDecisions.CanApply(item, UserDecision.Reset));

        SyncPlanDecisions.Apply(plan, item, UserDecision.KeepBoth);
        SyncPlanDecisions.Apply(plan, item, UserDecision.KeepLeft);
        Assert.Null(item.ConflictCopyRelativePath);
        Assert.True(SyncPlanDecisions.Apply(plan, item, UserDecision.Reset));

        Assert.Equal(SyncActionType.Conflict, item.Action);
        Assert.Equal(proposedDescription, item.StatusDescription);
        Assert.Null(item.ProposedAction);
    }

    [Fact]
    public async Task OneWay_OrphanDeletion_CanBeSkipped()
    {
        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, DeleteOrphanFilesOnTarget = true };
        await WriteAsync(L("keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(R("keep.txt"), "keep", BaseTimeUtc);
        await WriteAsync(R("orphan.txt"), "orphan", BaseTimeUtc);
        var plan = await _engine.AnalyzeAsync(job);
        var orphan = plan.Items.Single(i => i.RelativePath == "orphan.txt");
        Assert.Equal(SyncActionType.DeleteRight, orphan.Action);

        Assert.True(SyncPlanDecisions.Apply(plan, orphan, UserDecision.Skip));
        await _engine.ExecuteAsync(job, plan);

        Assert.True(File.Exists(R("orphan.txt")));
    }

    [Fact]
    public async Task InSyncOrFinishedItems_CannotBeChanged()
    {
        var (job, plan, item) = await BothModifiedConflictAsync();
        var inSync = plan.Items.Single(i => i.RelativePath == "other.txt");

        foreach (var decision in Enum.GetValues<UserDecision>())
        {
            Assert.False(SyncPlanDecisions.CanApply(inSync, decision));
        }

        SyncPlanDecisions.Apply(plan, item, UserDecision.KeepLeft);
        await _engine.ExecuteAsync(job, plan);
        Assert.Equal(ItemSyncStatus.Completed, item.Status);
        Assert.False(SyncPlanDecisions.Apply(plan, item, UserDecision.KeepRight));
    }
}
