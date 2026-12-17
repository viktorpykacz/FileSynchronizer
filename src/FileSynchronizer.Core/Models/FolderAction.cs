namespace FileSynchronizer.Core.Models;

/// <summary>
/// Folder-level action of a plan: creating empty folders on the other side and removing folders
/// that were deleted on the other side (or are orphans of a mirror backup) once they are empty.
/// </summary>
public sealed class FolderAction
{
    public required string RelativePath { get; init; }
    public required FolderActionType Action { get; init; }

    /// <summary>Set by execution: the folder was created / removed.</summary>
    public bool Done { get; set; }
}
