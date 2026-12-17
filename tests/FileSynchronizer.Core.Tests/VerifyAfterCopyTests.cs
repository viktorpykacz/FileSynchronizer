using System.IO;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class VerifyAfterCopyTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _leftDir;
    private readonly string _rightDir;
    private readonly SyncEngine _engine;

    public VerifyAfterCopyTests()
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

    private SyncJob Job() => new() { LeftPath = _leftDir, RightPath = _rightDir, VerifyAfterCopy = true };

    [Fact]
    public async Task GoodCopy_PassesVerification_HashingTheWrittenTemporaryFile()
    {
        var content = new byte[3 * 1024 * 1024 + 17];
        new Random(42).NextBytes(content);
        File.WriteAllBytes(Path.Combine(_leftDir, "big.bin"), content);
        var verified = new List<string>();
        _engine.VerificationHasher = (path, ct) =>
        {
            verified.Add(path);
            return FileHasher.ComputeXxHash64Async(path, ct);
        };

        var job = Job();
        var result = await _engine.ExecuteAsync(job, await _engine.AnalyzeAsync(job));

        Assert.True(result.Success);
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(_rightDir, "big.bin")));
        var checkedPath = Assert.Single(verified);
        Assert.Contains(SyncEngine.TempFileMarker, checkedPath);
    }

    [Fact]
    public async Task CorruptCopy_FailsItem_KeepsPreviousTarget_AndLeavesNoTemporaryFiles()
    {
        File.WriteAllText(Path.Combine(_rightDir, "doc.txt"), "old good version");
        File.SetLastWriteTimeUtc(Path.Combine(_rightDir, "doc.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(Path.Combine(_leftDir, "doc.txt"), "new version from left");
        _engine.VerificationHasher = (_, _) => Task.FromResult("0000000000000000");

        var job = Job();
        var plan = await _engine.AnalyzeAsync(job);
        var result = await _engine.ExecuteAsync(job, plan);

        Assert.False(result.Success);
        var item = Assert.Single(plan.Items);
        Assert.Equal(ItemSyncStatus.Failed, item.Status);
        Assert.Contains("Weryfikacja", item.ErrorMessage);
        Assert.Equal("old good version", File.ReadAllText(Path.Combine(_rightDir, "doc.txt")));
        Assert.Empty(TrashAndTemp());
    }

    [Fact]
    public async Task WithoutSafeCopy_VerificationIsNotUsed()
    {
        File.WriteAllText(Path.Combine(_leftDir, "a.txt"), "a");
        _engine.VerificationHasher = (_, _) => throw new InvalidOperationException("nie powinno być wywołane");
        var job = Job();
        job.UseSafeAtomicCopy = false;

        var result = await _engine.ExecuteAsync(job, await _engine.AnalyzeAsync(job));

        Assert.True(result.Success);
    }

    private IEnumerable<string> TrashAndTemp() =>
        Directory.GetFiles(_rightDir, "*", SearchOption.AllDirectories)
            .Where(f => f.Contains(SyncEngine.TempFileMarker) || f.Contains(Path.Combine(".sync", "Kosz")));
}
