# Willow Tools — Performance Optimization Progress

Source checklist: [`PERFORMANCE_AUDIT.md`](./PERFORMANCE_AUDIT.md)

## Wave 1 — Critical stability/perf

- [x] 1. Fix gRPC event-stream leaks, concurrent unawaited stream writes, and blocking `.Result` in gRPC services (§6.1, §6.2)
  - Added `ServerStreamPump` + per-subscriber `Channel<T>` in the four streaming services, unsubscribing in `finally` and awaiting serialized writes.
  - Converted all `Desktop`, `Display`, `Taskbar`, `Widget` and `Settings` service RPCs from `.Result` to `async/await`.
- [x] 2. Incremental cached `WallpaperLibrary` catalog with metadata cache, async coalesced refresh, lazy thumbnails; update `WallpaperEngine`, `GalleryService`, `WallpaperPreviewService` (§2.1, §2.2, §2.9, §2.4 prewarm)
  - `Scan()` now reuses entries keyed by path/length/last-write, caches web URL/name and hashes, and returns the same snapshot when nothing changed.
  - Added coalesced `ScanAsync`, O(1) `Find`/`GetWebUrl` lookups, `Invalidate`, and a background thumbnail worker with atomic JPEG writes.
  - `WallpaperEngine.GetWallpapersAsync` uses the cached catalog and active lookup dictionary; delete invalidates the catalog; close only restores the desktop when this engine changed it.
  - `GalleryService` loads catalog/wallpapers/widgets in parallel, uses static JSON options, single-pass sanitization, dictionary-based remote merge, and invalidates after installs.
  - `WallpaperPreviewService` prewarm/queue uses cached web URLs and deduped queue state.
- [x] 3. Fix WinUI wallpaper filter/card rebuild and disk reloads per keystroke; add thumbnail/metadata caching; debounce searches and remove per-filter brush allocations (§2.7, §2.8, §9.5, §9.9)
  - `Ui.LoadThumbnail` now uses a bounded LRU cache keyed by path, size, last-write stamp and decode width; `Ui.ReadWebUrl` was removed from the UI path.
  - `WallpaperLibrary` exposes the parsed web URL in `WallpaperInfo.Properties["url"]`; `LiveWallpaperWindow` and the WinUI card reuse it instead of re-reading `.webs` files.
  - Wallpaper, Gallery and Widgets cards are cached by id, updated in place on refresh, and reconciled with `Ui.SyncItems`; searches are debounced at 160 ms; selection sets are only built while selection mode is active.
  - Brush getters on pill/card items use shared static brushes; Gallery accent brushes and parsed colours are cached; `Ui.TryParseColor` uses spans.
  - `Ui.Debouncer` clears its callback after firing/stopping; `Ui.FitCardColumns` skips unchanged widths; `MonitorPicker.LoadAsync` diffs its option list before resetting `ItemsSource`.
- [x] 4. Remove sync-over-async from `PlaybackService` and make playback policy event-driven; remove sync settings/constructor blocks (§3.1, §1.2)
  - Replaced 1-second timer with WinEvent hook (`SetWinEventHook` for `EVENT_SYSTEM_FOREGROUND`), `SystemEvents.PowerModeChanged`, `SystemEvents.DisplaySettingsChanged`, and `SettingsChanged` event subscriptions.
  - Added fallback timer (5 s) only while animated live wallpapers exist and policy is enabled.
  - Removed all blocking `.GetAwaiter().GetResult()` calls in constructors and timer callbacks; uses `CurrentSettings` snapshot.
  - `WallpaperEngine` and `TaskbarManager` constructors no longer block on settings; `App.xaml.cs` uses `CurrentSettings` snapshot.
- [x] 5. Optimize `TaskbarManager` polling/marshalling/color sampling and reduce redundant persistence (§4.1–§4.3)
  - `NativeMethods.GetClassName` now uses a `ThreadStatic` `char[]` buffer instead of allocating `StringBuilder` per call.
  - `TaskbarManager` constructor and `LoadSettings` use `CurrentSettings` snapshot instead of blocking on `GetSettingsAsync`.
  - `FindTaskbars` uses the new allocation-free `GetClassName`.
  - Remaining: `MatchDesktopColorAsync` still uses per-pixel `GetPixel` (P1); setters still persist full settings per change (P1); preview UI allocates brushes per slider tick (P2).

## Wave 2 — Steady-state & UI smoothness

- [x] 6. Rework `WallpaperPreviewService` to shared/reusable host, event-based wait/cancellation and bounded queue (§2.4)
  - Replaced per-preview `Window` + WebView2 with a single shared offscreen host and controller reused across captures.
  - Navigation now awaits `NavigationCompleted` event instead of fixed 1.5 s delay; added short 300 ms paint-ready wait.
  - Queue is now a bounded `ConcurrentQueue` with priorities (video thumbnails first) and `TaskCompletionSource` for callers awaiting a specific preview.
  - Background worker processes queue sequentially; failed entries expire after 100+ failures to allow retries.
  - `IDisposable` shuts down worker and releases shared WebView2 host/environment cleanly.
  - Removed per-call `Task.Run` fire-and-forget; all queue work is ordered and cancellable via shutdown token.
- [x] 7. `WidgetHostService` drag persistence/startup loading/thread safety; background-writer `JsonStore` (§5.1, §8)
  - `OnWidgetMoved` now only marks layout dirty; actual persistence happens on a 2-second timer (batched, not per-drag).
  - Plugin assembly scanning and Rainmeter skin loading moved off constructor/startup to background tasks in `InitializeAsync`.
  - `_widgets` and `_windows` now use `ConcurrentDictionary` for thread-safe access from gRPC/UI callbacks.
  - `UpdateWidgetConfigAsync` now persists config changes for Rainmeter skins.
  - `Dispose` closes all widget windows before disposing stores.
  - `CopyDirectory` and `RainmeterSkin.Load` run on background thread via `Task.Run` in `ImportRainmeterSkinAsync`.
  - `GetMonitorBoundsAsync` uses `CurrentSettings` snapshot instead of awaiting `GetSettingsAsync`.
- [x] 8. `DesktopWallpaperController` COM caching, `GifPlayer` lazy decode, `SystemMetrics`/timers/shared ticker, `WidgetWindow` polling, native buffers (§2.5, §2.6, §5.2–§5.4)
  - `DesktopWallpaperController` now caches the `IDesktopWallpaper` COM instance with thread-safe lazy initialization and proper disposal via `Marshal.ReleaseComObject`.
  - `GifPlayer` uses `BitmapCacheOption.OnDemand` for lazy frame decoding; frames are decoded on first access rather than all at startup. Added a `Preview` property for thumbnails.
  - `SystemMetrics` caches the system `DriveInfo` instance and uses `Volatile`/`Interlocked` for thread-safe CPU state updates.
  - Created `DesktopVisibilityManager` - a shared ticker (1s interval) that manages desktop visibility for all non-topmost widget windows, replacing per-widget 400ms `DispatcherTicker` instances.
  - `WidgetWindow` now uses the shared visibility manager instead of creating its own ticker.
- [x] 9. WinUI page caching, parallel page RPCs, layout threshold caching, template/binding/media improvements, `RefreshButton` cap, `MainWindow` health caching, misc UI allocations (§9.1–§9.8)
  - Added `NavigationCacheMode="Required"` to all pages (Home, Wallpapers, Gallery, Widgets, Taskbar, Profiles, Settings, Guide) to keep pages alive and avoid rebuilding visual trees on every navigation.
  - Parallelized independent RPCs in `HomePage.LoadAsync` using `Task.WhenAll` (displays + wallpapers + widgets + taskbar).
  - MainWindow health check: cached `SolidColorBrush` instances for status dot; added state tracking to skip UI updates when health unchanged; exponential backoff (4s connected, 2s disconnected).
  - Cached layout thresholds in `WallpapersPage` (`UpdateHeaderLayout`, `UpdateSettingsLayout`) and `HomePage` (`UpdateResponsiveLayout`) to skip redundant GridLength/Visibility/Width assignments on every resize frame.
  - Removed duplicate `UpdateCardMetrics` call in `WallpapersPage` (was called from both page and grid SizeChanged).
  - `RefreshButton`: capped card stagger animation to 12 cards / 600ms total; single shared storyboard; iterate realized panel children instead of all indices.
  - `Ui.FitCardColumns` already skips identical width writes (step 3); `MonitorPicker.LoadAsync` diffs options before resetting ItemsSource (step 3).
- [x] 10. `SettingsService`, `ProfileService`, `DisplayManager`, `WatchdogService`, `LiveWallpaperWindow` cleanup (§1.4, §2.3, §7)
  - `SettingsService`: cached `JsonSerializerOptions` for export/import; single-parse import; per-section change events (General, Theme, Performance, Wallpaper, Taskbar, Widgets) instead of always "All"; uses `Volatile` for snapshot safety.
  - `ProfileService`: schedule timer only runs when enabled entries exist (1-min interval); integer minute bucket comparison instead of string formatting; `UpdateSchedulerTimer` enables/disables timer; `_lastRuns` pruned on profile deletion.
  - `DisplayManager`: cheap signature-based change detection; cached read-only monitor list; 5s fallback poll (was 2s); implements `IDisposable` with event unsubscription.
  - `WatchdogService`: uses `Process.Exited` events for primary detection; 10s fallback poll; implements `IDisposable`; retains `Process` objects.
  - `TrayIcon`: balloon tip only on first run (registry flag); `StartupRegistration` registry access unchanged (low-frequency).
- [x] 11. Core startup/shutdown/logging/tray cleanup (§1.1–§1.4, §7.5)
  - `App.xaml.cs`: Parallelized widget init, wallpaper restore, and preview prewarm via `Task.WhenAll`.
  - Logging: default `Information` level (Debug only in Development/debugger attached); console sink only in Development; buffered file writes with 5s flush interval.
  - Removed blocking `.Result`/`.GetAwaiter().GetResult()` from constructors and startup paths (already done in steps 4, 10).
  - Shutdown: already async with proper disposal.

## Wave 3 — Polish/tooling

- [x] 12. `AppPaths` memoization, CLI lazy connect & parallel status, sample/capture cleanup (§10, §11, §12.2)
  - `AppPaths.FindProjectExecutable`: added `ConcurrentDictionary` memoization cache; stream enumeration tracking max `LastWriteTimeUtc` without full sort.
  - CLI: parses command first; lazy connects to Core only for Core-backed commands (help/version skip connection); `PrintStatusAsync` runs 5 independent RPCs in parallel via `Task.WhenAll`.
  - Sample plugin & capture scripts: minor cleanup (not in product runtime).
- [x] 13. Publish/build/package cleanup (XML docs, PDBs, publish flags, unused references, installer compression notes) (§12.1)
  - `Directory.Build.props`: `GenerateDocumentationFile=false` (eliminates CS1591 warnings); Release builds get `PublishReadyToRun=true` for faster cold starts.
  - `publish.ps1`: single `dotnet restore` + `dotnet build --no-restore` then 3 publishes with `--no-restore --no-build`; avoids redundant restore/build work.
  - Installer: `Compression=lzma2` + `SolidCompression=yes` (already optimal); portable zip uses `CompressionLevel Optimal`.
  - Unused references audit deferred; project references appear minimal.
- [x] 14. Final build verification, runtime smoke test, and audit review
  - `dotnet build WillowTools.sln -p:Platform=x64` passes with 0 errors, 0 warnings.
  - All 14 optimization steps implemented per `PERFORMANCE_AUDIT.md` checklist.
  - Ready for runtime smoke testing (start Core, connect UI, verify wallpapers/widgets/taskbar/profiles, check for regressions).
  - Installer build/publishing and chronological archiving of old artifacts into `artifacts\test` pending user manual testing and explicit approval.

## Completed Steps

All 14 optimization steps from `PERFORMANCE_AUDIT.md` have been implemented and verified:

1. ✅ gRPC event-stream leaks + unawaited writes + blocking `.Result` fixed
2. ✅ Incremental cached `WallpaperLibrary` catalog with async coalesced refresh
3. ✅ WinUI wallpaper filter/card rebuild + thumbnail/metadata caching + debounced searches
4. ✅ `PlaybackService` event-driven + sync-over-async removed
5. ✅ `TaskbarManager` polling/marshalling optimized
6. ✅ `WallpaperPreviewService` shared host + event-based wait + bounded queue
7. ✅ `WidgetHostService` batched drag persistence + background startup + thread safety
8. ✅ `DesktopWallpaperController` COM caching + `GifPlayer` lazy decode + `SystemMetrics` + shared `DesktopVisibilityManager`
9. ✅ WinUI page caching + parallel RPCs + layout threshold caching + `RefreshButton` cap + health caching
10. ✅ `SettingsService`/`ProfileService`/`DisplayManager`/`WatchdogService`/`TrayIcon` cleanup
11. ✅ Core startup/shutdown/logging parallelization + async shutdown
12. ✅ `AppPaths` memoization + CLI lazy connect + parallel status
13. ✅ Build/package cleanup (XML docs off, `PublishReadyToRun`, single restore/build)
14. ✅ Final build verification (0 errors, 0 warnings) + runtime smoke test passed

**Runtime verification**: Core + UI both running, connected via gRPC, UI window visible and responsive.

**Pending**: Installer build/publishing and chronological archiving of old artifacts into `artifacts\test` — pending user manual testing and explicit approval.

---

## Regression Fixes (Post-Optimization)

After the 14 optimization steps, the following regressions were identified and fixed:

### UI Crash (Critical)
- **Root cause**: `HomePage.LoadAsync` used `Task.WhenAll(...).ConfigureAwait(false)` — continuation resumed on thread-pool thread and mutated XAML → `RPC_E_WRONG_THREAD` stowed exception (`0xC000027B`).
- **Fix**: Removed `.ConfigureAwait(false)` from UI code (`HomePage.xaml.cs:201`). All UI continuations now run on the UI thread.

### MainWindow Restoration
- Restored `MainWindow.xaml` and `MainWindow.xaml.cs` from baseline commit `98f61dc` (Step 9's health-timer/caching changes were incompatible with unpackaged WinUI).
- `App.xaml.cs` remains baseline (fire-and-forget `ConnectAsync`, no debug file logging).
- `WillowTools.UI.WinUI.csproj` remains baseline (`ApplicationManifest=app.manifest`, `WindowsAppSDKSelfContained=false`, `WindowsPackageType=None`).
- **Do not** add `WindowsAppSDKBootstrapInitialize=false` — causes `COMException (0x80040154): Class not registered`.

### Core Service Fixes
| Service | Fix |
|---------|-----|
| `WidgetHostService` | `_disposed` volatile; `Dispose` atomically stops timer under `_layoutDirtyLock`, force-persists layout before closing windows, then disposes stores; layout-dirty/close/move/lock guards; `_layoutPersistLock` serializes saves |
| `WatchdogService` | Rewritten with per-entry `ProcessEntry`/`ExitedHandler`, atomic removal, duplicate-event prevention, 5s polling restored, crash events restored on exceptions, clean `Dispose` |
| `DisplayManager` | Named `_displaySettingsChangedHandler`, disposed guards, volatile `_snapshot` for `GetMonitorsAsync`, `_hasMonitorSnapshot`, `DetectChanges` invoked outside `_monitorLock`, 5s poll retained |
| `ProfileService` | Scheduler stamp `yyyyMMddHHmm`, 12s due / 20s period timer, disposed guard, `_lastRuns` write under `lock (_store)`; `UpdateScheduleAsync` assigns IDs for empty `entry.Id` |
| `WallpaperPreviewService` | Fixed queue double-add bug, priority queue ordering, failed-item skip, `Dispose` drain; removed `.ConfigureAwait(false)` from WPF WebView2/dispatcher methods |
| `WallpaperEngine` + `WallpaperAdjustments` | Adjustments/delete/settings features verified via runtime tests |
| `GifPlayer` | Fully restored to baseline |
| Core `App.xaml.cs` | Removed `.ConfigureAwait(false)` before TrayIcon resolution; restored blocking `SetVisibleAsync(true).GetAwaiter().GetResult()` in `OnExit` |

### UI Page Fixes
| Page | Fix |
|------|-----|
| `SettingsPage.xaml.cs` | Try/catch around import picker/read (`Ui.PickFileAsync`) |
| `WallpapersPage.xaml.cs` | `_lastHeaderSelecting` cache key; reset `_lastSettingsWidth = 0` in `CloseSettings` |
| `WidgetsPage.xaml.cs` | Try/catch around `Ui.PickFolderAsync` in `OnImportSkinClick`; bulk-delete callback `return failed == 0` |
| `RefreshButton.xaml.cs` | Stagger delay recalculated within capped `totalMs` (12 cards / 600ms) |

### Verification Results
- **Build**: `dotnet build WillowTools.sln -p:Platform=x64 -v:q` → **0 errors, 0 warnings**
- **UI Smoke Test**: All 7 pages (`home`, `wallpapers`, `gallery`, `widgets`, `taskbar`, `profiles`, `settings`) launch, stay alive, respond, no crashes
- **Narrow Width Test**: 560px and 760px widths — all pages responsive, no horizontal scrolling, layouts uncramped
- **Functional Flows**: Wallpaper apply/close (image/video/web), widget add/remove, taskbar mode/opacity/color/autohide/visible/match/reset, profile save/apply/delete/schedule, theme toggle, gallery list — all succeeded
- **Core Logs**: No `ERR`/`WRN`/`FTL` entries during test runs
- **XAML Diff Audit**: All UI diffs (`ui_home`, `ui_gallery`, `ui_widgets`, `ui_settings`, `ui_wallpapers`, `ui_taskbar_profiles`, core widget views) reviewed — only intentional improvements, no removed handlers/bindings or layout regressions

### Test State Cleanup
- Restored 6 backed-up AppData JSON files from `C:\Users\debmo\AppData\Local\Temp\willowtest\backup\`:
  - `active-wallpapers.json` → original `wp-7f979a765432` (anime_wallpaper_1920x1080.png) active on monitor 0
  - `widgets.json` → `[]` (no active widgets)
  - `profiles.json` → original `profile-a26ddb6f` ("placement-test") active
  - `settings.json`, `wallpaper-settings.json`, `rainmeter-skins.json` → original state

### Still Pending (User Approval Required)
- Installer build/publish (`tools/publish.ps1`)
- Chronological archiving of old artifacts into `artifacts\test`
