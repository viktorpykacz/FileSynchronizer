using System.IO;
using FileSynchronizer.Core.Diagnostics;
using FileSynchronizer.Core.Models;

namespace FileSynchronizer.Core.Engine;

/// <summary>
/// Scans local directories recursively, building file metadata with exclusion/inclusion filtering.
/// </summary>
public static class FileScanner
{
    public static async Task<Dictionary<string, FileMetadata>> ScanDirectoryAsync(
        string rootPath,
        IReadOnlyList<string> excludePatterns,
        IReadOnlyList<string> includePatterns,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var (files, _) = await ScanAsync(rootPath, excludePatterns, includePatterns, progress, ct);
        return files;
    }

    /// <summary>Files plus every scanned (not excluded) folder below the root, as "a/b" relative paths.</summary>
    /// <remarks>Runs on the thread pool: enumerating a large tree must never block the caller (UI thread).</remarks>
    public static Task<(Dictionary<string, FileMetadata> Files, HashSet<string> Directories)> ScanAsync(
        string rootPath,
        IReadOnlyList<string> excludePatterns,
        IReadOnlyList<string> includePatterns,
        IProgress<string>? progress = null,
        CancellationToken ct = default) =>
        Task.Run(() => Scan(rootPath, excludePatterns, includePatterns, progress, ct), ct);

    /// <summary>Minimum time between progress messages - one per folder would flood the UI dispatcher.</summary>
    private const int ProgressIntervalMs = 200;

    private static (Dictionary<string, FileMetadata> Files, HashSet<string> Directories) Scan(
        string rootPath,
        IReadOnlyList<string> excludePatterns,
        IReadOnlyList<string> includePatterns,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var lastReport = System.Diagnostics.Stopwatch.StartNew();
        var result = new Dictionary<string, FileMetadata>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(rootPath))
        {
            return (result, directories);
        }

        var rootDir = new DirectoryInfo(rootPath);
        var queue = new Queue<DirectoryInfo>();
        queue.Enqueue(rootDir);

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var currentDir = queue.Dequeue();

            // Check if directory itself is excluded
            var dirRelPath = GetRelativePath(rootDir.FullName, currentDir.FullName);
            if (!string.IsNullOrEmpty(dirRelPath) && PatternMatcher.MatchesAny(dirRelPath + "/", excludePatterns))
            {
                continue;
            }

            if (progress != null && lastReport.ElapsedMilliseconds >= ProgressIntervalMs)
            {
                progress.Report($"Skanowanie ({result.Count} plików): {currentDir.FullName}");
                lastReport.Restart();
            }

            // Enumerate subdirectories safely
            string? currentSubDirPath = null;
            try
            {
                foreach (var subDir in currentDir.EnumerateDirectories())
                {
                    currentSubDirPath = subDir.FullName;

                    // Skip hidden system reparse points
                    var attributes = subDir.Attributes;
                    currentSubDirPath = null;
                    if ((attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
                    {
                        continue;
                    }

                    // Folder patterns like ".git/*" also apply to nested folders (e.g. "project/.git"),
                    // consistently with file patterns like "Thumbs.db" which match at any depth.
                    var subRel = GetRelativePath(rootDir.FullName, subDir.FullName);

                    // The engine's own folder (trash) at the root is never synchronized.
                    if (string.Equals(subRel, SyncTrash.MetaFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!PatternMatcher.MatchesAny(subRel + "/", excludePatterns) &&
                        !PatternMatcher.MatchesAny(subDir.Name + "/", excludePatterns))
                    {
                        queue.Enqueue(subDir);
                        directories.Add(subRel);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                // Skip directories without permission
                SyncLog.Warn($"Brak dostępu do folderu '{currentSubDirPath ?? currentDir.FullName}' - pominięto.", ex);
                continue;
            }
            catch (DirectoryNotFoundException ex)
            {
                SyncLog.Warn($"Folder '{currentSubDirPath ?? currentDir.FullName}' zniknął w trakcie skanowania - pominięto.", ex);
                continue;
            }

            // Enumerate files safely
            string? currentFilePath = null;
            try
            {
                foreach (var file in currentDir.EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();

                    // Leftovers of an interrupted atomic copy must never be synchronized.
                    if (file.Name.Contains(SyncEngine.TempFileMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var fileRel = GetRelativePath(rootDir.FullName, file.FullName);

                    // Check exclusions
                    if (PatternMatcher.MatchesAny(fileRel, excludePatterns))
                    {
                        continue;
                    }

                    // Check inclusions if configured
                    if (includePatterns.Count > 0 && !PatternMatcher.MatchesAny(fileRel, includePatterns))
                    {
                        continue;
                    }

                    currentFilePath = file.FullName;
                    var metadata = FileMetadata.FromFileInfo(file, fileRel);
                    currentFilePath = null;
                    result[metadata.RelativePath] = metadata;
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                SyncLog.Warn($"Brak dostępu podczas skanowania plików w '{currentFilePath ?? currentDir.FullName}' - pominięto.", ex);
                continue;
            }
            catch (FileNotFoundException ex)
            {
                SyncLog.Warn($"Plik lub folder '{currentFilePath ?? currentDir.FullName}' zniknął w trakcie skanowania - pominięto.", ex);
                continue;
            }
        }

        return (result, directories);
    }

    private static string GetRelativePath(string rootPath, string fullPath)
    {
        if (string.Equals(rootPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var rel = Path.GetRelativePath(rootPath, fullPath);
        return rel.Replace('\\', '/');
    }
}
