namespace FileSynchronizer.Core.Models;

/// <summary>
/// Represents a synchronization plan item for a single file or directory.
/// </summary>
public class SyncItem
{
    public required string RelativePath { get; init; }
    
    public FileMetadata? LeftFile { get; set; }
    public FileMetadata? RightFile { get; set; }
    
    public SyncActionType Action { get; set; } = SyncActionType.InSync;
    public ItemSyncStatus Status { get; set; } = ItemSyncStatus.Pending;
    
    public string? StatusDescription { get; set; }
    public string? ErrorMessage { get; set; }
    
    public long BytesTransferred { get; set; }
    /// <summary>For <see cref="SyncActionType.KeepBoth"/>: where the older version is kept (same folder, both sides).</summary>
    public string? ConflictCopyRelativePath { get; set; }

    /// <summary>What the analysis proposed, kept while a user decision overrides it (null = no override).</summary>
    public SyncActionType? ProposedAction { get; set; }
    public string? ProposedDescription { get; set; }
    public string? ProposedConflictCopyRelativePath { get; set; }

    /// <summary>For <see cref="SyncActionType.KeepBoth"/>: the left version is the newer one (ties go to the left).</summary>
    public bool KeepBothLeftIsNewer =>
        LeftFile != null && (RightFile == null || LeftFile.LastModifiedUtc >= RightFile.LastModifiedUtc);

    public long TotalBytes => Action switch
    {
        SyncActionType.CopyLeftToRight => LeftFile?.Size ?? 0,
        SyncActionType.CopyRightToLeft => RightFile?.Size ?? 0,
        SyncActionType.KeepBoth => (LeftFile?.Size ?? 0) + (RightFile?.Size ?? 0),
        _ => 0
    };

    public bool IsConflict => Action == SyncActionType.Conflict;
    public bool RequiresAction => Action is SyncActionType.CopyLeftToRight or SyncActionType.CopyRightToLeft or SyncActionType.DeleteLeft or SyncActionType.DeleteRight or SyncActionType.KeepBoth;

    public string ActionIcon => Action switch
    {
        SyncActionType.CopyLeftToRight => "➡️",
        SyncActionType.CopyRightToLeft => "⬅️",
        SyncActionType.DeleteRight => "❌ Right",
        SyncActionType.DeleteLeft => "❌ Left",
        SyncActionType.Conflict => "⚠️ Conflict",
        SyncActionType.KeepBoth => "📑 Keep both",
        SyncActionType.InSync => "✔️ In Sync",
        SyncActionType.Skipped => "⏭️ Skipped",
        SyncActionType.Error => "🚫 Error",
        _ => "?"
    };
}
