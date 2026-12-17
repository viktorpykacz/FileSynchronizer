using System.IO;
using FileSynchronizer.Core.Devices;
using FileSynchronizer.Core.Diagnostics;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class SyncLogUsageTests : IDisposable
{
    private readonly string _testDir;

    public SyncLogUsageTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task LoadJobsAsync_WithCorruptJson_LogsWarningWithExceptionAndBacksUpFile()
    {
        var jobsPath = Path.Combine(_testDir, "jobs.json");
        const string corruptContent = "{ niepoprawny json";
        await File.WriteAllTextAsync(jobsPath, corruptContent);
        var manager = new JobManager(jobsPath);
        using var capture = SyncLog.BeginCapture();

        await manager.LoadJobsAsync();

        Assert.Empty(manager.GetAllJobs());
        var corruptFiles = Directory.GetFiles(_testDir, "jobs.json.corrupt-*");
        var corruptCopy = Assert.Single(corruptFiles);
        Assert.Equal(corruptContent, await File.ReadAllTextAsync(corruptCopy));

        var entry = Assert.Single(capture.Entries);
        Assert.Equal(SyncLogLevel.Warning, entry.Level);
        Assert.NotNull(entry.Exception);
        Assert.Contains(jobsPath, entry.Message);
    }

    [Fact]
    public void SyncTrashCleanUp_LockedFileInOldRun_DoesNotThrowKeepsFolderAndLogsWarningWithPath()
    {
        var syncRoot = Path.Combine(_testDir, "sync_locked");
        var oldRunDir = Path.Combine(SyncTrash.GetTrashRoot(syncRoot), "2000-01-01_000000");
        Directory.CreateDirectory(oldRunDir);
        var lockedFile = Path.Combine(oldRunDir, "zablokowany.txt");
        File.WriteAllText(lockedFile, "dane");
        using var capture = SyncLog.BeginCapture();

        using (var _ = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            SyncTrash.CleanUp(syncRoot, retentionDays: 30, nowLocal: new DateTime(2026, 12, 17, 12, 0, 0));
        }

        Assert.True(Directory.Exists(oldRunDir));
        var entry = Assert.Single(capture.Entries);
        Assert.Equal(SyncLogLevel.Warning, entry.Level);
        Assert.Contains(oldRunDir, entry.Message);
        Assert.NotNull(entry.Exception);
    }

    [Fact]
    public void SyncTrashCleanUp_OldRunWithoutLocks_DeletesFolderAndLogsNothing()
    {
        var syncRoot = Path.Combine(_testDir, "sync_clean");
        var oldRunDir = Path.Combine(SyncTrash.GetTrashRoot(syncRoot), "2000-01-01_000000");
        Directory.CreateDirectory(oldRunDir);
        File.WriteAllText(Path.Combine(oldRunDir, "stary.txt"), "dane");
        using var capture = SyncLog.BeginCapture();

        SyncTrash.CleanUp(syncRoot, retentionDays: 30, nowLocal: new DateTime(2026, 12, 17, 12, 0, 0));

        Assert.False(Directory.Exists(oldRunDir));
        Assert.Empty(capture.Entries);
    }

    [Fact]
    public async Task FileScanner_NormalDirectoryWithFiles_LogsNothing()
    {
        var scanRoot = Path.Combine(_testDir, "scan_normal");
        var subDir = Path.Combine(scanRoot, "podfolder");
        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(scanRoot, "a.txt"), "jeden");
        await File.WriteAllTextAsync(Path.Combine(subDir, "b.txt"), "dwa");
        using var capture = SyncLog.BeginCapture();

        var result = await FileScanner.ScanDirectoryAsync(scanRoot, Array.Empty<string>(), Array.Empty<string>());

        Assert.Equal(2, result.Count);
        Assert.Empty(capture.Entries);
    }

    [Fact]
    public void UsbPathResolver_TryConvertPathToUsbUri_InvalidPath_LogsWarningAndReturnsFalse()
    {
        const string invalidPath = "E:\\Backups\0nieprawidlowa";
        var fakeDrives = new List<DriveDeviceInfo>
        {
            new()
            {
                RootPath = @"E:\",
                VolumeName = "PENDRIVE",
                VolumeSerialNumber = "A1B2C3D4",
                DriveType = DriveType.Removable,
                DriveFormat = "FAT32",
                IsReady = true
            }
        };
        using var capture = SyncLog.BeginCapture();

        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(invalidPath, fakeDrives);

        Assert.False(isUsb);
        Assert.Equal(invalidPath, usbUri);
        Assert.Null(matchedDrive);

        var entry = Assert.Single(capture.Entries);
        Assert.Equal(SyncLogLevel.Warning, entry.Level);
        Assert.NotNull(entry.Exception);
    }
}
