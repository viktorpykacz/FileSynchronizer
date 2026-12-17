using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using FileSynchronizer.Core.Devices;
using FileSynchronizer.Core.Engine;
using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using FileSynchronizer.Core.State;
using FileSynchronizer.UI.Common;
using Microsoft.Win32;

namespace FileSynchronizer.UI.ViewModels;

public class MainViewModel : ObservableObject, IDisposable
{
    private readonly SyncServices _services;
    private readonly IUsbDeviceWatcher _usbWatcher;
    private readonly ISyncStateStore _stateStore;
    private readonly IJobManager _jobManager;
    private readonly ISyncEngine _syncEngine;
    private readonly IUsbAutoSyncService _autoSyncService;

    private JobViewModel? _selectedJob;
    private SyncPlan? _currentPlan;
    private CancellationTokenSource? _cts;
    private bool _planExecuted;
    // Incremented whenever the current plan becomes stale (job switched / job settings edited),
    // so a running analysis does not publish a plan for outdated settings.
    private int _planGeneration;

    private bool _isBusy;
    private bool _isAnalyzing;
    private bool _isSyncing;
    private string _statusMessage = "Gotowy do pracy";
    private string _currentPhase = string.Empty;
    private string _currentItemText = string.Empty;
    private double _progressPercentage;
    private string _speedText = string.Empty;
    private string _progressCountText = string.Empty;

    public ObservableCollection<JobViewModel> Jobs { get; } = new();
    public ObservableCollection<DriveItemViewModel> AvailableDrives { get; } = new();
    public ObservableCollection<SyncItemViewModel> PlanItems { get; } = new();

    public JobViewModel? SelectedJob
    {
        get => _selectedJob;
        set
        {
            if (SetProperty(ref _selectedJob, value))
            {
                _planGeneration++;
                ClearPlan();
                _selectedJob?.RefreshDisplays(_usbWatcher.GetConnectedDrives());
                OnPropertyChanged(nameof(HasSelectedJob));
                OnPropertyChanged(nameof(CanAnalyze));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public event EventHandler<(string Title, string Message, bool IsError)>? NotificationRequested;

    public bool HasSelectedJob => SelectedJob != null;
    public bool IsBusy => _isBusy;
    public bool IsAnalyzing => _isAnalyzing;
    public bool IsSyncing => _isSyncing;

    /// <summary>Autostart entry in the user's Run key (read once, written on change).</summary>
    private bool? _startWithWindows;

    public bool StartWithWindows
    {
        get => _startWithWindows ??= ReadAutostart();
        set
        {
            if (value == StartWithWindows) return;
            try
            {
                Services.AutostartService.SetEnabled(value);
                _startWithWindows = value;
                StatusMessage = value
                    ? "✅ FileSynchronizer będzie uruchamiany z Windows (w zasobniku)."
                    : "Wyłączono uruchamianie z Windows.";
            }
            catch (Exception ex)
            {
                App.Log($"Autostart change failed: {ex}");
                StatusMessage = $"❌ Nie udało się zmienić uruchamiania z Windows: {ex.Message}";
            }
            OnPropertyChanged();
        }
    }

    private static bool ReadAutostart()
    {
        try
        {
            return Services.AutostartService.IsEnabled();
        }
        catch (Exception ex)
        {
            App.Log($"Autostart read failed: {ex}");
            return false;
        }
    }

    // ----- Plan table filter (B6): a filter on the default view the DataGrid binds to -----

    private ICollectionView? _planView;
    private ICollectionView PlanView => _planView ??= CreatePlanView();
    private PlanFilterMode _planFilter = PlanFilterMode.All;
    private string _planSearchText = string.Empty;

    public IReadOnlyList<EnumOption<PlanFilterMode>> PlanFilterOptions { get; } = new[]
    {
        new EnumOption<PlanFilterMode>(PlanFilterMode.All, "Wszystkie pliki"),
        new EnumOption<PlanFilterMode>(PlanFilterMode.Changed, "Bez identycznych"),
        new EnumOption<PlanFilterMode>(PlanFilterMode.Actions, "Tylko do wykonania"),
        new EnumOption<PlanFilterMode>(PlanFilterMode.Conflicts, "Tylko konflikty"),
    };

    public PlanFilterMode PlanFilter
    {
        get => _planFilter;
        set
        {
            if (SetProperty(ref _planFilter, value)) RefreshPlanFilter();
        }
    }

    public string PlanSearchText
    {
        get => _planSearchText;
        set
        {
            if (SetProperty(ref _planSearchText, value ?? string.Empty)) RefreshPlanFilter();
        }
    }

    public int PlanVisibleCount => PlanView.Cast<object>().Count();

    private ICollectionView CreatePlanView()
    {
        var view = CollectionViewSource.GetDefaultView(PlanItems);
        view.Filter = o => o is SyncItemViewModel vm && MatchesPlanFilter(vm);
        return view;
    }

    private bool MatchesPlanFilter(SyncItemViewModel vm)
    {
        bool modeOk = _planFilter switch
        {
            PlanFilterMode.Changed => vm.Action != SyncActionType.InSync,
            PlanFilterMode.Actions => vm.RequiresAction,
            PlanFilterMode.Conflicts => vm.IsConflict,
            _ => true
        };
        return modeOk && (_planSearchText.Length == 0 ||
                          vm.RelativePath.Contains(_planSearchText.Trim().Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshPlanFilter()
    {
        PlanView.Refresh();
        OnPropertyChanged(nameof(PlanVisibleCount));
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string CurrentPhase
    {
        get => _currentPhase;
        set => SetProperty(ref _currentPhase, value);
    }

    public string CurrentItemText
    {
        get => _currentItemText;
        set => SetProperty(ref _currentItemText, value);
    }

    public double ProgressPercentage
    {
        get => _progressPercentage;
        set => SetProperty(ref _progressPercentage, value);
    }

    public string SpeedText
    {
        get => _speedText;
        set => SetProperty(ref _speedText, value);
    }

    public string ProgressCountText
    {
        get => _progressCountText;
        set => SetProperty(ref _progressCountText, value);
    }

    // Summary Metrics for current plan
    public int PlanTotalCount => PlanItems.Count;
    public int PlanActionsCount => PlanItems.Count(i => i.RequiresAction);
    public int PlanConflictsCount => PlanItems.Count(i => i.IsConflict);
    public int PlanInSyncCount => PlanItems.Count(i => i.Action == SyncActionType.InSync);
    public string PlanSizeFormatted => ByteFormatter.Format(_currentPlan?.TotalBytesToTransfer ?? 0);
    public bool HasPlan => _currentPlan != null && PlanItems.Count > 0;
    public bool CanSync => _currentPlan != null && !_planExecuted && (PlanActionsCount > 0 || _currentPlan?.FolderActions.Count > 0) && !_isBusy;
    public bool CanAnalyze => HasSelectedJob && !_isBusy;

    public ICommand AddJobCommand { get; }
    public ICommand DeleteJobCommand { get; }
    public ICommand SaveJobCommand { get; }
    public ICommand BrowseLeftFolderCommand { get; }
    public ICommand BrowseRightFolderCommand { get; }
    public ICommand SelectUsbForRightCommand { get; }
    public ICommand RefreshDrivesCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand SyncCommand { get; }
    public ICommand CancelCommand { get; }

    // Plan table context menu - parameter: the grid's SelectedItems.
    public ICommand KeepLeftCommand { get; }
    public ICommand KeepRightCommand { get; }
    public ICommand KeepBothCommand { get; }
    public ICommand SkipItemCommand { get; }
    public ICommand ResetDecisionCommand { get; }

    public MainViewModel()
    {
        _services = SyncServices.Create();
        _usbWatcher = _services.UsbWatcher;
        _stateStore = _services.StateStore;
        _jobManager = _services.JobManager;
        _syncEngine = _services.Engine;
        _autoSyncService = _services.AutoSync;

        AddJobCommand = new RelayCommand(AddNewJob);
        DeleteJobCommand = new RelayCommand(DeleteSelectedJob, () => HasSelectedJob && !_isBusy);
        SaveJobCommand = new AsyncRelayCommand(SaveCurrentJobAsync);
        BrowseLeftFolderCommand = new RelayCommand(BrowseLeftFolder, () => HasSelectedJob && !_isBusy);
        BrowseRightFolderCommand = new RelayCommand(BrowseRightFolder, () => HasSelectedJob && !_isBusy);
        SelectUsbForRightCommand = new RelayCommand(SelectUsbDriveAsRight, _ => HasSelectedJob && !_isBusy);
        RefreshDrivesCommand = new RelayCommand(RefreshConnectedDrives);

        AnalyzeCommand = new AsyncRelayCommand(AnalyzeSelectedJobAsync, () => CanAnalyze);
        SyncCommand = new AsyncRelayCommand(ExecuteSyncAsync, () => CanSync);
        CancelCommand = new RelayCommand(CancelOperation, () => _isBusy);
        KeepLeftCommand = CreateDecisionCommand(UserDecision.KeepLeft);
        KeepRightCommand = CreateDecisionCommand(UserDecision.KeepRight);
        KeepBothCommand = CreateDecisionCommand(UserDecision.KeepBoth);
        SkipItemCommand = CreateDecisionCommand(UserDecision.Skip);
        ResetDecisionCommand = CreateDecisionCommand(UserDecision.Reset);

        // Setup USB events
        _usbWatcher.DriveConnected += (s, d) => RunOnUiThread(() =>
        {
            RefreshConnectedDrives();
            StatusMessage = $"🟢 Podłączono nośnik USB: {d.DisplayName}";
        });

        _usbWatcher.DriveDisconnected += (s, root) => RunOnUiThread(() =>
        {
            RefreshConnectedDrives();
            StatusMessage = $"🔴 Odłączono nośnik: {root}";
        });

        _autoSyncService.AutoSyncStarted += (s, e) => RunOnUiThread(() =>
        {
            StatusMessage = $"⚡ [Auto-Sync] Rozpoczęto synchronizację dla '{e.Job.Name}'...";
            NotificationRequested?.Invoke(this, ("⚡ Auto-Sync rozpoczęty", $"Wykryto USB. Rozpoczynanie synchronizacji dla '{e.Job.Name}'...", false));
        });

        _autoSyncService.AutoSyncCompleted += (s, e) => RunOnUiThread(() =>
        {
            StatusMessage = $"✔️ [Auto-Sync] Ukończono '{e.Job.Name}' (Skopiowano: {e.Result?.FilesCopied})";
            NotificationRequested?.Invoke(this, ("✔️ Auto-Sync zakończony sukcesem", $"Zadanie '{e.Job.Name}' ukończone. Skopiowano: {e.Result?.FilesCopied} plików.", false));
            Jobs.FirstOrDefault(j => j.Id == e.Job.Id)?.RefreshLastSync();
            if (SelectedJob?.Id == e.Job.Id && _currentPlan != null && !_isBusy)
            {
                // Files changed underneath the displayed plan.
                ClearPlan();
            }
        });

        _autoSyncService.AutoSyncFailed += (s, e) => RunOnUiThread(() =>
        {
            StatusMessage = $"❌ [Auto-Sync Błąd] '{e.Job.Name}': {e.ErrorMessage}";
            NotificationRequested?.Invoke(this, ("❌ Auto-Sync Błąd", $"Zadanie '{e.Job.Name}' nie powiodło się: {e.ErrorMessage}", true));
        });

        if (!_autoSyncService.Start())
        {
            StatusMessage = "ℹ️ Automatyczna synchronizacja USB działa w innym procesie FileSynchronizer (wiersz poleceń) - w tym oknie jest wyłączona.";
        }
        RefreshConnectedDrives();
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        await _jobManager.LoadJobsAsync();
        var jobsList = _jobManager.GetAllJobs();

        RunOnUiThread(() =>
        {
            Jobs.Clear();
            foreach (var job in jobsList)
            {
                Jobs.Add(CreateJobViewModel(job));
            }

            if (Jobs.Count == 0)
            {
                // Create a default starter job
                AddNewJob();
            }
            else
            {
                SelectedJob = Jobs[0];
            }
        });
    }

    public void RefreshConnectedDrives()
    {
        RunOnUiThread(() =>
        {
            AvailableDrives.Clear();
            var drives = _usbWatcher.GetConnectedDrives();
            foreach (var drive in drives)
            {
                AvailableDrives.Add(new DriveItemViewModel(drive));
            }
        });
    }

    private void AddNewJob()
    {
        var newJob = new SyncJob
        {
            Name = $"Zadanie {Jobs.Count + 1}",
            Direction = SyncDirection.OneWayBackup,
            AutoSyncOnUsbConnect = false
        };

        var vm = CreateJobViewModel(newJob);
        Jobs.Add(vm);
        SelectedJob = vm;
        _ = RunSafeAsync(() => _jobManager.AddJobAsync(newJob), "zapisu zadania");
    }

    private JobViewModel CreateJobViewModel(SyncJob job)
    {
        var vm = new JobViewModel(job);
        vm.PropertyChanged += OnJobPropertyChanged;
        return vm;
    }

    private void OnJobPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not JobViewModel vm) return;

        switch (e.PropertyName)
        {
            // Settings that change what the plan would contain - an existing plan is stale.
            case nameof(JobViewModel.LeftPath):
            case nameof(JobViewModel.RightPath):
            case nameof(JobViewModel.Direction):
            case nameof(JobViewModel.DeleteOrphanFilesOnTarget):
            case nameof(JobViewModel.UseTrash): // changes the free-space check of the plan
            case nameof(JobViewModel.UseSafeAtomicCopy):
            case nameof(JobViewModel.SyncFolders):
            case nameof(JobViewModel.ConflictPolicy):
            case nameof(JobViewModel.CompareMethod):
            case nameof(JobViewModel.ExcludePatternsText):
            case nameof(JobViewModel.IncludePatternsText):
                if (vm == SelectedJob)
                {
                    _planGeneration++;
                    ClearPlan();
                }
                break;

            // Other persisted settings.
            case nameof(JobViewModel.Name):
            case nameof(JobViewModel.AutoSyncOnUsbConnect):
            case nameof(JobViewModel.TargetUsbVolumeSerial):
            case nameof(JobViewModel.TargetUsbVolumeLabel):
            case nameof(JobViewModel.TrashRetentionDays):
            case nameof(JobViewModel.VerifyAfterCopy):
                break;

            default:
                return;
        }

        // Every edit in the form is persisted immediately (there is no "Save" button).
        _ = RunSafeAsync(() => _jobManager.UpdateJobAsync(vm.Model), "zapisu zadania");
    }

    private async Task RunSafeAsync(Func<Task> action, string operationName)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            App.Log($"Błąd {operationName}: {ex}");
            RunOnUiThread(() => StatusMessage = $"❌ Błąd {operationName}: {ex.Message}");
        }
    }

    private void DeleteSelectedJob()
    {
        if (SelectedJob == null) return;

        var result = MessageBox.Show(
            $"Czy na pewno chcesz usunąć zadanie '{SelectedJob.Name}'?",
            "Usuwanie zadania",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            var jobToDelete = SelectedJob;
            var idx = Jobs.IndexOf(jobToDelete);
            jobToDelete.PropertyChanged -= OnJobPropertyChanged;
            Jobs.Remove(jobToDelete);
            _ = RunSafeAsync(async () =>
            {
                await _jobManager.DeleteJobAsync(jobToDelete.Id);
                await _stateStore.DeleteSnapshotAsync(jobToDelete.Id);
            }, "usuwania zadania");

            SelectedJob = Jobs.Count > 0 ? Jobs[Math.Max(0, idx - 1)] : null;
        }
    }

    public async Task SaveCurrentJobAsync()
    {
        if (SelectedJob != null)
        {
            await _jobManager.UpdateJobAsync(SelectedJob.Model);
        }
    }

    private void BrowseLeftFolder()
    {
        if (SelectedJob == null) return;

        var connectedDrives = _usbWatcher.GetConnectedDrives();
        string initialDir = "";
        if (!string.IsNullOrWhiteSpace(SelectedJob.LeftPath))
        {
            var (ok, resolved, _) = UsbPathResolver.ResolvePath(SelectedJob.LeftPath, connectedDrives);
            if (ok && Directory.Exists(resolved)) initialDir = resolved;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Wybierz folder źródłowy (Left)",
            InitialDirectory = initialDir
        };

        if (dialog.ShowDialog() == true)
        {
            var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(dialog.FolderName, connectedDrives);
            if (isUsb && matchedDrive != null)
            {
                SelectedJob.LeftPath = usbUri;
                StatusMessage = $"Wybrano folder na pendrive: [{matchedDrive.DisplayName}]";
            }
            else
            {
                SelectedJob.LeftPath = dialog.FolderName;
            }

            ClearPlan();
            SelectedJob.RefreshDisplays(connectedDrives);
        }
    }

    private void BrowseRightFolder()
    {
        if (SelectedJob == null) return;

        var connectedDrives = _usbWatcher.GetConnectedDrives();
        string initialDir = "";
        if (!string.IsNullOrWhiteSpace(SelectedJob.RightPath))
        {
            var (ok, resolved, _) = UsbPathResolver.ResolvePath(SelectedJob.RightPath, connectedDrives);
            if (ok && Directory.Exists(resolved)) initialDir = resolved;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Wybierz folder docelowy (Right)",
            InitialDirectory = initialDir
        };

        if (dialog.ShowDialog() == true)
        {
            var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(dialog.FolderName, connectedDrives);
            if (isUsb && matchedDrive != null)
            {
                SelectedJob.RightPath = usbUri;
                SelectedJob.TargetUsbVolumeSerial = matchedDrive.VolumeSerialNumber;
                SelectedJob.TargetUsbVolumeLabel = matchedDrive.VolumeName;
                StatusMessage = $"Wybrano folder na pendrive: [{matchedDrive.DisplayName}]";
            }
            else
            {
                SelectedJob.RightPath = dialog.FolderName;
                SelectedJob.TargetUsbVolumeSerial = null;
                SelectedJob.TargetUsbVolumeLabel = null;
            }

            ClearPlan();
            SelectedJob.RefreshDisplays(connectedDrives);
        }
    }

    private void SelectUsbDriveAsRight(object? parameter)
    {
        if (SelectedJob == null || parameter is not DriveItemViewModel driveVm) return;

        SelectedJob.RightPath = driveVm.DynamicUsbUri;
        SelectedJob.TargetUsbVolumeSerial = driveVm.VolumeSerialNumber;
        SelectedJob.TargetUsbVolumeLabel = driveVm.VolumeName;
        SelectedJob.AutoSyncOnUsbConnect = true;

        ClearPlan();
        SelectedJob.RefreshDisplays(_usbWatcher.GetConnectedDrives());
        StatusMessage = $"Przypisano pendrive '{driveVm.DisplayName}' jako folder docelowy.";
    }

    private RelayCommand CreateDecisionCommand(UserDecision decision) => new(
        p => ApplyDecision(p, decision),
        p => _currentPlan != null && !_planExecuted && !_isBusy &&
             SelectedPlanItems(p).Any(vm => SyncPlanDecisions.CanApply(vm.Model, decision)));

    private static IEnumerable<SyncItemViewModel> SelectedPlanItems(object? parameter) =>
        parameter is System.Collections.IList list ? list.OfType<SyncItemViewModel>().ToList() : Enumerable.Empty<SyncItemViewModel>();

    /// <summary>User decision from the plan table, applied to every selected row it fits (the others are left alone).</summary>
    private void ApplyDecision(object? parameter, UserDecision decision)
    {
        var plan = _currentPlan;
        if (plan == null || _planExecuted || _isBusy) return;

        int changed = 0;
        foreach (var vm in SelectedPlanItems(parameter))
        {
            if (SyncPlanDecisions.Apply(plan, vm.Model, decision))
            {
                vm.RefreshAction();
                changed++;
            }
        }

        RefreshPlanMetrics();
        RefreshPlanFilter(); // e.g. resolved conflicts leave the "only conflicts" view
        StatusMessage = $"✏️ Zmieniono akcję dla {changed} plików. Do wykonania: {plan.ActionRequiredCount}, konflikty: {plan.ConflictCount}.";
    }

    private void ClearPlan()
    {
        _currentPlan = null;
        _planExecuted = false;
        PlanItems.Clear();
        RefreshPlanMetrics();
    }

    private void RefreshPlanMetrics()
    {
        OnPropertyChanged(nameof(PlanVisibleCount));
        OnPropertyChanged(nameof(PlanTotalCount));
        OnPropertyChanged(nameof(PlanActionsCount));
        OnPropertyChanged(nameof(PlanConflictsCount));
        OnPropertyChanged(nameof(PlanInSyncCount));
        OnPropertyChanged(nameof(PlanSizeFormatted));
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(CanSync));
        OnPropertyChanged(nameof(CanAnalyze));
    }

    private async Task AnalyzeSelectedJobAsync()
    {
        var jobVm = SelectedJob;
        if (jobVm == null) return;

        SetBusy(true, isAnalyzing: true);
        StatusMessage = "Analizowanie zawartości folderów...";
        CurrentPhase = "Przygotowywanie analizy...";
        ProgressPercentage = 0;
        SpeedText = string.Empty;
        ClearPlan();
        var generation = ++_planGeneration;

        var ct = ResetCancellation();

        try
        {
            var progress = new Progress<SyncProgressReport>(report =>
            {
                RunOnUiThread(() =>
                {
                    if (!_isBusy) return; // late report after the operation finished
                    CurrentPhase = report.Phase;
                    CurrentItemText = report.CurrentItemPath ?? "";
                    if (report.TotalItems > 0)
                    {
                        ProgressPercentage = report.ItemPercentage;
                        ProgressCountText = $"{report.ProcessedItems} / {report.TotalItems}";
                    }
                });
            });

            var plan = await _syncEngine.AnalyzeAsync(jobVm.Model, progress, ct);

            if (generation != _planGeneration)
            {
                // The user switched the job or edited its folders/mode while analysing.
                StatusMessage = "Ustawienia zadania zmieniły się w trakcie analizy - uruchom analizę ponownie.";
                return;
            }

            _currentPlan = plan;

            RunOnUiThread(() =>
            {
                PlanItems.Clear();
                foreach (var item in plan.Items)
                {
                    PlanItems.Add(new SyncItemViewModel(item));
                }

                RefreshPlanMetrics();
                ProgressPercentage = 100;
                CurrentPhase = "Analiza zakończona!";
                CurrentItemText = string.Empty;

                if (!plan.HasWork)
                {
                    StatusMessage = "✨ Foldery są w 100% zsynchronizowane. Brak wymaganych akcji.";
                }
                else
                {
                    var folders = plan.FolderActions.Count > 0 ? $", {plan.FolderActions.Count} folderów do utworzenia/usunięcia" : "";
                    StatusMessage = $"🔍 Znaleziono {plan.ActionRequiredCount} plików do zsynchronizowania ({plan.ConflictCount} konfliktów{folders}).";
                }

                if (plan.Warnings.Count > 0)
                {
                    var warningText = string.Join(Environment.NewLine, plan.Warnings);
                    StatusMessage = $"⚠️ {plan.Warnings[0]}";
                    MessageBox.Show(warningText, "Uwaga - analiza", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Analiza została anulowana przez użytkownika.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Błąd podczas analizy: {ex.Message}";
            MessageBox.Show(ex.Message, "Błąd analizy", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ExecuteSyncAsync()
    {
        var plan = _currentPlan;
        if (plan == null) return;

        // Always execute the plan with the job it was computed for.
        var jobVm = Jobs.FirstOrDefault(j => j.Id == plan.JobId);
        if (jobVm == null) return;

        if (plan.RequiresDeletionConfirmation && !plan.DeletionsConfirmed)
        {
            var answer = MessageBox.Show(
                $"{plan.DeletionConfirmationReason}\n\nPliki do usunięcia: {plan.DeleteCount}.\n\nCzy na pewno usunąć te pliki?",
                "Potwierdź usuwanie",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                StatusMessage = "Synchronizację anulowano - nie potwierdzono usuwania plików.";
                return;
            }

            plan.DeletionsConfirmed = true;
        }

        SetBusy(true, isSyncing: true);
        StatusMessage = "Trwa synchronizacja plików...";
        CurrentPhase = "Inicjalizacja kopiowania...";
        ProgressPercentage = 0;
        var ct = ResetCancellation();

        try
        {
            var progress = new Progress<SyncProgressReport>(report =>
            {
                RunOnUiThread(() =>
                {
                    if (!_isBusy) return; // late report after the operation finished
                    CurrentPhase = report.Phase;
                    CurrentItemText = report.CurrentItemPath ?? "";
                    ProgressPercentage = report.BytesPercentage > 0 ? report.BytesPercentage : report.ItemPercentage;
                    ProgressCountText = $"{report.ProcessedItems} / {report.TotalItems} plików";

                    var speedMb = report.BytesPerSecond / (1024 * 1024);
                    SpeedText = speedMb > 0 ? $"{speedMb:0.0} MB/s" : "";
                });
            });

            var result = await _syncEngine.ExecuteAsync(jobVm.Model, plan, progress, ct);

            RunOnUiThread(() =>
            {
                if (_currentPlan == plan)
                {
                    // The executed plan is now outdated - require a new analysis before syncing again.
                    _planExecuted = true;
                    foreach (var vm in PlanItems)
                    {
                        vm.RefreshState();
                    }
                }

                jobVm.RefreshLastSync();
                _ = RunSafeAsync(() => _jobManager.UpdateJobAsync(jobVm.Model), "zapisu zadania");

                ProgressPercentage = 100;
                CurrentPhase = "Synchronizacja ukończona!";
                CurrentItemText = string.Empty;
                SpeedText = string.Empty;

                if (result.Success)
                {
                    StatusMessage = $"🎉 Synchronizacja zakończona pomyślnie! Skopiowano {result.FilesCopied} plików w {result.Duration.TotalSeconds:0.0}s.";
                }
                else
                {
                    StatusMessage = $"⚠️ Zakończono z {result.ErrorsCount} błędami. Sprawdź szczegóły w tabeli.";
                }

                RefreshPlanMetrics();
            });
        }
        catch (OperationCanceledException)
        {
            if (_currentPlan == plan)
            {
                _planExecuted = true;
                foreach (var vm in PlanItems)
                {
                    vm.RefreshState();
                }
            }
            StatusMessage = "Synchronizacja została przerwana przez użytkownika. Uruchom analizę ponownie.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Błąd synchronizacji: {ex.Message}";
            MessageBox.Show(ex.Message, "Błąd synchronizacji", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private CancellationToken ResetCancellation()
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private void CancelOperation()
    {
        _cts?.Cancel();
        StatusMessage = "Trwa zatrzymywanie operacji...";
    }

    private void SetBusy(bool busy, bool isAnalyzing = false, bool isSyncing = false)
    {
        _isBusy = busy;
        _isAnalyzing = isAnalyzing;
        _isSyncing = isSyncing;

        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsAnalyzing));
        OnPropertyChanged(nameof(IsSyncing));
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(CanSync));
        CommandManager.InvalidateRequerySuggested();
    }

    private static void RunOnUiThread(Action action)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }

    public void Dispose()
    {
        _services.Dispose();
        _cts?.Dispose();
    }
}
