namespace FileSynchronizer.Core.State;

/// <summary>
/// State of a single file in the state snapshot at the time of previous synchronization.
/// </summary>
public record FileStateEntry
{
    public required string RelativePath { get; init; }
    public long Size { get; init; }
    public DateTime LastModifiedUtc { get; init; }
    public string? Hash { get; init; }
    public bool ExistedOnLeft { get; init; }
    public bool ExistedOnRight { get; init; }
}

/// <summary>
/// Snapshot of the file system state saved after a successful sync job run.
/// </summary>
public class SyncStateSnapshot
{
    public Guid JobId { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Job paths (as configured, e.g. usb:// URIs) the snapshot was taken for.
    /// A snapshot is only valid for the same pair of folders; null for snapshots written by older versions.
    /// </summary>
    public string? LeftPath { get; set; }
    public string? RightPath { get; set; }

    public Dictionary<string, FileStateEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Folders that existed on both sides after the last run - tells "deleted on one side" from "new on the other"
    /// for folders, like ExistedOnLeft/Right does for files. Empty for snapshots written by older versions.
    /// </summary>
    public List<string> Directories { get; set; } = new();
}
