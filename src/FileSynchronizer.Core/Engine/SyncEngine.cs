using System.Diagnostics;
using System.IO;
using System.IO.Hashing;
using FileSynchronizer.Core.Devices;
using FileSynchronizer.Core.Diagnostics;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using FileSynchronizer.Core.State;

namespace FileSynchronizer.Core.Engine;

/// <summary>
/// Core synchronization engine supporting 1-way backup and 2-way bi-directional synchronization.
/// </summary>
public class SyncEngine : ISyncEngine
{
    private const int CopyBufferSize = 1024 * 512; // 512 KB copy buffer
    private static readonly TimeSpan FatTimestampTolerance = TimeSpan.FromSeconds(2); // FAT filesystem timestamp tolerance

    private readonly IUsbDeviceWatcher _usbWatcher;
    private readonly ISyncStateStore _stateStore;
    private readonly SemaphoreSlim _executeLock = new(1, 1);

    /// <summary>
    /// Marker in names of temporary files written during atomic copy (always excluded from scanning).
    /// </summary>
    public const string TempFileMarker = ".synctmp_";
    private const int ProgressReportIntervalMs = 100;

    // Mass-deletion protection: at least this many deletions AND more than this share of one side.
    private const int MassDeletionMinCount = 10;
    private const double MassDeletionRatio = 0.5;

    private readonly Func<string, long?> _freeSpaceProvider;

    /// <summary>Reads a written copy back for <see cref="SyncJob.VerifyAfterCopy"/> (replaced in tests).</summary>
    /// <summary>Files hashed at the same time during analysis (2-4: more only thrashes a USB stick / HDD).</summary>
    private static readonly int AnalysisParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

    internal Func<string, CancellationToken, Task<string>> VerificationHasher { get; set; } = FileHasher.ComputeXxHash64Async;

    /// <summary>Where per-job cross-process locks live (null = no cross-process locking, e.g. in tests).</summary>
    private readonly string? _lockDirectory;

    /// <param name="freeSpaceProvider">
    /// Returns free bytes available for the given folder, or null when unknown (check skipped).
    /// Defaults to <see cref="DriveInfo.AvailableFreeSpace"/> of the folder's volume; injected in tests.
    /// </param>
    public SyncEngine(
        IUsbDeviceWatcher usbWatcher,
        ISyncStateStore stateStore,
        Func<string, long?>? freeSpaceProvider = null,
        string? lockDirectory = null)
    {
        _usbWatcher = usbWatcher;
        _stateStore = stateStore;
        _freeSpaceProvider = freeSpaceProvider ?? GetVolumeFreeSpace;
        _lockDirectory = lockDirectory;
    }

    private static long? GetVolumeFreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null; // network share - DriveInfo cannot tell
            }
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex)
        {
            SyncLog.Warn($"Nie można odczytać wolnego miejsca dla '{folder}' - sprawdzanie miejsca pominięte.", ex);
            return null;
        }
    }

    public async Task<SyncPlan> AnalyzeAsync(
        SyncJob job,
        IProgress<SyncProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var connectedDrives = _usbWatcher.GetConnectedDrives();

        // 1. Resolve paths
        var leftRes = UsbPathResolver.ResolvePath(job.LeftPath, connectedDrives);
        if (!leftRes.Success)
        {
            throw new DirectoryNotFoundException($"Błąd ścieżki źródłowej (Left): {leftRes.ErrorMessage}");
        }

        var rightRes = UsbPathResolver.ResolvePath(job.RightPath, connectedDrives);
        if (!rightRes.Success)
        {
            throw new DirectoryNotFoundException($"Błąd ścieżki docelowej (Right): {rightRes.ErrorMessage}");
        }

        var leftPath = leftRes.ResolvedPath;
        var rightPath = rightRes.ResolvedPath;

        if (!Directory.Exists(leftPath))
        {
            throw new DirectoryNotFoundException($"Folder źródłowy nie istnieje: {leftPath}");
        }

        // 2. Scan both sides
        progress?.Report(new SyncProgressReport
        {
            Phase = "Skanowanie folderu źródłowego (Left)...",
            CurrentItemPath = leftPath
        });

        var scanProgress = new Progress<string>(msg => progress?.Report(new SyncProgressReport { Phase = msg }));
        var (leftFiles, leftDirs) = await FileScanner.ScanAsync(leftPath, job.ExcludePatterns, job.IncludePatterns, scanProgress, ct);

        progress?.Report(new SyncProgressReport
        {
            Phase = "Skanowanie folderu docelowego (Right)...",
            CurrentItemPath = rightPath
        });

        var (rightFiles, rightDirs) = await FileScanner.ScanAsync(rightPath, job.ExcludePatterns, job.IncludePatterns, scanProgress, ct);

        // 3. Load snapshot (previous state)
        var warnings = new List<string>();
        var snapshot = await _stateStore.LoadSnapshotAsync(job.Id, ct);
        if (snapshot != null && !IsSnapshotForJobPaths(snapshot, job))
        {
            // Folders were changed since the last run - old history does not describe these folders.
            snapshot = null;
        }

        var snapshotEntries = snapshot?.Entries ?? new Dictionary<string, FileStateEntry>(StringComparer.OrdinalIgnoreCase);
        var snapshotDirs = new HashSet<string>(snapshot?.Directories ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

        if (job.Direction == SyncDirection.TwoWaySync && snapshotEntries.Count > 0)
        {
            bool leftWiped = leftFiles.Count == 0 && snapshotEntries.Values.Any(e => e.ExistedOnLeft);
            bool rightWiped = rightFiles.Count == 0 && snapshotEntries.Values.Any(e => e.ExistedOnRight);
            if (leftWiped || rightWiped)
            {
                // Safety: an entirely empty side (other / formatted pendrive, missing folder) must not be
                // interpreted as "user deleted everything" - that would wipe the other side too.
                snapshotEntries = new Dictionary<string, FileStateEntry>(StringComparer.OrdinalIgnoreCase);
                snapshotDirs.Clear();
                warnings.Add(leftWiped
                    ? "Folder źródłowy (Left) jest pusty - pominięto historię synchronizacji, pliki nie zostaną usunięte z prawej strony."
                    : "Folder docelowy (Right) jest pusty - pominięto historię synchronizacji, pliki nie zostaną usunięte z lewej strony.");
            }
        }

        // 4. Compare all relative paths
        progress?.Report(new SyncProgressReport
        {
            Phase = "Porównywanie i analiza różnic..."
        });

        var allRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in leftFiles.Keys) allRelativePaths.Add(k);
        foreach (var k in rightFiles.Keys) allRelativePaths.Add(k);
        if (job.Direction == SyncDirection.TwoWaySync)
        {
            foreach (var k in snapshotEntries.Keys) allRelativePaths.Add(k);
        }

        var orderedPaths = allRelativePaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        var analyzed = new SyncItem[orderedPaths.Length];
        int processedCount = 0;
        int totalToAnalyze = orderedPaths.Length;

        // Items are independent (each touches only its own FileMetadata), so comparisons that hash files run
        // a few at a time; size/date comparisons are cheap either way. Order is kept by index.
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = job.CompareMethod == CompareMethod.SizeAndDate ? 1 : AnalysisParallelism
        };

        await Parallel.ForEachAsync(Enumerable.Range(0, orderedPaths.Length), parallelOptions, async (index, token) =>
        {
            var relPath = orderedPaths[index];
            leftFiles.TryGetValue(relPath, out var leftFile);
            rightFiles.TryGetValue(relPath, out var rightFile);
            snapshotEntries.TryGetValue(relPath, out var prevEntry);

            var item = new SyncItem
            {
                RelativePath = relPath,
                LeftFile = leftFile,
                RightFile = rightFile
            };

            if (job.Direction == SyncDirection.OneWayBackup)
            {
                await AnalyzeOneWayBackupItemAsync(job, item, leftFile, rightFile, token);
            }
            else
            {
                await AnalyzeTwoWaySyncItemAsync(job, item, leftFile, rightFile, prevEntry, token);
            }

            analyzed[index] = item;

            int done = Interlocked.Increment(ref processedCount);
            if (done % 100 == 0 || done == totalToAnalyze)
            {
                progress?.Report(new SyncProgressReport
                {
                    Phase = "Analiza...",
                    ProcessedItems = done,
                    TotalItems = totalToAnalyze,
                    CurrentItemPath = relPath
                });
            }
        });

        var items = analyzed.ToList();
        ConflictCopyNames.Assign(items.Where(i => i.Action == SyncActionType.KeepBoth).ToList(), items, leftPath, rightPath, DateTime.Now);

        var folderActions = job.SyncFolders
            ? PlanFolderActions(job, items, leftDirs, rightDirs, snapshotDirs)
            : new List<FolderAction>();

        var deletionReason = GetMassDeletionReason(items, leftFiles.Count, rightFiles.Count);
        if (deletionReason != null)
        {
            warnings.Add(deletionReason);
        }

        warnings.AddRange(CheckFreeSpace(items, leftPath, rightPath, job.UseSafeAtomicCopy, job.UseTrash));

        return new SyncPlan
        {
            JobId = job.Id,
            ResolvedLeftPath = leftPath,
            ResolvedRightPath = rightPath,
            Items = items,
            FolderActions = folderActions,
            ScannedDirectories = new HashSet<string>(leftDirs.Concat(rightDirs), StringComparer.OrdinalIgnoreCase),
            BaselineEntries = snapshotEntries,
            Warnings = warnings,
            DeletionConfirmationReason = deletionReason
        };
    }

    /// <summary>
    /// Folders present on one side only. A folder new on one side is created on the other (unless the job uses
    /// "only these files" patterns - then folders follow the files). A folder deleted on one side (it was on both
    /// sides last time) or an orphan folder of a mirror backup is removed when no file stays in it; execution
    /// removes it only if it is really empty then, so user decisions in the plan table cannot lose anything.
    /// </summary>
    private static List<FolderAction> PlanFolderActions(
        SyncJob job, List<SyncItem> items, HashSet<string> leftDirs, HashSet<string> rightDirs, HashSet<string> snapshotDirs)
    {
        var actions = new List<FolderAction>();
        bool createFolders = job.IncludePatterns.Count == 0;
        var leftKeeps = FoldersWithFilesAfterRun(items, left: true);
        var rightKeeps = FoldersWithFilesAfterRun(items, left: false);

        foreach (var dir in leftDirs.Where(d => !rightDirs.Contains(d)))
        {
            if (job.Direction == SyncDirection.TwoWaySync && snapshotDirs.Contains(dir))
            {
                if (!leftKeeps.Contains(dir)) actions.Add(new FolderAction { RelativePath = dir, Action = FolderActionType.RemoveLeft });
            }
            else if (createFolders)
            {
                actions.Add(new FolderAction { RelativePath = dir, Action = FolderActionType.CreateRight });
            }
        }

        foreach (var dir in rightDirs.Where(d => !leftDirs.Contains(d)))
        {
            if (job.Direction == SyncDirection.OneWayBackup)
            {
                if (job.DeleteOrphanFilesOnTarget && !rightKeeps.Contains(dir))
                    actions.Add(new FolderAction { RelativePath = dir, Action = FolderActionType.RemoveRight });
            }
            else if (snapshotDirs.Contains(dir))
            {
                if (!rightKeeps.Contains(dir)) actions.Add(new FolderAction { RelativePath = dir, Action = FolderActionType.RemoveRight });
            }
            else if (createFolders)
            {
                actions.Add(new FolderAction { RelativePath = dir, Action = FolderActionType.CreateLeft });
            }
        }

        return actions.OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Folders (with all their ancestors) that will contain at least one file on the given side after the run.</summary>
    private static HashSet<string> FoldersWithFilesAfterRun(List<SyncItem> items, bool left)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            bool stays = left
                ? (item.LeftFile != null && item.Action != SyncActionType.DeleteLeft) || item.Action is SyncActionType.CopyRightToLeft or SyncActionType.KeepBoth
                : (item.RightFile != null && item.Action != SyncActionType.DeleteRight) || item.Action is SyncActionType.CopyLeftToRight or SyncActionType.KeepBoth;
            if (!stays) continue;

            for (var slash = item.RelativePath.LastIndexOf('/'); slash > 0; slash = item.RelativePath.LastIndexOf('/', slash - 1))
            {
                if (!result.Add(item.RelativePath[..slash])) break; // ancestors already added
            }
        }
        return result;
    }

    private static void ExecuteFolderActions(SyncPlan plan)
    {
        foreach (var action in plan.FolderActions.Where(a => a.Action is FolderActionType.CreateLeft or FolderActionType.CreateRight))
        {
            var root = action.Action == FolderActionType.CreateLeft ? plan.ResolvedLeftPath : plan.ResolvedRightPath;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, action.RelativePath));
                action.Done = true;
            }
            catch (Exception ex)
            {
                SyncLog.Warn($"Nie utworzono folderu '{action.RelativePath}' w '{root}'.", ex);
            }
        }

        // Deepest first, so a parent can go once its empty children are gone.
        foreach (var action in plan.FolderActions
                     .Where(a => a.Action is FolderActionType.RemoveLeft or FolderActionType.RemoveRight)
                     .OrderByDescending(a => a.RelativePath.Count(c => c == '/')))
        {
            var root = action.Action == FolderActionType.RemoveLeft ? plan.ResolvedLeftPath : plan.ResolvedRightPath;
            var path = Path.Combine(root, action.RelativePath);
            try
            {
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                {
                    Directory.Delete(path, recursive: false);
                    action.Done = true;
                }
            }
            catch (Exception ex)
            {
                SyncLog.Warn($"Nie usunięto pustego folderu '{path}'.", ex);
            }
        }
    }

    /// <summary>
    /// Detects plans that would delete an unusually large part of one side - typically an empty or
    /// wrong source folder (other pendrive with the same label, unmounted network share) rather than
    /// a real intention. Such plans must be confirmed by the user before execution.
    /// </summary>
    private static string? GetMassDeletionReason(List<SyncItem> items, int leftFileCount, int rightFileCount)
    {
        string? Check(SyncActionType deleteAction, int sideFileCount, int otherSideFileCount, string sideName, string otherSideName)
        {
            int deletes = items.Count(i => i.Action == deleteAction);
            if (deletes == 0) return null;

            if (otherSideFileCount == 0)
            {
                return $"Folder {otherSideName} jest pusty, a plan usuwa {deletes} plików ze strony {sideName}. Sprawdź, czy podłączono właściwy nośnik i folder.";
            }

            if (deletes >= MassDeletionMinCount && deletes > sideFileCount * MassDeletionRatio)
            {
                return $"Plan usuwa {deletes} z {sideFileCount} plików ze strony {sideName} ({deletes * 100 / sideFileCount}%). Sprawdź, czy to zamierzone.";
            }

            return null;
        }

        return Check(SyncActionType.DeleteRight, rightFileCount, leftFileCount, "docelowej (Right)", "źródłowy (Left)")
            ?? Check(SyncActionType.DeleteLeft, leftFileCount, rightFileCount, "źródłowej (Left)", "docelowy (Right)");
    }

    /// <summary>
    /// Checks that each side has room for the plan. Items run in plan order, so the peak usage is computed
    /// sequentially: deletions free space for later copies; an atomic copy keeps the old file until the
    /// new one is fully written (peak = new size), an in-place copy truncates it first (peak = growth).
    /// Both sides are checked independently (two sides on one volume are not summed).
    /// </summary>
    private List<string> CheckFreeSpace(IEnumerable<SyncItem> items, string leftPath, string rightPath, bool atomicCopy, bool useTrash)
    {
        // With the trash on, deleted and overwritten files are only moved within the same volume and keep their space.
        long leftRunning = 0, leftPeak = 0, rightRunning = 0, rightPeak = 0;

        foreach (var item in items)
        {
            switch (item.Action)
            {
                case SyncActionType.CopyLeftToRight when item.LeftFile != null:
                    Account(ref rightRunning, ref rightPeak, item.LeftFile.Size, useTrash ? 0 : item.RightFile?.Size ?? 0);
                    break;
                case SyncActionType.CopyRightToLeft when item.RightFile != null:
                    Account(ref leftRunning, ref leftPeak, item.RightFile.Size, useTrash ? 0 : item.LeftFile?.Size ?? 0);
                    break;
                case SyncActionType.KeepBoth when item.LeftFile != null && item.RightFile != null:
                    // Nothing is overwritten: each side receives the other side's version under a new name.
                    Account(ref leftRunning, ref leftPeak, item.RightFile.Size, 0);
                    Account(ref rightRunning, ref rightPeak, item.LeftFile.Size, 0);
                    break;
                case SyncActionType.DeleteRight when !useTrash:
                    rightRunning -= item.RightFile?.Size ?? 0;
                    break;
                case SyncActionType.DeleteLeft when !useTrash:
                    leftRunning -= item.LeftFile?.Size ?? 0;
                    break;
            }
        }

        void Account(ref long running, ref long peak, long newSize, long oldSize)
        {
            long duringCopy = atomicCopy ? running + newSize : running + newSize - oldSize;
            peak = Math.Max(peak, duringCopy);
            running += newSize - oldSize;
        }

        var problems = new List<string>();
        CheckSide(leftPeak, leftPath, "źródłowej (Left)");
        CheckSide(rightPeak, rightPath, "docelowej (Right)");
        return problems;

        void CheckSide(long needed, string folder, string sideName)
        {
            if (needed <= 0) return;
            var free = _freeSpaceProvider(folder);
            if (free.HasValue && needed > free.Value)
            {
                problems.Add($"Za mało miejsca po stronie {sideName}: potrzeba {FormatMegabytes(needed)}, wolne {FormatMegabytes(free.Value)}.");
            }
        }
    }

    private static string FormatMegabytes(long bytes) => $"{bytes / (1024.0 * 1024.0):0.0} MB";

    private static bool IsSnapshotForJobPaths(SyncStateSnapshot snapshot, SyncJob job)
    {
        // Legacy snapshots (no paths stored) are accepted as before.
        if (snapshot.LeftPath == null && snapshot.RightPath == null)
        {
            return true;
        }

        return PathsEqual(snapshot.LeftPath, job.LeftPath) && PathsEqual(snapshot.RightPath, job.RightPath);
    }

    private static bool PathsEqual(string? a, string? b) =>
        string.Equals(NormalizeJobPath(a), NormalizeJobPath(b), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeJobPath(string? path) =>
        (path ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');

    private static async Task AnalyzeOneWayBackupItemAsync(
        SyncJob job,
        SyncItem item,
        FileMetadata? left,
        FileMetadata? right,
        CancellationToken ct)
    {
        if (left != null && right == null)
        {
            // New file on Left
            item.Action = SyncActionType.CopyLeftToRight;
            item.StatusDescription = "Nowy plik po lewej stronie";
        }
        else if (left == null && right != null)
        {
            // Deleted on Left
            if (job.DeleteOrphanFilesOnTarget)
            {
                item.Action = SyncActionType.DeleteRight;
                item.StatusDescription = "Usunięty w źródle (do skasowania z celu)";
            }
            else
            {
                item.Action = SyncActionType.InSync;
                item.StatusDescription = "Plik istnieje tylko w kopii (zachowany)";
            }
        }
        else if (left != null && right != null)
        {
            // Exists on both sides - check if identical
            bool isIdentical = await AreFilesIdenticalAsync(left, right, job.CompareMethod, ct);
            if (isIdentical)
            {
                item.Action = SyncActionType.InSync;
                item.StatusDescription = "Pliki są identyczne";
            }
            else
            {
                item.Action = SyncActionType.CopyLeftToRight;
                item.StatusDescription = left.LastModifiedUtc > right.LastModifiedUtc
                    ? "Zaktualizowany po lewej stronie (nowszy)"
                    : "Zmieniony po lewej stronie";
            }
        }
    }

    private static async Task AnalyzeTwoWaySyncItemAsync(
        SyncJob job,
        SyncItem item,
        FileMetadata? left,
        FileMetadata? right,
        FileStateEntry? prev,
        CancellationToken ct)
    {
        if (left != null && right != null)
        {
            bool isIdentical = await AreFilesIdenticalAsync(left, right, job.CompareMethod, ct);
            if (isIdentical)
            {
                item.Action = SyncActionType.InSync;
                item.StatusDescription = "Pliki są identyczne";
                return;
            }

            // Files are different
            if (prev == null)
            {
                // No snapshot history: apply conflict policy
                ResolveConflict(job, item, left, right, "Brak historii synchronizacji, oba pliki istnieją i różnią się");
                return;
            }

            bool leftChanged = IsFileChangedFromSnapshot(left, prev);
            bool rightChanged = IsFileChangedFromSnapshot(right, prev);

            if (leftChanged && !rightChanged)
            {
                item.Action = SyncActionType.CopyLeftToRight;
                item.StatusDescription = "Zmodyfikowany po lewej stronie";
            }
            else if (!leftChanged && rightChanged)
            {
                item.Action = SyncActionType.CopyRightToLeft;
                item.StatusDescription = "Zmodyfikowany po prawej stronie";
            }
            else
            {
                // Both changed
                ResolveConflict(job, item, left, right, "Plik został zmodyfikowany po obu stronach");
            }
        }
        else if (left != null && right == null)
        {
            if (prev == null || !prev.ExistedOnRight)
            {
                // Newly created on Left
                item.Action = SyncActionType.CopyLeftToRight;
                item.StatusDescription = "Nowy plik po lewej stronie";
            }
            else
            {
                // Existed on Right in snapshot, but now missing -> deleted on Right
                bool leftChanged = IsFileChangedFromSnapshot(left, prev);
                if (!leftChanged)
                {
                    item.Action = SyncActionType.DeleteLeft;
                    item.StatusDescription = "Usunięty po prawej stronie (do usunięcia po lewej)";
                }
                else
                {
                    ResolveConflict(job, item, left, null, "Zmodyfikowany po lewej, usunięty po prawej");
                }
            }
        }
        else if (left == null && right != null)
        {
            if (prev == null || !prev.ExistedOnLeft)
            {
                // Newly created on Right
                item.Action = SyncActionType.CopyRightToLeft;
                item.StatusDescription = "Nowy plik po prawej stronie";
            }
            else
            {
                // Existed on Left in snapshot, but now missing -> deleted on Left
                bool rightChanged = IsFileChangedFromSnapshot(right, prev);
                if (!rightChanged)
                {
                    item.Action = SyncActionType.DeleteRight;
                    item.StatusDescription = "Usunięty po lewej stronie (do usunięcia po prawej)";
                }
                else
                {
                    ResolveConflict(job, item, null, right, "Zmodyfikowany po prawej, usunięty po lewej");
                }
            }
        }
        else
        {
            // Both deleted
            item.Action = SyncActionType.InSync;
            item.StatusDescription = "Usunięty z obu stron";
        }
    }

    private static void ResolveConflict(
        SyncJob job,
        SyncItem item,
        FileMetadata? left,
        FileMetadata? right,
        string reason)
    {
        switch (job.ConflictPolicy)
        {
            case ConflictResolutionPolicy.LeftWins:
                item.Action = SyncActionType.CopyLeftToRight;
                item.StatusDescription = $"{reason} (Reguła: Lewa strona wygrywa)";
                break;
            case ConflictResolutionPolicy.RightWins:
                item.Action = SyncActionType.CopyRightToLeft;
                item.StatusDescription = $"{reason} (Reguła: Prawa strona wygrywa)";
                break;
            case ConflictResolutionPolicy.NewerWins:
                if (left != null && right != null)
                {
                    if (left.LastModifiedUtc >= right.LastModifiedUtc)
                    {
                        item.Action = SyncActionType.CopyLeftToRight;
                        item.StatusDescription = $"{reason} (Reguła: Nowszy plik z lewej strony)";
                    }
                    else
                    {
                        item.Action = SyncActionType.CopyRightToLeft;
                        item.StatusDescription = $"{reason} (Reguła: Nowszy plik z prawej strony)";
                    }
                }
                else
                {
                    // Modified on one side, deleted on the other: keep the modified version.
                    item.Action = left != null ? SyncActionType.CopyLeftToRight : SyncActionType.CopyRightToLeft;
                    item.StatusDescription = $"{reason} (Reguła: zachowano zmodyfikowaną wersję)";
                }
                break;
            case ConflictResolutionPolicy.KeepBoth:
                if (left != null && right != null)
                {
                    // The copy name is assigned once all paths are known (AssignConflictCopyPaths).
                    item.Action = SyncActionType.KeepBoth;
                    item.StatusDescription = item.KeepBothLeftIsNewer
                        ? $"{reason} (Reguła: zachowaj obie - nowsza z lewej zostaje, starsza z prawej obok jako kopia konfliktu)"
                        : $"{reason} (Reguła: zachowaj obie - nowsza z prawej zostaje, starsza z lewej obok jako kopia konfliktu)";
                }
                else
                {
                    // Modified on one side, deleted on the other: keep the modified version.
                    item.Action = left != null ? SyncActionType.CopyLeftToRight : SyncActionType.CopyRightToLeft;
                    item.StatusDescription = $"{reason} (Reguła: zachowano zmodyfikowaną wersję)";
                }
                break;
            case ConflictResolutionPolicy.Manual:
            default:
                item.Action = SyncActionType.Conflict;
                item.StatusDescription = $"{reason} (Wymaga decyzji użytkownika)";
                break;
        }
    }

    private static bool IsFileChangedFromSnapshot(FileMetadata current, FileStateEntry snapshot)
    {
        if (current.Size != snapshot.Size) return true;
        var diff = (current.LastModifiedUtc - snapshot.LastModifiedUtc).Duration();
        return diff > FatTimestampTolerance;
    }

    private static async Task<bool> AreFilesIdenticalAsync(
        FileMetadata a,
        FileMetadata b,
        CompareMethod method,
        CancellationToken ct)
    {
        if (a.Size != b.Size)
        {
            return false;
        }

        var timeDiff = (a.LastModifiedUtc - b.LastModifiedUtc).Duration();
        bool dateMatches = timeDiff <= FatTimestampTolerance;

        if (method == CompareMethod.SizeAndDate)
        {
            return dateMatches;
        }

        if (method == CompareMethod.SizeAndDateWithHashFallback && dateMatches)
        {
            return true;
        }

        // Hash comparison required
        a.Hash ??= await FileHasher.ComputeXxHash64Async(a.FullPath, ct);
        b.Hash ??= await FileHasher.ComputeXxHash64Async(b.FullPath, ct);

        return string.Equals(a.Hash, b.Hash, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<SyncResult> ExecuteAsync(
        SyncJob job,
        SyncPlan plan,
        IProgress<SyncProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (plan.RequiresDeletionConfirmation && !plan.DeletionsConfirmed)
        {
            throw new InvalidOperationException(
                $"Synchronizacja wstrzymana - wymaga potwierdzenia usuwania. {plan.DeletionConfirmationReason}");
        }

        var spaceProblems = CheckFreeSpace(plan.Items, plan.ResolvedLeftPath, plan.ResolvedRightPath, job.UseSafeAtomicCopy, job.UseTrash);
        if (spaceProblems.Count > 0)
        {
            throw new IOException(string.Join(" ", spaceProblems));
        }

        // The engine is shared by the UI and the USB auto-sync service - never run two executions at once.
        await _executeLock.WaitAsync(ct);
        try
        {
            // ...and never the same job in two processes (UI + CLI, CLI from Task Scheduler): both would
            // copy over each other and overwrite each other's history.
            using var jobLock = _lockDirectory == null ? null : CrossProcessLock.TryAcquire(_lockDirectory, $"job-{job.Id:N}");
            if (_lockDirectory != null && jobLock == null)
            {
                throw new InvalidOperationException(
                    $"Zadanie '{job.Name}' jest właśnie synchronizowane przez inny proces FileSynchronizer (okno aplikacji albo wiersz poleceń). Spróbuj ponownie po jego zakończeniu.");
            }

            return await ExecuteCoreAsync(job, plan, progress, ct);
        }
        finally
        {
            _executeLock.Release();
        }
    }

    private async Task<SyncResult> ExecuteCoreAsync(
        SyncJob job,
        SyncPlan plan,
        IProgress<SyncProgressReport>? progress,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        int copiedCount = 0;
        int deletedCount = 0;
        int skippedCount = 0;
        int errorsCount = 0;
        long totalBytesTransferred = 0;
        var errors = new List<string>();

        var actionItems = plan.Items.Where(i => i.RequiresAction).ToList();

        int totalActions = actionItems.Count;
        int processedActions = 0;
        long totalBytesToTransfer = plan.TotalBytesToTransfer;

        async Task<long> CopyWithProgressAsync(SyncItem item, string src, string dst, string? trashPath, bool leftToRight)
        {
            var phase = leftToRight ? "Kopiowanie (Lewa ➡️ Prawa)..." : "Kopiowanie (Prawa ➡️ Lewa)...";
            // Verification needs the temporary file: the target is replaced only when the copy is proven good.
            var verifier = job.VerifyAfterCopy && job.UseSafeAtomicCopy ? VerificationHasher : null;
            var transferred = await CopyFileSafelyAsync(src, dst, job.UseSafeAtomicCopy, trashPath, verifier, bytesInFile =>
            {
                var totalNow = totalBytesTransferred + bytesInFile;
                var elapsedSec = stopwatch.Elapsed.TotalSeconds;
                var speed = elapsedSec > 0 ? totalNow / elapsedSec : 0;

                progress?.Report(new SyncProgressReport
                {
                    Phase = phase,
                    CurrentItemPath = item.RelativePath,
                    ProcessedItems = processedActions,
                    TotalItems = totalActions,
                    BytesTransferred = totalNow,
                    TotalBytes = totalBytesToTransfer,
                    BytesPerSecond = speed
                });
            }, ct);
            totalBytesTransferred += transferred;
            return transferred;
        }

        // Older version: renamed to the conflict copy on its side, then copied to the other side;
        // newer version: copied over to the freed name. Nothing is overwritten, so no trash is needed.
        async Task ExecuteKeepBothAsync(SyncItem item)
        {
            var copyRel = item.ConflictCopyRelativePath
                ?? throw new InvalidOperationException("Brak nazwy kopii konfliktu w planie.");
            bool leftNewer = item.KeepBothLeftIsNewer;
            var newerRoot = leftNewer ? plan.ResolvedLeftPath : plan.ResolvedRightPath;
            var olderRoot = leftNewer ? plan.ResolvedRightPath : plan.ResolvedLeftPath;
            var olderPath = Path.Combine(olderRoot, item.RelativePath);
            var olderCopyPath = Path.Combine(olderRoot, copyRel);

            File.Move(olderPath, olderCopyPath);
            try
            {
                item.BytesTransferred = await CopyWithProgressAsync(item, Path.Combine(newerRoot, item.RelativePath), olderPath, null, leftNewer);
            }
            catch
            {
                // Put the older version back - otherwise the next run would see it as deleted on this side.
                try
                {
                    if (!File.Exists(olderPath)) File.Move(olderCopyPath, olderPath);
                }
                catch (Exception restoreEx)
                {
                    SyncLog.Error($"Nie przywrócono '{olderPath}' z kopii konfliktu '{olderCopyPath}'.", restoreEx);
                }
                throw;
            }

            item.BytesTransferred += await CopyWithProgressAsync(item, olderCopyPath, Path.Combine(newerRoot, copyRel), null, !leftNewer);
        }

        var now = DateTime.Now;
        var trash = job.UseTrash ? new SyncTrash(now) : null;
        if (totalActions > 0)
        {
            SyncTrash.CleanUp(plan.ResolvedLeftPath, job.TrashRetentionDays, now);
            SyncTrash.CleanUp(plan.ResolvedRightPath, job.TrashRetentionDays, now);
        }

        try
        {
            foreach (var item in actionItems)
            {
                ct.ThrowIfCancellationRequested();
                processedActions++;
                item.Status = ItemSyncStatus.InProgress;

                try
                {
                    switch (item.Action)
                    {
                        case SyncActionType.KeepBoth:
                        {
                            await ExecuteKeepBothAsync(item);
                            copiedCount += 2;
                            item.Status = ItemSyncStatus.Completed;
                            break;
                        }

                        case SyncActionType.CopyLeftToRight:
                        case SyncActionType.CopyRightToLeft:
                        {
                            bool leftToRight = item.Action == SyncActionType.CopyLeftToRight;
                            var dstRoot = leftToRight ? plan.ResolvedRightPath : plan.ResolvedLeftPath;
                            var src = Path.Combine(leftToRight ? plan.ResolvedLeftPath : plan.ResolvedRightPath, item.RelativePath);
                            var dst = Path.Combine(dstRoot, item.RelativePath);
                            var trashPath = trash != null && File.Exists(dst) ? trash.GetTrashPath(dstRoot, item.RelativePath) : null;
                            item.BytesTransferred = await CopyWithProgressAsync(item, src, dst, trashPath, leftToRight);
                            copiedCount++;
                            item.Status = ItemSyncStatus.Completed;
                            break;
                        }

                        case SyncActionType.DeleteRight:
                        case SyncActionType.DeleteLeft:
                        {
                            var root = item.Action == SyncActionType.DeleteRight ? plan.ResolvedRightPath : plan.ResolvedLeftPath;
                            var target = Path.Combine(root, item.RelativePath);
                            if (File.Exists(target))
                            {
                                if (trash != null)
                                {
                                    SyncTrash.MoveFile(target, trash.GetTrashPath(root, item.RelativePath));
                                }
                                else
                                {
                                    ClearReadOnly(target);
                                    File.Delete(target);
                                }
                                deletedCount++;
                            }
                            item.Status = ItemSyncStatus.Completed;

                            progress?.Report(new SyncProgressReport
                            {
                                Phase = "Usuwanie...",
                                CurrentItemPath = item.RelativePath,
                                ProcessedItems = processedActions,
                                TotalItems = totalActions,
                                BytesTransferred = totalBytesTransferred,
                                TotalBytes = totalBytesToTransfer
                            });
                            break;
                        }

                        default:
                            skippedCount++;
                            item.Status = ItemSyncStatus.Skipped;
                            break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Not synchronized - its previous snapshot state is carried over.
                    item.Status = ItemSyncStatus.Pending;
                    throw;
                }
                catch (Exception ex)
                {
                    errorsCount++;
                    item.Status = ItemSyncStatus.Failed;
                    item.ErrorMessage = ex.Message;
                    errors.Add($"[{item.RelativePath}]: {ex.Message}");
                }
            }

            ct.ThrowIfCancellationRequested();
            ExecuteFolderActions(plan);
        }
        finally
        {
            // Persist what was done even when the run was cancelled midway.
            await UpdateSnapshotAfterSyncAsync(job, plan, CancellationToken.None);
        }

        stopwatch.Stop();

        int conflictsCount = plan.ConflictCount;
        job.LastSyncTimeUtc = DateTime.UtcNow;
        job.LastSyncStatus = errorsCount == 0
            ? $"Ukończono pomyślnie ({copiedCount} skopiowano, {deletedCount} usunięto{(conflictsCount > 0 ? $", {conflictsCount} konfliktów pominięto" : "")})"
            : $"Zakończono z błędami ({errorsCount} błędów, {copiedCount} skopiowano)";

        return new SyncResult
        {
            Success = errorsCount == 0,
            Duration = stopwatch.Elapsed,
            FilesCopied = copiedCount,
            FilesDeleted = deletedCount,
            FilesSkipped = skippedCount,
            ErrorsCount = errorsCount,
            TotalBytesTransferred = totalBytesTransferred,
            Errors = errors,
            ProcessedItems = plan.Items,
            SummaryMessage = job.LastSyncStatus
        };
    }

    private static void ClearReadOnly(string path)
    {
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
    }

    private static async Task<long> CopyFileSafelyAsync(
        string sourcePath,
        string targetPath,
        bool useAtomic,
        string? trashPathForExisting,
        Func<string, CancellationToken, Task<string>>? verifier,
        Action<long> progressCallback,
        CancellationToken ct)
    {
        var sourceHash = verifier != null ? new XxHash64() : null;
        var srcInfo = new FileInfo(sourcePath);
        if (!srcInfo.Exists)
        {
            throw new FileNotFoundException($"Plik źródłowy nie istnieje: {sourcePath}");
        }

        var targetDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        if (File.Exists(targetPath))
        {
            ClearReadOnly(targetPath);
        }

        string tempTargetPath = useAtomic ? $"{targetPath}{TempFileMarker}{Guid.NewGuid():N}" : targetPath;

        // Old version of the target moved to the trash; restored if the copy does not complete.
        string? trashedOldVersion = null;
        void MoveExistingToTrash()
        {
            if (trashPathForExisting != null && File.Exists(targetPath))
            {
                SyncTrash.MoveFile(targetPath, trashPathForExisting);
                trashedOldVersion = trashPathForExisting;
            }
        }

        long fileTransferred = 0;
        byte[] buffer = new byte[CopyBufferSize];
        var reportTimer = Stopwatch.StartNew();

        try
        {
            if (!useAtomic)
            {
                MoveExistingToTrash();
            }

            await using (var srcStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var dstStream = new FileStream(tempTargetPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous))
            {
                int read;
                while ((read = await srcStream.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await dstStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    sourceHash?.Append(buffer.AsSpan(0, read));
                    fileTransferred += read;

                    // Throttle progress so the UI dispatcher is not flooded (one report per 512 KB otherwise).
                    if (reportTimer.ElapsedMilliseconds >= ProgressReportIntervalMs)
                    {
                        progressCallback(fileTransferred);
                        reportTimer.Restart();
                    }
                }
                await dstStream.FlushAsync(ct);
                if (verifier != null)
                {
                    dstStream.Flush(flushToDisk: true); // push it to the device before reading it back
                }
            }

            progressCallback(fileTransferred);

            if (verifier != null && sourceHash != null)
            {
                var expected = Convert.ToHexString(sourceHash.GetCurrentHash());
                var actual = await verifier(tempTargetPath, ct);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(
                        $"Weryfikacja kopii nie powiodła się: zapisane dane '{targetPath}' różnią się od źródła (nośnik może być uszkodzony). Poprzednia wersja pliku została zachowana.");
                }
            }

            // Preserve timestamps
            File.SetCreationTimeUtc(tempTargetPath, srcInfo.CreationTimeUtc);
            File.SetLastWriteTimeUtc(tempTargetPath, srcInfo.LastWriteTimeUtc);

            if (useAtomic)
            {
                // Single replace operation - the target is never missing, even if the process dies here
                // (with the trash on, the old version is moved away just before, on the same volume).
                MoveExistingToTrash();
                File.Move(tempTargetPath, targetPath, overwrite: true);
            }
        }
        catch
        {
            if (useAtomic && File.Exists(tempTargetPath))
            {
                try { File.Delete(tempTargetPath); }
                catch (Exception ex) { SyncLog.Warn($"Nie usunięto pliku tymczasowego '{tempTargetPath}'.", ex); }
            }
            if (trashedOldVersion != null)
            {
                try
                {
                    if (!useAtomic && File.Exists(targetPath)) File.Delete(targetPath); // partial copy
                    if (!File.Exists(targetPath)) File.Move(trashedOldVersion, targetPath);
                }
                catch (Exception ex)
                {
                    SyncLog.Error($"Nie przywrócono poprzedniej wersji '{targetPath}' z kosza ('{trashedOldVersion}').", ex);
                }
            }
            throw;
        }

        return fileTransferred;
    }

    private async Task UpdateSnapshotAfterSyncAsync(SyncJob job, SyncPlan plan, CancellationToken ct)
    {
        try
        {
            var snapshot = new SyncStateSnapshot
            {
                JobId = job.Id,
                TimestampUtc = DateTime.UtcNow,
                LeftPath = job.LeftPath,
                RightPath = job.RightPath
            };

            foreach (var dir in plan.ScannedDirectories.Concat(plan.FolderActions.Select(a => a.RelativePath)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.Exists(Path.Combine(plan.ResolvedLeftPath, dir)) && Directory.Exists(Path.Combine(plan.ResolvedRightPath, dir)))
                {
                    snapshot.Directories.Add(dir);
                }
            }

            // A deleted folder that could not be removed on the other side yet (still holds excluded or new files)
            // stays "known" - otherwise the next run would take it for a new folder and recreate the deleted one.
            foreach (var pending in plan.FolderActions.Where(a => !a.Done && a.Action is FolderActionType.RemoveLeft or FolderActionType.RemoveRight))
            {
                if (!snapshot.Directories.Contains(pending.RelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    snapshot.Directories.Add(pending.RelativePath);
                }
            }

            foreach (var item in plan.Items)
            {
                var entry = BuildSnapshotEntry(item, plan.BaselineEntries);
                if (entry != null)
                {
                    snapshot.Entries[item.RelativePath] = entry;
                }
            }

            await _stateStore.SaveSnapshotAsync(snapshot, ct);
        }
        catch (Exception ex)
        {
            // Snapshot saving failure shouldn't fail the sync - the next analysis just sees more differences.
            SyncLog.Error($"Nie zapisano historii synchronizacji zadania '{job.Name}' ({job.Id}).", ex);
        }
    }

    /// <summary>
    /// Describes the state of a path after execution. Items that were not synchronized
    /// (conflicts, failures, cancellation) keep their previous entry, so the next analysis
    /// still sees the original change instead of mistaking it for a change on the other side.
    /// </summary>
    private static FileStateEntry? BuildSnapshotEntry(SyncItem item, IReadOnlyDictionary<string, FileStateEntry> baseline)
    {
        bool completed = item.Status == ItemSyncStatus.Completed;

        switch (item.Action)
        {
            case SyncActionType.InSync:
            {
                var meta = item.LeftFile ?? item.RightFile;
                if (meta == null) return null; // deleted on both sides
                return CreateEntry(item.RelativePath, meta, existedOnLeft: item.LeftFile != null, existedOnRight: item.RightFile != null);
            }

            case SyncActionType.CopyLeftToRight when completed && item.LeftFile != null:
                return CreateEntry(item.RelativePath, item.LeftFile, true, true);

            case SyncActionType.CopyRightToLeft when completed && item.RightFile != null:
                return CreateEntry(item.RelativePath, item.RightFile, true, true);

            case SyncActionType.KeepBoth when completed:
            {
                var newer = item.KeepBothLeftIsNewer ? item.LeftFile : item.RightFile;
                return newer == null ? null : CreateEntry(item.RelativePath, newer, true, true);
            }

            case SyncActionType.DeleteLeft when completed:
            case SyncActionType.DeleteRight when completed:
                return null;

            default:
                return baseline.TryGetValue(item.RelativePath, out var previous) ? previous : null;
        }
    }

    private static FileStateEntry CreateEntry(string relativePath, FileMetadata meta, bool existedOnLeft, bool existedOnRight) => new()
    {
        RelativePath = relativePath,
        Size = meta.Size,
        LastModifiedUtc = meta.LastModifiedUtc,
        Hash = meta.Hash,
        ExistedOnLeft = existedOnLeft,
        ExistedOnRight = existedOnRight
    };
}
