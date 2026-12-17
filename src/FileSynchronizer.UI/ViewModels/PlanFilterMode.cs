namespace FileSynchronizer.UI.ViewModels;

/// <summary>Which rows of the plan table are shown.</summary>
public enum PlanFilterMode
{
    All,

    /// <summary>Everything except identical files.</summary>
    Changed,

    /// <summary>Rows that will copy, delete or keep both.</summary>
    Actions,

    Conflicts
}
