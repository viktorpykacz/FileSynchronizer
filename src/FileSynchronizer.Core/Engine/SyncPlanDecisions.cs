using System.Globalization;
using System.IO;
using FileSynchronizer.Core.Models;

namespace FileSynchronizer.Core.Engine;

/// <summary>What the user chose for a plan item in the plan table.</summary>
public enum UserDecision
{
    /// <summary>The left version wins (copied right, or the right file deleted if the left one is gone).</summary>
    KeepLeft,

    /// <summary>The right version wins (copied left, or the left file deleted if the right one is gone).</summary>
    KeepRight,

    /// <summary>Both versions are kept (only when both exist) - see <see cref="SyncActionType.KeepBoth"/>.</summary>
    KeepBoth,

    /// <summary>Nothing happens in this run; the item keeps its history and comes back in the next analysis.</summary>
    Skip,

    /// <summary>Back to what the analysis proposed.</summary>
    Reset
}

/// <summary>
/// User decisions on an analyzed, not yet executed plan (conflicts, but also any proposed action can be overridden).
/// Executing such an item is ordinary: the engine records copies/deletes in the history as usual, and skipped items
/// carry their previous history entry over.
/// </summary>
public static class SyncPlanDecisions
{
    public static bool CanApply(SyncItem item, UserDecision decision)
    {
        if (item.Status != ItemSyncStatus.Pending)
        {
            return false;
        }

        var proposed = item.ProposedAction ?? item.Action;
        if (proposed is SyncActionType.InSync or SyncActionType.Error)
        {
            return false; // nothing to decide
        }

        bool left = item.LeftFile != null;
        bool right = item.RightFile != null;
        return decision switch
        {
            UserDecision.KeepLeft or UserDecision.KeepRight => left || right,
            UserDecision.KeepBoth => left && right,
            UserDecision.Skip => true,
            UserDecision.Reset => item.ProposedAction != null,
            _ => false
        };
    }

    /// <summary>Applies the decision; returns false (and changes nothing) when it does not apply to the item.</summary>
    public static bool Apply(SyncPlan plan, SyncItem item, UserDecision decision) =>
        Apply(plan, item, decision, DateTime.Now);

    internal static bool Apply(SyncPlan plan, SyncItem item, UserDecision decision, DateTime nowLocal)
    {
        if (!CanApply(item, decision))
        {
            return false;
        }

        if (decision == UserDecision.Reset)
        {
            item.Action = item.ProposedAction ?? item.Action;
            item.StatusDescription = item.ProposedDescription;
            item.ConflictCopyRelativePath = item.ProposedConflictCopyRelativePath;
            item.ProposedAction = null;
            item.ProposedDescription = null;
            item.ProposedConflictCopyRelativePath = null;
            return true;
        }

        if (item.ProposedAction == null)
        {
            item.ProposedAction = item.Action;
            item.ProposedDescription = item.StatusDescription;
            item.ProposedConflictCopyRelativePath = item.ConflictCopyRelativePath;
        }

        bool left = item.LeftFile != null;
        bool right = item.RightFile != null;
        item.ConflictCopyRelativePath = null;

        switch (decision)
        {
            case UserDecision.KeepLeft:
                item.Action = left ? SyncActionType.CopyLeftToRight : SyncActionType.DeleteRight;
                item.StatusDescription = left
                    ? "Decyzja użytkownika: zachowaj wersję z lewej"
                    : "Decyzja użytkownika: zachowaj lewą stronę (usuń plik z prawej)";
                break;

            case UserDecision.KeepRight:
                item.Action = right ? SyncActionType.CopyRightToLeft : SyncActionType.DeleteLeft;
                item.StatusDescription = right
                    ? "Decyzja użytkownika: zachowaj wersję z prawej"
                    : "Decyzja użytkownika: zachowaj prawą stronę (usuń plik z lewej)";
                break;

            case UserDecision.KeepBoth:
                item.Action = SyncActionType.KeepBoth;
                ConflictCopyNames.Assign(new[] { item }, plan.Items, plan.ResolvedLeftPath, plan.ResolvedRightPath, nowLocal);
                item.StatusDescription = $"Decyzja użytkownika: zachowaj obie (starsza jako '{Path.GetFileName(item.ConflictCopyRelativePath)}')";
                break;

            case UserDecision.Skip:
                item.Action = SyncActionType.Skipped;
                item.StatusDescription = "Decyzja użytkownika: pomiń w tej synchronizacji";
                break;
        }

        return true;
    }
}

/// <summary>Names for the older version kept by <see cref="SyncActionType.KeepBoth"/>.</summary>
internal static class ConflictCopyNames
{
    /// <summary>
    /// "dir/name (konflikt 2026-12-17 1430).ext" for each target item - unique among all plan paths, names already
    /// given to other items, and files on disk (excluded files are not scanned but must not be overwritten either).
    /// </summary>
    public static void Assign(IEnumerable<SyncItem> targets, IEnumerable<SyncItem> allItems, string leftPath, string rightPath, DateTime nowLocal)
    {
        var all = allItems.ToList();
        var taken = new HashSet<string>(all.Select(i => i.RelativePath), StringComparer.OrdinalIgnoreCase);
        foreach (var other in all)
        {
            if (other.ConflictCopyRelativePath != null) taken.Add(other.ConflictCopyRelativePath);
        }

        var stamp = nowLocal.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);

        foreach (var item in targets)
        {
            var slash = item.RelativePath.LastIndexOf('/');
            var dir = slash >= 0 ? item.RelativePath[..(slash + 1)] : string.Empty;
            var fileName = item.RelativePath[(slash + 1)..];
            var name = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);

            for (int n = 1; ; n++)
            {
                var suffix = n == 1 ? $" (konflikt {stamp})" : $" (konflikt {stamp} {n})";
                var candidate = $"{dir}{name}{suffix}{ext}";
                if (!taken.Contains(candidate) &&
                    !File.Exists(Path.Combine(leftPath, candidate)) &&
                    !File.Exists(Path.Combine(rightPath, candidate)))
                {
                    taken.Add(candidate);
                    item.ConflictCopyRelativePath = candidate;
                    break;
                }
            }
        }
    }
}
