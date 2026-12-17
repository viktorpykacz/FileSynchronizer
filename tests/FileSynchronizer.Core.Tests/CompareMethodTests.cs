using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class CompareMethodTests : IDisposable
{
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly string _snapshotsDir;
    private readonly JsonSyncStateStore _stateStore;
    private readonly SyncEngine _engine;

    public CompareMethodTests()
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

    private SyncJob OneWayJob(CompareMethod method) => new()
    {
        LeftPath = _leftDir,
        RightPath = _rightDir,
        Direction = SyncDirection.OneWayBackup,
        CompareMethod = method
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

    [Fact]
    public async Task SizeAndDate_SameSizeAndTimestampDifferentContent_ReportsInSync()
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "aaaa", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "bbbb", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.SizeAndDate));

        Assert.Equal(SyncActionType.InSync, Assert.Single(plan.Items).Action);
    }

    [Theory]
    [InlineData(1, SyncActionType.InSync)]
    [InlineData(3, SyncActionType.CopyLeftToRight)]
    public async Task SizeAndDate_TimestampTolerance_RespectsTwoSecondThreshold(
        int secondsDifference,
        SyncActionType expectedAction)
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "aaaa", BaseTimeUtc.AddSeconds(secondsDifference));
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "aaaa", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.SizeAndDate));

        Assert.Equal(expectedAction, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task SizeAndDateWithHashFallback_SameSizeAndMatchingTimestamp_SkipsHashingAndReportsInSync()
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "aaaa", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "bbbb", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.SizeAndDateWithHashFallback));
        var item = Assert.Single(plan.Items);

        Assert.Equal(SyncActionType.InSync, item.Action);
        Assert.Null(item.LeftFile?.Hash);
        Assert.Null(item.RightFile?.Hash);
    }

    [Theory]
    [InlineData("aaaa", "aaaa", SyncActionType.InSync)]
    [InlineData("aaaa", "bbbb", SyncActionType.CopyLeftToRight)]
    public async Task SizeAndDateWithHashFallback_DifferentTimestampsByOneHour_ComparesContentHash(
        string leftContent,
        string rightContent,
        SyncActionType expectedAction)
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), leftContent, BaseTimeUtc.AddHours(1));
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), rightContent, BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.SizeAndDateWithHashFallback));

        Assert.Equal(expectedAction, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task HashOnly_SameSizeAndTimestampDifferentContent_CopiesLeftToRight()
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "aaaa", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "bbbb", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.HashOnly));

        Assert.Equal(SyncActionType.CopyLeftToRight, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task HashOnly_SameContentDifferentTimestamps_ReportsInSync()
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "aaaa", BaseTimeUtc.AddHours(2));
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "aaaa", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.HashOnly));

        Assert.Equal(SyncActionType.InSync, Assert.Single(plan.Items).Action);
    }

    [Theory]
    [InlineData(CompareMethod.SizeAndDate)]
    [InlineData(CompareMethod.SizeAndDateWithHashFallback)]
    [InlineData(CompareMethod.HashOnly)]
    public async Task AllCompareMethods_DifferentFileLengths_CopiesLeftToRight(CompareMethod method)
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "longer", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "short", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(method));

        Assert.Equal(SyncActionType.CopyLeftToRight, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task HashOnly_AfterAnalysis_PopulatesSixteenCharHexHashesOnBothSides()
    {
        await WriteAsync(Path.Combine(_leftDir, "a.txt"), "aaaa", BaseTimeUtc);
        await WriteAsync(Path.Combine(_rightDir, "a.txt"), "bbbb", BaseTimeUtc);

        var plan = await _engine.AnalyzeAsync(OneWayJob(CompareMethod.HashOnly));
        var item = Assert.Single(plan.Items);

        var leftFile = item.LeftFile;
        var rightFile = item.RightFile;
        Assert.NotNull(leftFile);
        Assert.NotNull(rightFile);

        var leftHash = leftFile.Hash;
        var rightHash = rightFile.Hash;
        Assert.NotNull(leftHash);
        Assert.NotNull(rightHash);
        Assert.Equal(16, leftHash.Length);
        Assert.Equal(16, rightHash.Length);
        Assert.Matches("^[0-9A-Fa-f]{16}$", leftHash);
        Assert.Matches("^[0-9A-Fa-f]{16}$", rightHash);
    }
}
