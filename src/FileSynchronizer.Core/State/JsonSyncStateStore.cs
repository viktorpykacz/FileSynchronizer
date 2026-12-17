using System.IO;
using System.Text.Json;
using FileSynchronizer.Core.Diagnostics;

namespace FileSynchronizer.Core.State;

/// <summary>
/// JSON file-based implementation of sync state snapshot store.
/// Stores snapshots in %AppData%/FileSynchronizer/snapshots or custom folder.
/// </summary>
public class JsonSyncStateStore : ISyncStateStore
{
    private readonly string _storageDirectory;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public JsonSyncStateStore(string? storageDirectory = null)
    {
        _storageDirectory = storageDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FileSynchronizer",
            "snapshots");

        if (!Directory.Exists(_storageDirectory))
        {
            Directory.CreateDirectory(_storageDirectory);
        }
    }

    private string GetSnapshotFilePath(Guid jobId) => Path.Combine(_storageDirectory, $"{jobId}.json");

    public async Task<SyncStateSnapshot?> LoadSnapshotAsync(Guid jobId, CancellationToken ct = default)
    {
        var path = GetSnapshotFilePath(jobId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var snapshot = await JsonSerializer.DeserializeAsync<SyncStateSnapshot>(stream, JsonOptions, ct);
            if (snapshot != null)
            {
                // System.Text.Json replaces the dictionary and drops the case-insensitive comparer.
                snapshot.Entries = new Dictionary<string, FileStateEntry>(snapshot.Entries ?? new(), StringComparer.OrdinalIgnoreCase);
            }
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A corrupt snapshot is treated as missing (the engine then has no history for this job).
            SyncLog.Warn($"Uszkodzona historia synchronizacji '{path}' - zostanie pominięta.", ex);
            return null;
        }
    }

    public async Task SaveSnapshotAsync(SyncStateSnapshot snapshot, CancellationToken ct = default)
    {
        var path = GetSnapshotFilePath(snapshot.JobId);
        var tempPath = path + ".tmp";

        await _writeLock.WaitAsync(ct);
        try
        {
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, snapshot, JsonOptions, ct);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task DeleteSnapshotAsync(Guid jobId, CancellationToken ct = default)
    {
        var path = GetSnapshotFilePath(jobId);
        if (File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                SyncLog.Warn($"Nie usunięto historii synchronizacji '{path}'.", ex);
            }
        }
        return Task.CompletedTask;
    }
}
