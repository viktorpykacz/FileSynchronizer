using FileSynchronizer.Core.Models;
using FileSynchronizer.UI.Common;

namespace FileSynchronizer.UI.ViewModels;

public class JobViewModel : ObservableObject
{
    public SyncJob Model { get; }

    public Guid Id => Model.Id;

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name != value)
            {
                Model.Name = value;
                OnPropertyChanged();
            }
        }
    }

    public string LeftPath
    {
        get => Model.LeftPath;
        set
        {
            if (Model.LeftPath != value)
            {
                Model.LeftPath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LeftDisplayPath));
                OnPropertyChanged(nameof(IsLeftUsb));
                OnPropertyChanged(nameof(LeftFriendlyDisplay));
            }
        }
    }

    public string RightPath
    {
        get => Model.RightPath;
        set
        {
            if (Model.RightPath != value)
            {
                Model.RightPath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RightDisplayPath));
                OnPropertyChanged(nameof(IsRightUsb));
                OnPropertyChanged(nameof(RightFriendlyDisplay));
            }
        }
    }

    public string LeftDisplayPath => string.IsNullOrWhiteSpace(Model.LeftPath) ? "Wybierz folder źródłowy..." : Model.LeftPath;
    public string RightDisplayPath => string.IsNullOrWhiteSpace(Model.RightPath) ? "Wybierz folder docelowy / USB..." : Model.RightPath;

    public bool IsLeftUsb => FileSynchronizer.Core.Devices.UsbPathResolver.IsUsbDynamicPath(Model.LeftPath);
    public bool IsRightUsb => FileSynchronizer.Core.Devices.UsbPathResolver.IsUsbDynamicPath(Model.RightPath);

    private IReadOnlyList<DriveDeviceInfo> _cachedDrives = Array.Empty<DriveDeviceInfo>();

    public string LeftFriendlyDisplay => IsLeftUsb
        ? FileSynchronizer.Core.Devices.UsbPathResolver.GetFriendlyDisplayPath(Model.LeftPath, _cachedDrives)
        : Model.LeftPath;

    public string RightFriendlyDisplay => IsRightUsb
        ? FileSynchronizer.Core.Devices.UsbPathResolver.GetFriendlyDisplayPath(Model.RightPath, _cachedDrives)
        : Model.RightPath;

    public void RefreshDisplays(IReadOnlyList<DriveDeviceInfo> drives)
    {
        _cachedDrives = drives;
        OnPropertyChanged(nameof(IsLeftUsb));
        OnPropertyChanged(nameof(IsRightUsb));
        OnPropertyChanged(nameof(LeftFriendlyDisplay));
        OnPropertyChanged(nameof(RightFriendlyDisplay));
        OnPropertyChanged(nameof(LeftDisplayPath));
        OnPropertyChanged(nameof(RightDisplayPath));
    }

    public SyncDirection Direction
    {
        get => Model.Direction;
        set
        {
            if (Model.Direction != value)
            {
                Model.Direction = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOneWayBackup));
                OnPropertyChanged(nameof(IsTwoWaySync));
                OnPropertyChanged(nameof(DirectionName));
                OnPropertyChanged(nameof(DirectionIcon));
            }
        }
    }

    public bool IsOneWayBackup
    {
        get => Model.Direction == SyncDirection.OneWayBackup;
        set
        {
            if (value) Direction = SyncDirection.OneWayBackup;
        }
    }

    public bool IsTwoWaySync
    {
        get => Model.Direction == SyncDirection.TwoWaySync;
        set
        {
            if (value) Direction = SyncDirection.TwoWaySync;
        }
    }

    public string DirectionName => Model.Direction == SyncDirection.OneWayBackup ? "Kopia 1-kierunkowa (Backup)" : "Synchronizacja 2-kierunkowa (Obustronna)";
    public string DirectionIcon => Model.Direction == SyncDirection.OneWayBackup ? "➡️" : "🔄";

    public bool AutoSyncOnUsbConnect
    {
        get => Model.AutoSyncOnUsbConnect;
        set
        {
            if (Model.AutoSyncOnUsbConnect != value)
            {
                Model.AutoSyncOnUsbConnect = value;
                OnPropertyChanged();
            }
        }
    }

    public bool DeleteOrphanFilesOnTarget
    {
        get => Model.DeleteOrphanFilesOnTarget;
        set
        {
            if (Model.DeleteOrphanFilesOnTarget != value)
            {
                Model.DeleteOrphanFilesOnTarget = value;
                OnPropertyChanged();
            }
        }
    }

    private static readonly EnumOption<ConflictResolutionPolicy>[] AllConflictPolicyOptions =
    {
        new EnumOption<ConflictResolutionPolicy>(ConflictResolutionPolicy.Manual, "Pytaj (rozstrzygam w tabeli)"),
        new EnumOption<ConflictResolutionPolicy>(ConflictResolutionPolicy.NewerWins, "Nowszy plik wygrywa"),
        new EnumOption<ConflictResolutionPolicy>(ConflictResolutionPolicy.KeepBoth, "Zachowaj obie wersje"),
        new EnumOption<ConflictResolutionPolicy>(ConflictResolutionPolicy.LeftWins, "Lewa strona (źródło) wygrywa"),
        new EnumOption<ConflictResolutionPolicy>(ConflictResolutionPolicy.RightWins, "Prawa strona (cel) wygrywa"),
    };

    private static readonly EnumOption<CompareMethod>[] AllCompareMethodOptions =
    {
        new EnumOption<CompareMethod>(CompareMethod.SizeAndDate, "Rozmiar i data (szybko)"),
        new EnumOption<CompareMethod>(CompareMethod.SizeAndDateWithHashFallback, "Rozmiar i data, przy różnej dacie suma kontrolna"),
        new EnumOption<CompareMethod>(CompareMethod.HashOnly, "Zawsze suma kontrolna (wolno, najdokładniej)"),
    };

    // Instance properties: WPF bindings do not resolve static properties through an instance path.
    public IReadOnlyList<EnumOption<ConflictResolutionPolicy>> ConflictPolicyOptions => AllConflictPolicyOptions;
    public IReadOnlyList<EnumOption<CompareMethod>> CompareMethodOptions => AllCompareMethodOptions;

    public ConflictResolutionPolicy ConflictPolicy
    {
        get => Model.ConflictPolicy;
        set
        {
            if (Model.ConflictPolicy != value)
            {
                Model.ConflictPolicy = value;
                OnPropertyChanged();
            }
        }
    }

    public CompareMethod CompareMethod
    {
        get => Model.CompareMethod;
        set
        {
            if (Model.CompareMethod != value)
            {
                Model.CompareMethod = value;
                OnPropertyChanged();
            }
        }
    }

    public bool UseSafeAtomicCopy
    {
        get => Model.UseSafeAtomicCopy;
        set
        {
            if (Model.UseSafeAtomicCopy != value)
            {
                Model.UseSafeAtomicCopy = value;
                OnPropertyChanged();
            }
        }
    }

    public bool SyncFolders
    {
        get => Model.SyncFolders;
        set
        {
            if (Model.SyncFolders != value)
            {
                Model.SyncFolders = value;
                OnPropertyChanged();
            }
        }
    }

    public bool VerifyAfterCopy
    {
        get => Model.VerifyAfterCopy;
        set
        {
            if (Model.VerifyAfterCopy != value)
            {
                Model.VerifyAfterCopy = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>0 = keep the trash forever.</summary>
    public int TrashRetentionDays
    {
        get => Model.TrashRetentionDays;
        set
        {
            value = Math.Max(0, value);
            if (Model.TrashRetentionDays != value)
            {
                Model.TrashRetentionDays = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>One glob pattern per line (edited as text, stored as a list).</summary>
    public string ExcludePatternsText
    {
        get => string.Join(Environment.NewLine, Model.ExcludePatterns);
        set
        {
            var patterns = ParsePatterns(value);
            if (!patterns.SequenceEqual(Model.ExcludePatterns))
            {
                Model.ExcludePatterns = patterns;
                OnPropertyChanged();
            }
        }
    }

    public string IncludePatternsText
    {
        get => string.Join(Environment.NewLine, Model.IncludePatterns);
        set
        {
            var patterns = ParsePatterns(value);
            if (!patterns.SequenceEqual(Model.IncludePatterns))
            {
                Model.IncludePatterns = patterns;
                OnPropertyChanged();
            }
        }
    }

    private static List<string> ParsePatterns(string? text) =>
        (text ?? string.Empty)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public bool UseTrash
    {
        get => Model.UseTrash;
        set
        {
            if (Model.UseTrash != value)
            {
                Model.UseTrash = value;
                OnPropertyChanged();
            }
        }
    }

    public string? TargetUsbVolumeSerial
    {
        get => Model.TargetUsbVolumeSerial;
        set
        {
            if (Model.TargetUsbVolumeSerial != value)
            {
                Model.TargetUsbVolumeSerial = value;
                OnPropertyChanged();
            }
        }
    }

    public string? TargetUsbVolumeLabel
    {
        get => Model.TargetUsbVolumeLabel;
        set
        {
            if (Model.TargetUsbVolumeLabel != value)
            {
                Model.TargetUsbVolumeLabel = value;
                OnPropertyChanged();
            }
        }
    }

    public DateTime? LastSyncTimeUtc
    {
        get => Model.LastSyncTimeUtc;
        set
        {
            if (Model.LastSyncTimeUtc != value)
            {
                Model.LastSyncTimeUtc = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LastSyncTimeFormatted));
            }
        }
    }

    public string LastSyncTimeFormatted => Model.LastSyncTimeUtc.HasValue
        ? Model.LastSyncTimeUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
        : "Nigdy";

    public string LastSyncStatus
    {
        get => Model.LastSyncStatus ?? "Gotowy do analizy";
        set
        {
            if (Model.LastSyncStatus != value)
            {
                Model.LastSyncStatus = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Raises change notifications after the engine updated LastSyncTimeUtc / LastSyncStatus on the model directly.
    /// </summary>
    public void RefreshLastSync()
    {
        OnPropertyChanged(nameof(LastSyncTimeUtc));
        OnPropertyChanged(nameof(LastSyncTimeFormatted));
        OnPropertyChanged(nameof(LastSyncStatus));
    }

    public JobViewModel(SyncJob model)
    {
        Model = model;
    }
}
