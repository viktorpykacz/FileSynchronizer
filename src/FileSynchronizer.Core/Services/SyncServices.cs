using System.IO;
using FileSynchronizer.Core.Devices;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.State;

namespace FileSynchronizer.Core.Services;

/// <summary>
/// The object graph shared by the UI and the CLI: one place that decides where the data lives
/// (jobs.json, snapshots, cross-process locks) and how the services are wired.
/// Starting auto-sync is left to the caller (<see cref="IUsbAutoSyncService.Start"/>).
/// </summary>
public sealed class SyncServices : IDisposable
{
    public static string DefaultDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileSynchronizer");

    public string DataDirectory { get; }
    public UsbDeviceWatcher UsbWatcher { get; }
    public JsonSyncStateStore StateStore { get; }
    public JobManager JobManager { get; }
    public SyncEngine Engine { get; }
    public UsbAutoSyncService AutoSync { get; }

    private SyncServices(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        var lockDirectory = Path.Combine(dataDirectory, "locks");

        UsbWatcher = new UsbDeviceWatcher();
        StateStore = new JsonSyncStateStore(Path.Combine(dataDirectory, "snapshots"));
        JobManager = new JobManager(Path.Combine(dataDirectory, "jobs.json"));
        Engine = new SyncEngine(UsbWatcher, StateStore, lockDirectory: lockDirectory);
        AutoSync = new UsbAutoSyncService(UsbWatcher, JobManager, Engine, lockDirectory);
    }

    /// <param name="dataDirectory">Default: %AppData%\FileSynchronizer (tests pass a temporary folder).</param>
    public static SyncServices Create(string? dataDirectory = null) => new(dataDirectory ?? DefaultDataDirectory);

    public void Dispose()
    {
        AutoSync.Dispose();
        UsbWatcher.Dispose();
    }
}
