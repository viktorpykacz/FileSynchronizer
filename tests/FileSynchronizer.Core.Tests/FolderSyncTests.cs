using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class FolderSyncTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly SyncEngine _engine;

    public FolderSyncTests()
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

    private string L(string rel) => Path.Combine(_leftDir, rel);
    private string R(string rel) => Path.Combine(_rightDir, rel);

    private static void Write(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private SyncJob OneWay(bool mirror = true) => new() { LeftPath = _leftDir, RightPath = _rightDir, DeleteOrphanFilesOnTarget = mirror };
    private SyncJob TwoWay() => new() { LeftPath = _leftDir, RightPath = _rightDir, Direction = SyncDirection.TwoWaySync };

    private async Task<SyncPlan> SyncAsync(SyncJob job)
    {
        var plan = await _engine.AnalyzeAsync(job);
        plan.DeletionsConfirmed = true;
        await _engine.ExecuteAsync(job, plan);
        return plan;
    }

    [Fact]
    public async Task OneWay_EmptyNestedFolder_IsCreatedOnTarget_ThenNothingToDo()
    {
        Write(L("keep.txt"));
        Directory.CreateDirectory(L(Path.Combine("a", "b")));

        var plan = await SyncAsync(OneWay());

        Assert.True(plan.HasWork);
        Assert.True(Directory.Exists(R(Path.Combine("a", "b"))));
        Assert.False((await _engine.AnalyzeAsync(OneWay())).HasWork);
    }

    [Fact]
    public async Task OneWay_Mirror_RemovesOrphanFolders_AfterTheirFiles()
    {
        Write(L("keep.txt"));
        Write(R("keep.txt"));
        Write(R(Path.Combine("old", "sub", "file.txt")));
        Directory.CreateDirectory(R("emptyOrphan"));

        await SyncAsync(OneWay());

        Assert.False(Directory.Exists(R("old")));
        Assert.False(Directory.Exists(R("emptyOrphan")));
        Assert.True(File.Exists(R("keep.txt")));
    }

    [Fact]
    public async Task OneWay_WithoutMirror_KeepsOrphanFolders()
    {
        Write(L("keep.txt"));
        Directory.CreateDirectory(R("orphan"));

        await SyncAsync(OneWay(mirror: false));

        Assert.True(Directory.Exists(R("orphan")));
    }

    [Fact]
    public async Task TwoWay_NewEmptyFolderOnRight_IsCreatedOnLeft()
    {
        Write(L("keep.txt"));
        Directory.CreateDirectory(R("fromStick"));

        await SyncAsync(TwoWay());

        Assert.True(Directory.Exists(L("fromStick")));
        Assert.False((await _engine.AnalyzeAsync(TwoWay())).HasWork);
    }

    [Fact]
    public async Task TwoWay_FolderDeletedOnLeft_IsRemovedOnRight_WithItsFiles()
    {
        var job = TwoWay();
        Write(L("keep.txt"));
        Write(L(Path.Combine("project", "doc.txt")));
        Directory.CreateDirectory(L(Path.Combine("project", "empty")));
        await SyncAsync(job);
        Assert.True(Directory.Exists(R(Path.Combine("project", "empty"))));

        Directory.Delete(L("project"), recursive: true);
        await SyncAsync(job);

        Assert.False(Directory.Exists(R("project")));
        Assert.False(Directory.Exists(L("project")));
        Assert.False((await _engine.AnalyzeAsync(job)).HasWork);
    }

    [Fact]
    public async Task TwoWay_FolderDeletedOnLeft_ButNewFileAddedOnRight_IsKept()
    {
        var job = TwoWay();
        Write(L("keep.txt"));
        Directory.CreateDirectory(L("shared"));
        await SyncAsync(job);

        Directory.Delete(L("shared"));
        Write(R(Path.Combine("shared", "new.txt")), "new");
        await SyncAsync(job);

        Assert.Equal("new", File.ReadAllText(R(Path.Combine("shared", "new.txt"))));
        Assert.Equal("new", File.ReadAllText(L(Path.Combine("shared", "new.txt"))));
    }

    [Fact]
    public async Task TwoWay_DeletedFolderHoldingExcludedFiles_IsKept_AndNotRecreatedOnTheOtherSide()
    {
        var job = TwoWay();
        Write(L("keep.txt"));
        Directory.CreateDirectory(L("repo"));
        await SyncAsync(job);
        Write(R(Path.Combine("repo", "cache.tmp"))); // excluded by default patterns

        Directory.Delete(L("repo"));
        await SyncAsync(job);

        Assert.True(File.Exists(R(Path.Combine("repo", "cache.tmp"))));
        await SyncAsync(job);
        Assert.False(Directory.Exists(L("repo")));
    }

    [Fact]
    public async Task SyncFoldersOff_OrOnlyThesePatterns_DoNotCreateEmptyFolders()
    {
        Write(L("keep.txt"));
        Directory.CreateDirectory(L("empty"));
        var off = OneWay();
        off.SyncFolders = false;
        var include = OneWay();
        include.IncludePatterns = new List<string> { "*.txt" };

        Assert.Empty((await _engine.AnalyzeAsync(off)).FolderActions);
        Assert.Empty((await _engine.AnalyzeAsync(include)).FolderActions);
    }
}
