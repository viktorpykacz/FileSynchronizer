using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class ParallelAnalysisTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly SyncEngine _engine;

    public ParallelAnalysisTests()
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

    [Fact]
    public async Task HashOnly_ManyFiles_ResultsAreCorrect_AndSortedByPath()
    {
        var stamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 60; i++)
        {
            var name = $"f{i:D3}.bin";
            File.WriteAllText(Path.Combine(_leftDir, name), $"content-{i:D3}");
            // Same size and date; every third file differs in content only - hashing must find exactly those.
            File.WriteAllText(Path.Combine(_rightDir, name), i % 3 == 0 ? $"CONTENT-{i:D3}" : $"content-{i:D3}");
            File.SetLastWriteTimeUtc(Path.Combine(_leftDir, name), stamp);
            File.SetLastWriteTimeUtc(Path.Combine(_rightDir, name), stamp);
        }

        var job = new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, CompareMethod = CompareMethod.HashOnly };
        var plan = await _engine.AnalyzeAsync(job);

        Assert.Equal(60, plan.Items.Count);
        Assert.Equal(plan.Items.Select(i => i.RelativePath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase), plan.Items.Select(i => i.RelativePath));
        Assert.Equal(20, plan.Items.Count(i => i.Action == SyncActionType.CopyLeftToRight));
        Assert.All(plan.Items.Where(i => i.Action == SyncActionType.CopyLeftToRight),
            i => Assert.Equal(0, int.Parse(i.RelativePath[1..4]) % 3));
    }

    [Fact]
    public async Task Analysis_IsCancellable()
    {
        for (int i = 0; i < 20; i++) File.WriteAllText(Path.Combine(_leftDir, $"f{i}.txt"), "x");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _engine.AnalyzeAsync(new SyncJob { LeftPath = _leftDir, RightPath = _rightDir, CompareMethod = CompareMethod.HashOnly }, null, cts.Token));
    }
}
