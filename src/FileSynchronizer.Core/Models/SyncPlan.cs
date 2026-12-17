using FileSynchronizer.Core.State;

namespace FileSynchronizer.Core.Models;

/// <summary>
/// Result of the analysis step containing planned actions for all files.
/// </summary>
public class SyncPlan
{
    public Guid JobId { get; init; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
    public required string ResolvedLeftPath { get; init; }
    public required string ResolvedRightPath { get; init; }
    public List<SyncItem> Items { get; init; } = new();

    /// <summary>
    /// Snapshot entries the plan was computed against. Used after execution to carry over
    /// the last known state of items that were not synchronized (conflicts, failures, cancellation).
    /// </summary>
    public IReadOnlyDictionary<string, FileStateEntry> BaselineEntries { get; init; } =
        new Dictionary<string, FileStateEntry>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Non-fatal warnings produced during analysis (shown to the user).
    /// </summary>
    public List<string> Warnings { get; init; } = new();

    /// <summary>
    /// Why the plan's deletions need an explicit user confirmation (empty source, most of a side deleted);
    /// null when no confirmation is needed.
    /// </summary>
    public string? DeletionConfirmationReason { get; init; }

    public bool RequiresDeletionConfirmation => DeletionConfirmationReason != null;

    /// <summary>
    /// Set by the caller after the user confirmed the deletions. Without it the engine refuses to execute
    /// a plan that <see cref="RequiresDeletionConfirmation"/>.
    /// </summary>
    public bool DeletionsConfirmed { get; set; }

    /// <summary>Folders to create / remove after the file actions (empty folders are synchronized too).</summary>
    public List<FolderAction> FolderActions { get; init; } = new();

    /// <summary>All folders scanned on either side (for the folder history in the snapshot).</summary>
    public IReadOnlyCollection<string> ScannedDirectories { get; init; } = Array.Empty<string>();

    /// <summary>Anything to execute - file actions or folder actions.</summary>
    public bool HasWork => ActionRequiredCount > 0 || FolderActions.Count > 0;

    public int TotalItemsCount => Items.Count;
    public int ActionRequiredCount => Items.Count(i => i.RequiresAction);
    public int InSyncCount => Items.Count(i => i.Action == SyncActionType.InSync);
    public int ConflictCount => Items.Count(i => i.Action == SyncActionType.Conflict);
    public int LeftToRightCount => Items.Count(i => i.Action == SyncActionType.CopyLeftToRight);
    public int RightToLeftCount => Items.Count(i => i.Action == SyncActionType.CopyRightToLeft);
    public int DeleteCount => Items.Count(i => i.Action is SyncActionType.DeleteLeft or SyncActionType.DeleteRight);
    public int KeepBothCount => Items.Count(i => i.Action == SyncActionType.KeepBoth);
    public int SkippedCount => Items.Count(i => i.Action == SyncActionType.Skipped);

    public long TotalBytesToTransfer => Items
        .Sum(i => i.TotalBytes);

    public bool HasConflicts => ConflictCount > 0;
}
