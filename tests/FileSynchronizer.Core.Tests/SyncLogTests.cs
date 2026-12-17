using System.IO;
using FileSynchronizer.Core.Diagnostics;
using FileSynchronizer.Core.State;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class SyncLogTests : IDisposable
{
    private readonly string _testDir;

    public SyncLogTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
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
    public async Task Capture_SeesEntriesOfItsAsyncFlow_IncludingStartedTasks()
    {
        using var capture = SyncLog.BeginCapture();

        SyncLog.Info("pierwszy");
        await Task.Run(() => SyncLog.Warn("z zadania", new IOException("dysk")));

        Assert.Collection(capture.Entries,
            e => Assert.Equal(("pierwszy", SyncLogLevel.Info), (e.Message, e.Level)),
            e =>
            {
                Assert.Equal(SyncLogLevel.Warning, e.Level);
                Assert.IsType<IOException>(e.Exception);
            });
    }

    [Fact]
    public void Capture_AfterDispose_NoLongerCollects_NestedCapturesSeeInnerEntries()
    {
        using var outer = SyncLog.BeginCapture();
        using (var inner = SyncLog.BeginCapture())
        {
            SyncLog.Info("wewnątrz");
            Assert.Single(inner.Entries);
        }
        SyncLog.Info("na zewnątrz");

        Assert.Equal(new[] { "wewnątrz", "na zewnątrz" }, outer.Entries.Select(e => e.Message));
    }

    [Fact]
    public void FormatLine_ContainsLevelMessageAndException()
    {
        var line = SyncLog.FormatLine(new SyncLogEntry(new DateTime(2026, 12, 17, 14, 30, 0), SyncLogLevel.Warning,
            "Coś poszło nie tak", new IOException("brak dostępu")));

        Assert.Equal("[2026-12-17 14:30:00.000] WARN: Coś poszło nie tak | IOException: brak dostępu", line);
    }

    [Fact]
    public void FileSyncLog_AppendsLines_FromManyThreads_WithoutLosingAny()
    {
        var path = Path.Combine(_testDir, "sub", "test.log");
        var log = new FileSyncLog(path);

        Parallel.For(0, 200, i => log.WriteLine($"linia {i}"));

        Assert.Equal(200, File.ReadAllLines(path).Length);
    }

    [Fact]
    public async Task CorruptSnapshot_IsLoggedAsWarning_AndTreatedAsMissing()
    {
        var store = new JsonSyncStateStore(_testDir);
        var jobId = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_testDir, $"{jobId}.json"), "{ to nie jest json");
        using var capture = SyncLog.BeginCapture();

        var snapshot = await store.LoadSnapshotAsync(jobId);

        Assert.Null(snapshot);
        var entry = Assert.Single(capture.Entries);
        Assert.Equal(SyncLogLevel.Warning, entry.Level);
        Assert.NotNull(entry.Exception);
    }
}
