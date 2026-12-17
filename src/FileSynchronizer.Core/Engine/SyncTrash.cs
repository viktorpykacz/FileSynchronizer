using System.Globalization;
using System.IO;
using FileSynchronizer.Core.Diagnostics;

namespace FileSynchronizer.Core.Engine;

/// <summary>
/// Per-side trash: files deleted or overwritten by a sync run are moved to
/// "&lt;root&gt;/.sync/Kosz/&lt;run stamp&gt;/&lt;relative path&gt;" instead of being lost. The trash lives inside the
/// synchronized root, so the move is a rename on the same volume. The ".sync" folder is never scanned.
/// </summary>
public sealed class SyncTrash
{
    public const string MetaFolderName = ".sync";
    public const string TrashFolderName = "Kosz";
    public const string RunStampFormat = "yyyy-MM-dd_HHmmss";

    private readonly string _runStamp;

    public SyncTrash(DateTime runTimeLocal)
    {
        _runStamp = runTimeLocal.ToString(RunStampFormat, CultureInfo.InvariantCulture);
    }

    public static string GetTrashRoot(string syncRoot) => Path.Combine(syncRoot, MetaFolderName, TrashFolderName);

    /// <summary>Where a file of this run goes; a free name is chosen if the path is already taken.</summary>
    public string GetTrashPath(string syncRoot, string relativePath)
    {
        var path = Path.Combine(GetTrashRoot(syncRoot), _runStamp, relativePath);
        if (!File.Exists(path))
        {
            return path;
        }

        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    public static void MoveFile(string sourcePath, string trashPath)
    {
        var dir = Path.GetDirectoryName(trashPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.Move(sourcePath, trashPath);
    }

    /// <summary>
    /// Removes run folders older than <paramref name="retentionDays"/> (0 or less = keep forever).
    /// Folders whose name is not a run stamp are left alone. Errors are ignored - cleanup must never fail a sync.
    /// </summary>
    public static void CleanUp(string syncRoot, int retentionDays, DateTime nowLocal)
    {
        if (retentionDays <= 0)
        {
            return;
        }

        var trashRoot = GetTrashRoot(syncRoot);
        try
        {
            if (!Directory.Exists(trashRoot))
            {
                return;
            }

            var cutoff = nowLocal.AddDays(-retentionDays);
            foreach (var runDir in Directory.EnumerateDirectories(trashRoot))
            {
                if (!DateTime.TryParseExact(Path.GetFileName(runDir), RunStampFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var stamp) || stamp >= cutoff)
                {
                    continue;
                }

                try
                {
                    foreach (var file in Directory.EnumerateFiles(runDir, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    Directory.Delete(runDir, recursive: true);
                }
                catch (IOException ex)
                {
                    SyncLog.Warn($"Nie usunięto starego przebiegu kosza '{runDir}'.", ex);
                }
                catch (UnauthorizedAccessException ex)
                {
                    SyncLog.Warn($"Nie usunięto starego przebiegu kosza '{runDir}'.", ex);
                }
            }
        }
        catch (IOException ex)
        {
            SyncLog.Warn($"Nie udało się oczyścić kosza '{trashRoot}'.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            SyncLog.Warn($"Nie udało się oczyścić kosza '{trashRoot}'.", ex);
        }
    }
}
