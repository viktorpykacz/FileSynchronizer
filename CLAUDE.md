# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

FileSynchronizer — a GoodSync-style, Windows-only (.NET 9, `net9.0-windows`, C# 13) sync/backup tool between local folders and USB drives. Two-phase model: **Analyze** (dry-run diff → `SyncPlan`) then **Execute**. User-facing strings, status messages and comments in UI/CLI are in **Polish** — keep new user-facing text in Polish.

Projects: `src/FileSynchronizer.Core` (all logic, no WPF), `src/FileSynchronizer.UI` (WPF, MVVM), `src/FileSynchronizer.Cli` (interactive menu console runner with a temp-folder demo), `tests/FileSynchronizer.Core.Tests` (xUnit, Core only).

## Commands

```powershell
dotnet build
dotnet test
dotnet test --filter "FullyQualifiedName~SyncEngineTests"          # one class
dotnet test --filter "FullyQualifiedName~SyncEngineTests.<Method>"  # one test
dotnet run --project src/FileSynchronizer.UI    # also: Uruchom_FileSynchronizer.bat
dotnet run --project src/FileSynchronizer.Cli
dotnet run --project src/FileSynchronizer.Cli -- --run "<job name or id>" [--yes] [--dry-run]   # headless, exit codes in CliExitCodes
```

No linter/formatter is configured. If the UI is running, `dotnet build` of the UI project fails on locked output files — close the app first.

## Working with Antigravity CLI (Gemini)
Claude leads; well-specified tasks (new tests, a pure Core class, repetitive edits across files, reading large files) can be delegated with `node tools/zlec-gemini.mjs --zadanie <id> --opis tools/zlecenia/<id>.md --pliki "<allowed files>"`. It runs `agy` in its own worktree (`%USERPROFILE%\.agy-worktrees\FileSynchronizer\<id>`) on branch `agy/<id>`, runs `dotnet restore` there first, then itself checks the changed files against the list, builds, runs `dotnet test` (parsed from `.trx`) and commits on that branch. Worktrees see only committed code, so commit before delegating. Only Claude merges to `main`, after reading `git diff main...agy/<id>`; clean up with `--zadanie <id> --sprzataj`. The script refuses to delegate agent instructions, `tools/`, `.sln`/`.csproj`, `*.xaml`, `Engine/SyncEngine.cs`, `State/` and `MainViewModel.cs`. Task state lives in `docs/plany/` (`[ ]`/`[~]`/`[?]`/`[x]`). Rules: `docs/orkiestracja.md`.

## Architecture

**Composition.** There is no DI container. `Core/Services/SyncServices.Create(dataDirectory?)` builds the object graph used by both entry points (UI `MainViewModel` constructor, CLI interactive and `--run`): `UsbDeviceWatcher` → `JsonSyncStateStore` (`<data>/snapshots`) → `JobManager` (`<data>/jobs.json`) → `SyncEngine(..., lockDirectory: <data>/locks)` → `UsbAutoSyncService(..., lockDirectory)`; data dir defaults to `%AppData%\FileSynchronizer`. A new Core service is wired there. Callers start auto-sync themselves.

**Cross-process locks** (`CrossProcessLock`: file opened with `FileShare.None` + `DeleteOnClose`, released by the OS even after a crash; not thread-affine). `ExecuteAsync` takes `locks/job-<id>.lock` and throws `InvalidOperationException` if another process (UI, CLI, Task Scheduler) is running the same job. `UsbAutoSyncService.Start()` returns false (and stays inactive) when another process holds `locks/autosync.lock` — only one process reacts to USB insertions. Engines created without `lockDirectory` (tests) skip cross-process locking.

**Persistence** (all under `%AppData%\FileSynchronizer\`):
- `jobs.json` — list of `SyncJob` (via `JobManager`, in-memory list guarded by a lock, saved atomically via `.tmp` + move).
- `snapshots\{jobId}.json` — `SyncStateSnapshot` per job (via `JsonSyncStateStore`). The snapshot is the "last known synced state" and is what makes two-way sync possible.
- Per sync side (not in AppData): `<root>\.sync\Kosz\<yyyy-MM-dd_HHmmss>\<relative path>` — trash (`SyncTrash`); the root `.sync` folder is never scanned.
- `app.log`, `app_startup.log` — UI diagnostics (UI uses a custom `Program.Main` as `StartupObject`, not `App.xaml` StartupUri).

Both stores write via `.tmp` + `File.Move(overwrite: true)` behind a `SemaphoreSlim` (saves happen concurrently from UI edits and auto-sync). A corrupt `jobs.json` is copied to `jobs.json.corrupt-<timestamp>` and treated as empty; a corrupt snapshot is treated as missing; snapshot save failures after sync are swallowed. After deserialization `JsonSyncStateStore` re-wraps `Entries` in an `OrdinalIgnoreCase` dictionary (System.Text.Json drops the comparer).

**USB path abstraction.** `SyncJob.LeftPath/RightPath` may be a normal path or a dynamic `usb://SERIAL:<volserial>/sub/dir` / `usb://LABEL:<label>/sub/dir` URI. `UsbPathResolver.ResolvePath` maps these to the current drive letter using `IUsbDeviceWatcher.GetConnectedDrives()`; serial comparison ignores dashes. Resolution happens at the start of `AnalyzeAsync`, and the resolved roots are stored on the `SyncPlan` (`ResolvedLeftPath/ResolvedRightPath`) — `ExecuteAsync` uses those, not the job paths.

**Sync engine (`Core/Engine/SyncEngine.cs`).**
- `AnalyzeAsync`: scan both sides with `FileScanner` (glob exclude/include via `PatternMatcher`; folder patterns like `.git/*` also match nested folders; `*.synctmp_*` leftovers are always skipped; keys are relative paths, case-insensitive), load snapshot, then per path decide a `SyncActionType`.
  - The snapshot stores the job's configured `LeftPath/RightPath`; if they differ from the job's current paths the snapshot is ignored (legacy snapshots without paths are accepted).
  - Two-way safety: if one side scans completely empty while the snapshot says files existed there, the snapshot is ignored and a message is added to `SyncPlan.Warnings` — an empty/foreign pendrive must never propagate as mass deletion.
  - `OneWayBackup`: Left is truth; orphans on Right deleted only if `DeleteOrphanFilesOnTarget`.
  - `TwoWaySync`: the union of paths includes snapshot entries; "changed" = differs from the snapshot entry (size or mtime beyond tolerance); deletions are detected via `ExistedOnLeft/ExistedOnRight` in the snapshot; both-changed or no-history-and-different go through `ResolveConflict` using `ConflictResolutionPolicy`.
  - `ConflictResolutionPolicy.KeepBoth` yields `SyncActionType.KeepBoth` (only when both versions exist; modified-vs-deleted keeps the modified one): the newer version (ties → left) keeps the name on both sides, the older one is renamed on its side to `SyncItem.ConflictCopyRelativePath` (`name (konflikt yyyy-MM-dd HHmm).ext`, assigned at the end of analysis, unique against scanned paths and disk) and copied to the other side; if copying the newer version fails, the rename is undone. Conflict policy, compare method, patterns, safe copy and trash retention are edited in the UI's „Ustawienia zaawansowane” expander.
- File equality (`CompareMethod`): size first, then mtime with a **2-second tolerance** (FAT/exFAT on USB sticks), hashing with xxHash64 (`FileHasher`) only for `HashOnly` or when the date differs under `SizeAndDateWithHashFallback`. Hashes are cached on `FileMetadata.Hash`.
- Folders (`SyncJob.SyncFolders`, default on): the scanner also returns folders; `PlanFolderActions` creates folders new on one side on the other (not with include patterns) and removes folders deleted on one side (`SyncStateSnapshot.Directories` = folders on both sides after the last run) or mirror orphans, when no file stays in them. `SyncPlan.FolderActions` run after the file actions; removals deepest first and only if the folder is really empty. Not-yet-removable deleted folders stay in the snapshot's folder list. `SyncPlan.HasWork` covers both kinds of actions.
- Safety checks at the end of `AnalyzeAsync`: a plan deleting all files of a side, or ≥10 files and >50% of a side, sets `SyncPlan.DeletionConfirmationReason`; `ExecuteAsync` throws unless `plan.DeletionsConfirmed` (UI asks, CLI needs `--yes`, auto-sync skips the job and raises `AutoSyncFailed`). Free space is checked per side as the peak of a sequential walk (atomic copy needs the full new size; with the trash on, deletions and overwrites free nothing) — a warning in analysis, `IOException` before execution. The free-space source is injectable via the `SyncEngine` constructor (tests).
- `ExecuteAsync`: serialized by a `SemaphoreSlim` (UI and auto-sync share one engine); runs only `RequiresAction` items; per-item exceptions are recorded on the item (`Status=Failed`, `ErrorMessage`) and don't abort the run. Copy goes to `<target>.synctmp_<guid>` when `UseSafeAtomicCopy`, timestamps copied, then `File.Move(overwrite: true)`; with `VerifyAfterCopy` (atomic copy only) the source is hashed while copying and the flushed temp file read back (`SyncEngine.VerificationHasher`, internal for tests) before it replaces the target. With `SyncJob.UseTrash` (default on) deletes and the old version of an overwritten file are moved to the side's trash (the old version only after the new one is fully written, restored if the copy fails); trash runs older than `TrashRetentionDays` are removed when a run has actions. The snapshot is rebuilt in a `finally` (also on cancellation) by `BuildSnapshotEntry`: completed copies record the **copy source's** metadata, completed deletes drop the entry, `InSync` records real per-side existence, and everything not synchronized (conflicts, failures, cancelled) **carries over its previous entry from `SyncPlan.BaselineEntries`** — otherwise an unresolved conflict would look like a one-sided change next run and be silently overwritten/deleted. `job.LastSyncTimeUtc/LastSyncStatus` are mutated — callers must persist the job via `JobManager` themselves.

**CLI.** No arguments = interactive menu (also starts auto-sync). `--run` parses via `Core/Services/CliArguments.cs` + `JobSelector` (id, then case-insensitive name), never prompts and does not start `UsbAutoSyncService`; exit codes 0 ok, 1 errors, 2 conflicts left, 3 usage, 4 deletion confirmation needed, 5 job not found/ambiguous.

**Auto-sync.** `UsbDeviceWatcher` uses WMI `__InstanceCreationEvent/__InstanceDeletionEvent` on `Win32_LogicalDisk` (initialized on a background task) and raises `DriveConnected/DriveDisconnected` on non-UI threads. `UsbAutoSyncService` serializes runs with a `SemaphoreSlim(1,1)`, matches enabled jobs with `AutoSyncOnUsbConnect` by `TargetUsbVolumeSerial`, `TargetUsbVolumeLabel` or by their `usb://` paths, then runs Analyze+Execute and raises `AutoSyncStarted/Completed/Failed`. UI handlers for these and for watcher events must marshal to the Dispatcher (`MainViewModel` has a helper around `Application.Current.Dispatcher.Invoke`).

**Plan decisions.** Before execution the user can override any non-`InSync` item from the plan table's context menu (multi-select): `Engine/SyncPlanDecisions.Apply` (keep left / keep right / keep both / skip / reset). The proposal is kept in `SyncItem.ProposedAction`/`ProposedDescription`; keep-left with no left file becomes `DeleteRight` (and vice versa); skip = `Skipped`, which carries the history over so the item comes back next run. Conflict-copy names come from `ConflictCopyNames` (shared with analysis).

**UI.** Every persisted `JobViewModel` property change is auto-saved by `MainViewModel.OnJobPropertyChanged` (there is no Save button; `SaveJobCommand` is unbound); changing paths/direction/orphan-deletion clears the current plan. A plan is executed with the job matching `SyncPlan.JobId`, can be executed only once (`_planExecuted`), and an analysis result is discarded if `_planGeneration` changed meanwhile. Hand-written MVVM (`Common/ObservableObject.SetField`, `Common/RelayCommands.cs`, value converters in `Common/Converters.cs`); styles/dark theme in `App.xaml`. `MainViewModel` is the hub (jobs, drives, plan grid, progress); `JobViewModel`/`SyncItemViewModel`/`DriveItemViewModel` wrap Core models. Tray icon is a raw `Shell_NotifyIcon` P/Invoke (`Services/TrayIconService.cs`), not WinForms `NotifyIcon`. „Uruchamiaj z Windows” writes `HKCU\...\Run\FileSynchronizer` = `"<exe>" --tray` (`Services/AutostartService.cs`); with `--tray` `Program.Main` runs without showing the window (a second launch brings it to front).

## Conventions

- File-scoped namespaces; nullable enabled — avoid `!`.
- Keep `FileSynchronizer.Core` free of WPF references (it is the only project under test).
- Long-running Core APIs take `IProgress<SyncProgressReport>?` and `CancellationToken ct = default`.
- Never delete or overwrite a user file directly in the engine: go through the trash path (`SyncTrash`) unless `UseTrash` is off. Format sizes with `ByteFormatter.Format`.
- Any file write must be atomic (temp file + move) and preserve `CreationTimeUtc`/`LastWriteTimeUtc`; checksums use `System.IO.Hashing.XxHash64`.
- Tests: xUnit, each test class creates a unique `%TEMP%\FileSyncTests_<guid>` tree and deletes it in `Dispose()`. Use `MockUsbDeviceWatcher` (defined in `SyncEngineTests.cs`) and a `JsonSyncStateStore` pointed at the temp dir — never the real `%AppData%` stores.
- `.cursorrules`, `.github/copilot-instructions.md` and `AGENTS.md` mirror these rules; keep them consistent if conventions change.
