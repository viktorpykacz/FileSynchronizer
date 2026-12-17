using System.IO;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class JobManagerTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _jobsFilePath;

    public JobManagerTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FileSyncTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
        _jobsFilePath = Path.Combine(_testDir, "jobs.json");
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
        catch
        {
        }
    }

    [Fact]
    public async Task LoadJobsAsync_WithoutExistingFile_DoesNotThrowAndReturnsEmpty()
    {
        var manager = new JobManager(_jobsFilePath);

        await manager.LoadJobsAsync();

        Assert.Empty(manager.GetAllJobs());
    }

    [Fact]
    public async Task AddUpdateDeleteJobAsync_PersistsFullStateAcrossNewInstances()
    {
        var manager = new JobManager(_jobsFilePath);
        var jobId = Guid.NewGuid();
        var customExcludes = new List<string> { "*.bak", "cache/**" };
        var job = new SyncJob
        {
            Id = jobId,
            Name = "Kopia robocza",
            LeftPath = @"C:\Source",
            RightPath = @"D:\Target",
            Direction = SyncDirection.TwoWaySync,
            ExcludePatterns = new List<string>(customExcludes)
        };

        await manager.AddJobAsync(job);

        var reloadedAfterAdd = new JobManager(_jobsFilePath);
        await reloadedAfterAdd.LoadJobsAsync();
        var afterAdd = Assert.Single(reloadedAfterAdd.GetAllJobs());
        Assert.Equal(jobId, afterAdd.Id);
        Assert.Equal("Kopia robocza", afterAdd.Name);
        Assert.Equal(customExcludes, afterAdd.ExcludePatterns);
        Assert.Equal(SyncDirection.TwoWaySync, afterAdd.Direction);

        var updatedJob = new SyncJob
        {
            Id = jobId,
            Name = "Kopia archiwalna",
            LeftPath = job.LeftPath,
            RightPath = job.RightPath,
            Direction = SyncDirection.TwoWaySync,
            ExcludePatterns = new List<string>(customExcludes)
        };
        await manager.UpdateJobAsync(updatedJob);

        var reloadedAfterUpdate = new JobManager(_jobsFilePath);
        await reloadedAfterUpdate.LoadJobsAsync();
        var afterUpdate = Assert.Single(reloadedAfterUpdate.GetAllJobs());
        Assert.Equal(jobId, afterUpdate.Id);
        Assert.Equal("Kopia archiwalna", afterUpdate.Name);
        Assert.Equal(customExcludes, afterUpdate.ExcludePatterns);
        Assert.Equal(SyncDirection.TwoWaySync, afterUpdate.Direction);

        await manager.DeleteJobAsync(jobId);

        var reloadedAfterDelete = new JobManager(_jobsFilePath);
        await reloadedAfterDelete.LoadJobsAsync();
        Assert.Empty(reloadedAfterDelete.GetAllJobs());
    }

    [Fact]
    public async Task UpdateJobAsync_ForUnknownId_AddsJob()
    {
        var manager = new JobManager(_jobsFilePath);
        var job = new SyncJob
        {
            Id = Guid.NewGuid(),
            Name = "Dodane przez Update"
        };

        await manager.UpdateJobAsync(job);

        var inMemory = Assert.Single(manager.GetAllJobs());
        Assert.Equal(job.Id, inMemory.Id);
        Assert.Equal("Dodane przez Update", inMemory.Name);

        var reloaded = new JobManager(_jobsFilePath);
        await reloaded.LoadJobsAsync();
        var persisted = Assert.Single(reloaded.GetAllJobs());
        Assert.Equal(job.Id, persisted.Id);
        Assert.Equal("Dodane przez Update", persisted.Name);
    }

    [Fact]
    public async Task GetJobById_ForUnknownId_ReturnsNull()
    {
        var manager = new JobManager(_jobsFilePath);
        await manager.AddJobAsync(new SyncJob { Name = "Istniejące zadanie" });

        var found = manager.GetJobById(Guid.NewGuid());

        Assert.Null(found);
    }

    [Fact]
    public async Task LoadJobsAsync_WithCorruptJson_DoesNotThrowReturnsEmptyAndBacksUpCorruptFile()
    {
        const string corruptContent = "{ to nie jest json";
        await File.WriteAllTextAsync(_jobsFilePath, corruptContent);
        var manager = new JobManager(_jobsFilePath);

        await manager.LoadJobsAsync();

        Assert.Empty(manager.GetAllJobs());
        var corruptFiles = Directory.GetFiles(_testDir, "jobs.json.corrupt-*");
        var corruptFile = Assert.Single(corruptFiles);
        Assert.Equal(corruptContent, await File.ReadAllTextAsync(corruptFile));
    }

    [Fact]
    public async Task SaveJobsAsync_DoesNotLeaveTmpFile()
    {
        var manager = new JobManager(_jobsFilePath);
        await manager.AddJobAsync(new SyncJob { Name = "Zadanie testowe" });

        await manager.SaveJobsAsync();

        Assert.True(File.Exists(_jobsFilePath));
        Assert.False(File.Exists(_jobsFilePath + ".tmp"));
    }

    [Fact]
    public async Task AddJobAsync_PathInNonExistentSubfolder_CreatesFolderAndFile()
    {
        var nestedDir = Path.Combine(_testDir, "a", "b");
        var nestedJobsPath = Path.Combine(nestedDir, "jobs.json");
        var manager = new JobManager(nestedJobsPath);

        await manager.AddJobAsync(new SyncJob { Name = "Zadanie w podfolderze" });

        Assert.True(Directory.Exists(nestedDir));
        Assert.True(File.Exists(nestedJobsPath));
    }
}
