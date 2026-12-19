# Willow Tools — Performance Optimization Audit

> Scope: code-level audit of the entire workspace — Core, WinUI dashboard, gRPC server/client, shared libraries, CLI, build/publish/installer, samples and developer tools. No source code was changed as part of this audit.

## Priority Legend

- **P0** — Dominant steady-state/startup cost, resource leak, or contention. Fix first.
- **P1** — Clear high-impact improvement.
- **P2** — Useful polish or build-time/low-frequency improvement.

---

## Top Priorities (Suggested Order)

1. **P0 — gRPC event-stream subscription leak + unawaited concurrent writes** (`Core/GrpcServices/*`)
2. **P0 — Full wallpaper library rescan/re-read/re-decode on nearly every operation** (`WallpaperLibrary.cs`, `WallpaperEngine.cs`, `GalleryService.cs`)
3. **P0 — UI filter/search rebuilds every card and reloads thumbnails/metadata from disk per keystroke** (`WallpapersPage.xaml.cs`, `Ui.cs`)
4. **P0 — Sync-over-async blocking on RPC/timer/UI paths** (`GrpcServices/*`, `PlaybackService.cs`, `WallpaperEngine.cs`, `TaskbarManager.cs`, `App.xaml.cs`)
5. **P0 — `PlaybackService` 1-second timer with fullscreen Win32 probing every tick** (`PlaybackService.cs`)
6. **P0 — `TaskbarManager` 1.5-second `EnumWindows` + class-name polling and per-pixel color sampling** (`TaskbarManager.cs`, `NativeMethods.cs`)
7. **P0 — `WallpaperPreviewService` serialized WebView2 previews with fixed delays and per-preview windows** (`WallpaperPreviewService.cs`)
8. **P1 — `WidgetHostService` serializes layout on every drag move + synchronous startup plugin/skin disk loading** (`WidgetHostService.cs`, `JsonStore.cs`)
9. **P1 — Per-widget 400 ms desktop visibility polling + per-widget timers** (`WidgetWindow.xaml.cs`, `SystemMetrics.cs`, timed widgets)
10. **P1 — `DesktopWallpaperController` creates COM instance per call; `GifPlayer` eagerly decodes all frames twice** (`DesktopWallpaperController.cs`, `GifPlayer.cs`)

---

## 1. Core Startup & Orchestration

### 1.1 P1 — Serial startup path with duplicate scans and blocking loads
`src/WillowTools.Core/App.xaml.cs:60-89`

Startup runs: `BuildHost` → `StartGrpcServer` → `await _host.StartAsync` → `await GetSettingsAsync()` → `StartupRegistration.Apply` → `await WidgetHostService.InitializeAsync()` (sync assembly/plugin/skin loading inside) → `await WallpaperEngine.RestoreStateAsync()` (full library scans via `Find`/fallback `Scan` in a loop) → `WallpaperPreviewService.Prewarm()` (another `Scan()`). Settings loading is also performed synchronously again in constructors (`WallpaperEngine.cs:67`, `TaskbarManager.cs:633`), and widget startup loading happens on the startup path.

**Fix:** Load settings once at startup and pass the snapshot to services; parallelize independent startup steps (`Task.WhenAll` for non-Win32/incompatible parts); defer non-critical work (`Prewarm`, gallery catalog fetch, plugin discovery) until after the gRPC server is responsive or lazily on first use; remove synchronous `GetAwaiter().GetResult()` from constructors.

### 1.2 P0/P1 — Sync-over-async and `.Result` in startup callbacks/shutdown
- `App.xaml.cs:67-76`: `GetSettingsAsync().ContinueWith(..., task.Result ...)` without fault/cancel checks; use an `async` handler or event payload.
- `App.xaml.cs:228`: `taskbar?.SetVisibleAsync(true).GetAwaiter().GetResult()` blocks shutdown thread; make `OnExit` path async/timed and avoid deadlock risk.
- `WallpaperEngine.cs:67`, `WallpaperEngine.cs:474`; `TaskbarManager.cs:633`; `PlaybackService.cs:117`: blocking settings access.
- All gRPC service implementations block on manager APIs (see §6.2).

### 1.3 P2 — Logging overhead in production
`App.xaml.cs:103-114`

Serilog is configured at `MinimumLevel.Debug()` with both console and file sinks for a background `WinExe`. Debug logging plus synchronous file writes adds startup/runtime overhead and unnecessary data.

**Fix:** default to `Information` (allow Debug override via config/`appsettings.Development.json`), drop the console sink for production or condition it on debugger attached, use buffered/rolling file settings (`buffered`, `flushToDiskInterval`) or an async sink. UI `App.LogError` (`UI.WinUI/App.xaml.cs:106-119`) does synchronous `File.AppendAllText` on the UI thread.

### 1.4 P1 — Core host resolves and starts many heavy singletons eagerly
`App.xaml.cs:60-88`, `StartGrpcServer` L193-209

Every singleton resolved for gRPC bindings plus startup services loads settings/hosts/disk state. `WallpaperPreviewService` environment and WebView2 browser process stay resident after prewarm. Consider lazy initialization where safe and shutdown disposal of preview environment/timers.

---

## 2. Wallpapers: Library, Engine, Live Window, Preview, GIF

### 2.1 P0 — `WallpaperLibrary.Scan()` is the central hot spot
`src/WillowTools.Core/Wallpaper/WallpaperLibrary.cs:42-103, 162-182, 204-225, 271-301, 384-426, 493-503`

Problems:
- `Scan()` runs synchronously under a global lock, re-walks the directory, re-hashes every file, re-reads `.webs` metadata, constructs new lists/dictionaries, lowercases strings, and uses LINQ ordering each time.
- `Find()` (`L100-103`) calls full `Scan()` rather than a dictionary lookup.
- Web metadata is parsed twice per web wallpaper: `ReadWebUrl` (`L271-301`) and again inside scan/name (`L162-182`), plus again in UI `ToCard` (`WallpapersPage.xaml.cs:299-301`).
- New thumbnails are synchronously decoded/resized inside scan (`GetOrCreateThumbnail`, `L204-225`, `L493-503`), blocking scans on image work.
- `EnsureSeedWallpapers` enumerates and renders 6 native 1920×1080 bitmaps in the constructor (`L384-426`).
- `Scan` is triggered from multiple RPCs/boot paths: `WallpaperEngine.GetWallpapersAsync` (`L75-100`), `SetWallpaperAsync`/`DeleteWallpaperAsync` (via `Find`), `RestoreStateAsync` (loop + fallback scan, `L424-438`), `GalleryService.GetItemsAsync` (`L38-62`), `WallpaperPreviewService.Prewarm` (`L45-48`) and `QueueMissing`.

**Fix:** introduce a thread-safe incremental catalog keyed by `(path, length, lastWriteTimeUtc)`, cached parsed metadata (web URL, name, dimensions, type) and cached file hash/ID so unchanged files are never rehashed/re-read. Expose async refresh/single-flight scan (`SemaphoreSlim`/`Task` coalescing) and a fast `Find(id)`. Move thumbnail generation to a background/lazy queue with bounded concurrency and update events. Persist/catalog snapshot optionally for cold startup. Avoid re-decoding preview thumbnails on every scan.

### 2.2 P0 — `WallpaperEngine` does full scans/lookups per RPC
`src/WillowTools.Core/Services/WallpaperEngine.cs:75-100, 119, 424-438, 474`

- `GetWallpapersAsync` triggers full scan and then does `_active.Values.FirstOrDefault(...)` per wallpaper (`O(N×M)` with lock per item).
- `SetWallpaperAsync` / delete call `_library.Find` (full scan).
- `RestoreStateAsync` looks up each assignment with `Find`, and falls back to `_library.Scan()` inside the loop.
- `_previewService.QueueMissing` runs per call and re-filters/re-reads metadata.
- `CloseWallpaperAsync` restores the original wallpaper whenever `_active.Count == 0`, even if this engine never changed it.
- `SaveState`/`UpdateWallpaperSettingsAsync` copy lists/dictionaries and persist frequently.

**Fix:** use the cached catalog + active-state dictionary keyed by monitor; invalidate/refresh once per operation; batch restore lookups; guard `CloseWallpaperAsync` with a “changed” flag; debounce/coalesce state persistence.

### 2.3 P1 — Live wallpaper window constructor re-reads player page from disk
`src/WillowTools.Core/Wallpaper/LiveWallpaperWindow.cs:53, 76, 144, 607-619, 736, 794-876`

- Constructor calls `WritePlayerPage()` which reads the existing `wallpaper.html` from disk on every window construction (`L53`, `L736`).
- `AttachToDesktop` resolves `DesktopWorker` and runs `EnumWindows`/`EnumChildWindows` on each attach/reposition (`L76`, `L144`, `L794-876`).
- `BuildFrameControllerScript` injects a `setInterval` that logs FPS every 5 seconds (`L607-619`).
- `ApplySettings` serializes anonymous JSON and emits JS on every change.

**Fix:** cache the player page string/hash and only rewrite on version change; cache desktop worker/Progman/WorkerW/child HWNDs and refresh only on monitor/shell changes (handle `TaskbarCreated`/display change); remove or gate FPS logging to debug builds; batch/debounce `ApplySettings` script updates.

### 2.4 P0 — `WallpaperPreviewService` serializes previews and churns windows/WebView2
`src/WillowTools.Core/Wallpaper/WallpaperPreviewService.cs:45-83, 134, 237-261, 290`

- One `_gate` semaphore serializes all preview renders; previews wait for fixed `Task.Delay(1500)` (`L290`), 14 s clamp, 400 ms × retry backoff, up to 5 COM-busy retries (`L237-261`).
- Each preview creates a new top-level WPF `Window` + WebView2 controller/environment; browser process stays resident.
- `Prewarm()` runs full `_library.Scan()`; `QueueMissing` re-reads `.webs` for each wallpaper and spawns a separate `Task.Run`.
- `_queued`/`_failed` bookkeeping is never cleared for failed entries; no cancellation support.

**Fix:** use one hidden/shared WebView2 host (or small 1–2 worker pool) navigated sequentially instead of new top-level windows per wallpaper; wait for actual navigation/completion/network-idle events with a timeout rather than fixed 1.5 s; batch queue with cancellation and versions; clear/expire failed state; avoid killing/recreating browser environment during normal operation; consider on-demand prewarm after idle.

### 2.5 P1 — `DesktopWallpaperController` creates COM instance per call & allocates per operation
`src/WillowTools.Core/Native/DesktopWallpaperController.cs:93-106, 236`

- Every set/get call does `Activator.CreateInstance(Type.GetTypeFromCLSID(...))` for `IDesktopWallpaper`.
- `SetSolidColor` writes a temporary BMP/PNG for each solid wallpaper apply.
- `SetWallpaper` loops every monitor; `RestoreOriginal` calls `CaptureOriginal` and monitor enumeration per index.

**Fix:** cache the COM instance (respect apartment/threading; reuse or per-thread cache) and monitor ID map; keep original wallpaper metadata in memory/cache rather than recapturing each time; reuse/generated in-memory solid image or cached asset.

### 2.6 P1 — `GifPlayer` eagerly decodes all frames and duplicates load
`src/WillowTools.Core/Wallpaper/GifPlayer.cs:19-42`

Constructor decodes every GIF frame into memory with `BitmapCacheOption.OnLoad`, then loads the same file again as a full `BitmapImage` that appears unused; all frames stay resident for the lifetime of the wallpaper. Large GIFs cause spikes in memory/startup and GC pressure.

**Fix:** remove duplicate `BitmapImage`; use lazy/streaming frame decoding (`BitmapCacheOption.OnDemand`/decoder), cache frames by scale/size, cap frame count/dimensions, and decode asynchronously before playback.

### 2.7 P1 — UI wallpaper cards reload thumbnails and `.webs` metadata on every filter keystroke
`src/WillowTools.UI.WinUI/Pages/WallpapersPage.xaml.cs:221-311, 1217-1220`

This is a major UI hot spot:
- `SearchBox.TextChanged` calls `ApplyFilter()` with **no debounce**.
- `ApplyFilter()` clears `_items` and calls `ToCard()` for every match.
- `ToCard()` calls `Ui.LoadThumbnail(...)` (new `BitmapImage` from disk), fallback full image load, `Ui.ReadWebUrl(...)` (synchronous file read + JSON parse), `Ui.CreateTileBrush(...)` (new gradient brush), and `WallpaperAdjustmentState.From(...)`.
- Also builds `deletableIds` LINQ + `ToHashSet` on every filter even when not in selection mode (`L254-258`).
- GridView container recycling is effectively defeated by clearing and repopulating a new card object set with heavy templates.

**Fix:** separate immutable wallpaper models from rendered cards; cache cards by ID; cache thumbnails/bitmap sources (and web metadata) in a bounded LRU or load lazily when containers realize; debounce search (~150–200 ms); filter by toggling a view over the same cards; skip building selection sets unless selection mode is active; move `ReadWebUrl` out of filter/card creation.

### 2.8 P1 — Filtering/debouncing/brush allocations on Gallery and Widgets too
- `GalleryPage.xaml.cs:51-97, 133-155, 193-199`: search `TextChanged` filters on every keystroke; `ToCard` creates **three new `SolidColorBrush` objects per item** (`AccentBrush`, `HeaderBrush`, `CardBorderBrush`) on every filter; `ParseColor` per item each time.
- `WidgetsPage.xaml.cs:149-185, 256-285`: search rebuilds all `WidgetCardItem`s per keystroke; `DescriptionFor` recomputed in predicate and `ToCard`; `ToLowerInvariant()` called repeatedly per card.
- `WidgetsPage.xaml:108-242` uses plain `ItemsControl` + `ItemsWrapGrid` (no container recycling/virtualization like GridView); all widget cards are realized.

**Fix:** debounce search, cache parsed colors/brushes/card objects, use `x:Bind`/compiled bindings, use `GridView`/`ListView` (or `ItemsRepeater`) with recycling for widgets, and avoid rebuilding cards when only filtering.

### 2.9 P2 — Gallery service scan/install inefficiencies
`src/WillowTools.Core/Services/GalleryService.cs:38-62, 121-126, 207-227, 247-256`

`GetItemsAsync` runs `_library.Scan()` (full sync scan) plus `GetWidgetsAsync()` every load; `InstallWallpaperAsync` constructs new `JsonSerializerOptions` per install and does not invalidate/update library cache; `InstallWidgetAsync` writes to `GalleryCache` without cleanup; `Sanitize` repeatedly calls `string.Replace` over invalid chars (`O(n×k)` allocations). **Fix:** cached catalog + explicit version invalidation on install, static options, single-pass sanitization with `StringBuilder`/`HashSet<char>`/char array, cleanup old gallery cache versions.

### 2.10 P1 — Hover previews do visual-tree searches and create per-hover media objects
`src/WillowTools.UI.WinUI/Pages/WallpapersPage.xaml.cs:314-445, 452-527, 544-591, 622-633, 1249-1268`
`src/WillowTools.UI.WinUI/Pages/WallpapersPage.xaml:358-538`

- `FindDescendantByName` recursively walks the card tree on every pointer enter/exit (`HoverHint`, `CardVideo`, `CardImage`, `PreviewMediaHost`, selected outline).
- Every card instantiates a `MediaPlayerElement` (`xaml L399-402`) even for static images.
- Video hover creates/disposes a new `MediaPlayer` per enter; GIF hover creates a new full-resolution `BitmapImage` per hover; web hover runs `ApplyRoundedClip` creating new composition geometry/clip on every start.
- Rapid hover transitions start/stop media with no hover-intent delay.

**Fix:** avoid creating `MediaPlayerElement` for non-video cards (`x:Load` or type-specific templates); use a single shared overlay preview host/player rather than embedding controls per card; cache named element references instead of tree walks; add ~120–180 ms hover delay before starting expensive previews; cache clip geometry for unchanged size; set `DecodePixelWidth` for GIF preview; optionally page-cache while avoiding WebView2 teardown on temporary navigation.

### 2.11 P1 — UI file import copies synchronously on the UI thread
`WallpapersPage.xaml.cs:1151-1204`

`OnBrowseFilesClick` performs `Directory.CreateDirectory`, existence checks, and `File.Copy` serially inside `async void` on the UI thread (`L1170-1196`), freezing the dashboard for large videos/collections. **Fix:** run copy work in `Task.Run`/async stream copy with progress/cancellation, then refresh once.

---

## 3. Playback

### 3.1 P0 — Always-on 1 s policy timer with sync settings fetch and expensive fullscreen probe
`src/WillowTools.Core/Services/PlaybackService.cs:32-36, 108-155, 181-258`

- Timer starts at 600 ms and fires every second even when no live wallpaper exists or no pause policy is enabled.
- Every `Evaluate()` calls `GetSettingsAsync().GetAwaiter().GetResult()` synchronously on the timer thread (`L117`).
- If `PauseOnFullscreen` is enabled, `IsFullscreenAppForeground()` performs ~8 Win32 calls (`GetForegroundWindow`, `IsWindowVisible`, `IsIconic`, `IsDesktopWindow`, `GetWindowThreadProcessId`, `GetClassName`, `GetWindowLong`, `GetWindowRect`, `Screen.FromHandle`) plus allocates a new `StringBuilder(96)` every tick (`L198`). `NativeMethods.IsDesktopWindow` allocates another `StringBuilder(64)` (`NativeMethods.cs:240-251`).
- `Screen.AllScreens` enumerated every tick; `SetState` can log per monitor transition.

**Fix:** make policy evaluation event-driven: subscribe to foreground window changes (`SetWinEventHook` `EVENT_SYSTEM_FOREGROUND`), power status changes (`SystemEvents.PowerModeChanged`/`SystemInformation.PowerStatus`), display changes, and settings changes, with a low-frequency fallback timer only while animated wallpapers exist and policy is enabled. Cache the settings snapshot (update on `SettingsChanged` instead of querying each tick); reuse static/thread-local buffers for class names; skip evaluation when there are zero active live wallpapers or no walls need pausing.

---

## 4. Taskbar

### 4.1 P0 — 1.5-second `EnumWindows`/class-name polling
`src/WillowTools.Core/Services/TaskbarManager.cs:44, 304, 355, 533-555`

Timer fires after 300 ms then every 1.5 s and calls `FindTaskbars()` → `FindWindow("Shell_TrayWnd")` + `EnumWindows` over every top-level window, allocating `new StringBuilder(64)` + `GetClassName` + `.ToString()` per window. `ApplyAppearance` calls `FindTaskbars()` again (`L355`), and each apply marshals `AccentPolicy` with `Marshal.AllocHGlobal` per taskbar (`L463`).

**Fix:** cache taskbar HWNDs, refresh on `TaskbarCreated` message / display change / explorer restart rather than polling; if keeping a safety poll, use a much longer interval and cheap `FindWindow` first; reuse one unmanaged buffer or `stackalloc`/pinned struct instead of `AllocHGlobal` per apply; avoid re-enumerating during apply.

### 4.2 P1 — `MatchDesktopColorAsync` does per-pixel managed sampling across full-width bitmap
`TaskbarManager.cs:172-210`

Allocates seeded bitmap?/reads full width and calls `GetPixel` per sampled pixel (managed O(n) interop calls). **Fix:** lock bits (`Bitmap.LockBits`) and read bytes directly, or sample a downscaled/region bitmap; cache the matched color until wallpaper/display changes.

### 4.3 P1 — Every taskbar setter persists full settings JSON
`TaskbarManager.cs` setters / `PersistSettingsAsync` / `GetStateAsync`

Each property change does settings read-modify-write + debounced/JSON store save; `GetStateAsync` allocates sorted/LINQ output; `SetVisibleAsync` does not call `PersistSettingsAsync` (consistency bug). `TaskbarPage` restore flow sends 4–5 sequential RPCs, multiplying writes/events.

**Fix:** batch taskbar updates into one operation/endpoint; keep settings snapshot in memory and save once per debounce; add single `GetStateAsync` snapshot without LINQ; make `SetVisibleAsync` persistence consistent.

### 4.4 P2 — Taskbar UI preview allocates brushes per slider tick
`src/WillowTools.UI.WinUI/Pages/TaskbarPage.xaml.cs:282-303`, `158-200`

`UpdatePreview()` runs on every slider `ValueChanged` and creates two new `SolidColorBrush` instances per change (`TaskbarPreview.Background`, `TintSwatch.Background`), plus string formatting. `OnMatchWallpaperClick` uses a fixed 450 ms `Task.Delay` after minimizing. **Fix:** create the brushes once and mutate `Color` (or update resource brushes); keep debounce for RPC; consider replacing fixed delay with a frame/composition completion wait or shorter verified delay.

---

## 5. Widgets & Desktop Overlay

### 5.1 P1 — `WidgetHostService` persists/serializes layout on every drag move
`src/WillowTools.Core/Services/WidgetHostService.cs:504-515, 783-810`

`OnWidgetMoved` → `PersistLayout()` builds full LINQ projection of all widgets, serializes JSON, schedules debounced save on every move event. Because `JsonStore.Save` serializes immediately on the caller thread (`JsonStore.cs:69-93`), drag moves pay full serialization CPU continuously. Also:
- Startup constructor performs `Directory.CreateDirectory`, `LoadPluginWidgets` (enumerates dirs, loads assemblies, `GetTypes`, `Activator`), `LoadImportedSkins` JSON parsing synchronously (`L600-682`).
- `ImportRainmeterSkinAsync` recursively enumerates/copies synchronously (`L838-848`) and `RainmeterSkin.Load` parses synchronously.
- `_widgets` dictionary is mutated from gRPC/UI callbacks without synchronization.
- `GetWidgetsAsync` copies list per call (`L105-108`); `UpdateWidgetConfigAsync` never persists config (`L305-322`); `Dispose` does not close widget windows.

**Fix:** update in-memory position only during drag; persist on drag end/window close or much longer idle debounce; serialize on background writer (see §8); move plugin assembly scanning/skin parsing off startup and off the UI/RPC thread, cache plugin metadata; use `ConcurrentDictionary` or lock; dispose windows on service dispose; persist config updates.

### 5.2 P1 — Per-widget 400 ms desktop visibility polling
`src/WillowTools.Core/Widgets/WidgetWindow.xaml.cs:88-96, 114-154`

Each non-topmost widget runs a 400 ms `DispatcherTicker` calling `KeepVisibleOnDesktop`, which performs shared/per-widget Win32 queries (`GetForegroundWindow`, `GetWindowThreadProcessId`, `IsDesktopWindow` → `new StringBuilder(64)` + `GetClassName` each tick). With N widgets this is 2.5×N Hz polling plus allocations.

**Fix:** event-driven visibility (foreground WinEvent hook / shell notifications) with a shared central ticker for all widget windows; reuse a static/thread-local buffer in `IsDesktopWindow` (`NativeMethods.cs:240-251`); skip work when window state unchanged; use a slower interval (1 s) if polling remains as fallback.

### 5.3 P1 — `SystemMetrics` allocations + unsynchronized static CPU state
`src/WillowTools.Core/Widgets/SystemMetrics.cs:11-28, 58-97`

Every 1.5 s tick constructs a new `DriveInfo` and queries disk usage; static last-CPU fields are not synchronized; allocates a new record per capture. `SystemMonitorWidgetView.xaml.cs` updates all text properties each tick without change detection. Weather/Clock/SystemMonitor/Rainmeter each inherit `TimedWidgetView` with individual `DispatcherTicker`s.

**Fix:** cache `DriveInfo` instances per drive (don’t recreate every tick), use `Interlocked`/lock for CPU state, reuse/update existing UI text only when changed, consider a shared ticker/scheduler for all timed widgets and offset phases to avoid simultaneous ticks; keep intervals as slow as display precision requires.

### 5.4 P2 — Rainmeter skin parsing/rendering
`src/WillowTools.Core/Widgets/Rainmeter/RainmeterSkin.cs`, `RainmeterWidgetView.xaml.cs`

Skin load parses full INI/dictionary synchronously during import/startup; view updates derived from skin timers. **Fix:** parse once and cache compiled model; move import parsing/copy to background; reuse parsed skin for re-open.

---

## 6. gRPC Server, Proto Mapping & Client

### 6.1 P0 — Event stream subscriptions leak on client disconnect; concurrent unawaited writes
`src/WillowTools.Core/GrpcServices/DesktopServiceImpl.cs:63-103`, `DisplayServiceImpl.cs:52-94`, `TaskbarServiceImpl.cs:76-112`, `WidgetServiceImpl.cs:76-127`

These subscribe handlers to service events and await a `TaskCompletionSource` that is never completed when the request is cancelled/client disconnects. The handler remains attached forever, every future event attempts `_ = responseStream.WriteAsync(evt)` unawaited on a dead stream, and each reconnect leaks another handler/closure/stream. Concurrent writes to the same `IServerStreamWriter` can also race/fault.

**Fix:** link `CancellationToken`; complete/cancel TCS on disconnect; unsubscribe in `finally`; serialize writes through an async lock or `System.Threading.Channels` writer loop; await writes and unsubscribe on failure. Consider one shared event hub with per-subscriber channels instead of attaching directly to service events.

### 6.2 P0 — Blocking `.Result`/`.GetAwaiter().GetResult()` inside every gRPC service method
`DesktopServiceImpl.cs:21,39,45,53,59`; `SettingsServiceImpl.cs:21,28,34,40,47,53,59`; `TaskbarServiceImpl.cs:21,42,48,54,60,66,72`; `WidgetServiceImpl.cs:21,46-54,60,66,72,131,137`; `DisplayServiceImpl.cs:21,42`

Sync-over-async on gRPC handler threads ties up thread-pool threads under concurrent dashboard/CLI calls and creates deadlock/starvation risk. **Fix:** make service methods truly `async Task` and `await` the service interfaces/implementations; propagate cancellation tokens; remove sync wrappers from managers where needed.

### 6.3 P1 — Repeated proto/materialization overhead on hot RPCs
`DesktopServiceImpl.cs:19-35`, `WidgetServiceImpl.cs:19-42`, `SettingsServiceImpl.cs`, `WallpaperEngine.GetWallpapersAsync`, `WillowClient` wrappers

Every `GetWidgets`/`GetWallpapers`/`GetDisplays`/`GetSettings` builds new proto lists and dictionaries per call; client wrappers then `ToList()` repeated fields again (extra copies). `SettingsService.GetSettingsAsync` is called every Playback tick (`PlaybackService.cs:117`), allocating a new `Task` wrapper and proto mapping each second. **Fix:** cache serialized/proto DTO snapshots by catalog/settings version or build only changed fields; avoid redundant `ToList()` when read-only `IReadOnlyList`/repeated field suffices; replace polling with event subscription/push.

### 6.4 P1 — `WillowClient` polling and channel lifecycle
`src/WillowTools.Grpc.Client/WillowClient.cs:83-92` (EnsureCoreAsync polls every 400 ms up to 15 s), plus empty `Dispose`

Poll loop causes CPU/pipe churn and startup latency (25 s max in `MainWindow.ConnectAsync`). Use readiness notification (Core writes a ready marker/pipe handshake) or exponential backoff (e.g., 150 → 800 ms); reuse `CallOptions`/metadata where applicable; verify whether `NamedPipeChannel` needs explicit shutdown/disposal in `Dispose` to release gRPC resources cleanly. Also check `OperationResultExtensions` mapping: `ToOperationResult` allocations are fine but avoid duplicate mapping paths.

### 6.5 P2 — Core `ForwardToExistingInstance` creates unmanaged/disposable channel without disposal
`Core/App.xaml.cs:130-144`

Wrap `NamedPipeChannel`/client disposal if disposable; short-lived process path, minor.

---

## 7. Services: Settings, Profiles, Display, Watchdog, Tray

### 7.1 P1 — `SettingsService` shared mutable instance, per-call Task allocation, export/import overhead
`src/WillowTools.Core/Services/SettingsService.cs:34-37, 79-88, 94-113`

- `GetSettingsAsync` returns the shared mutable `_settings` object wrapped in a new `Task` per call; callers can mutate shared state and `_settings` isn’t volatile.
- `ExportSettingsAsync` allocates new `JsonSerializerOptions` each call and serializes without synchronization against updates.
- `ImportSettingsAsync` parses `JsonDocument`, then calls `GetRawText()` and re-deserializes per section (double parse), with no shared options.
- Every UI toggle sends full settings update and raises `"All"` events, triggering StartupRegistration/Playback/etc. listeners.

**Fix:** immutable settings snapshot record with atomic swap (`Volatile`/lock), static cached `JsonSerializerOptions`, serialize/import under consistent snapshot, expose per-section change events/only run affected work, avoid allocating a new `Task` for cached reads (sync getter or `ValueTask`), coalesce rapid updates from the UI.

### 7.2 P1 — `ProfileService` timer wakeups, unbounded state, sequential apply
`src/WillowTools.Core/Services/ProfileService.cs:64, 386-421`, `ApplyProfileAsync`, `SaveProfileAsync`, `SaveStore`, `_lastRuns`

- 20 s timer wakes continuously even with no scheduled entries.
- `Tick` allocates `now.ToString("yyyyMMddHHmm")` and `now.ToString("HH:mm")` plus LINQ per schedule entry.
- `GetProfilesAsync` sorts on every call; `SaveProfileAsync` awaits engine/widgets/taskbar sequentially then does LINQ; `ApplyProfileAsync` closes/reopens everything one-by-one while holding `_gate`, and taskbar update fires 5 separate calls each persisting settings/raising events.
- `SaveStore` serializes full profiles synchronously on each change.
- `_lastRuns` dictionary never evicted for removed entries.

**Fix:** schedule next-due timer or skip tick entirely when `schedule.Count == 0`; key by minute bucket string only when needed / compare integers; dictionary lookups for profile names; batch apply (single taskbar settings write + direct manager calls; parallelize independent wallpaper/widget restores where safe); avoid holding `_gate` during long I/O; prune `_lastRuns`; cache sorted profile list.

### 7.3 P1 — `DisplayManager` allocates on every unchanged 2 s tick + static event leak
`src/WillowTools.Core/Services/DisplayManager.cs:14, 23, 92-123`, `GetMonitorsAsync`

Every 2 s tick constructs new `List<DisplayMonitor>` and `DisplayMonitor` records and `_monitors.ToList()` even when nothing changed. Static `SystemEvents.DisplaySettingsChanged` handler is never unsubscribed; no `Dispose`. `GetMonitorsAsync` allocates `AsReadOnly` wrapper each call.

**Fix:** compute a cheap signature (count, bounds, primary, names) first; rebuild records only when changed; use `SystemEvents.DisplaySettingsChanged` as primary trigger with slower fallback; implement `IDisposable` and unsubscribe; cache read-only list.

### 7.4 P2 — `WatchdogService` polls process handles with `GetProcessById` each 5 s
`src/WillowTools.Core/Services/WatchdogService.cs:46-73`

Iterates `_processes`, calls `Process.GetProcessById` + `HasExited` each tick; timer not stopped/disposed. **Fix:** retain `Process` objects and use `Exited` events/wait handles or check cached handles; implement `IDisposable`; reduce poll frequency.

### 7.5 P2 — Tray icon/startup registration
`src/WillowTools.Core/Shell/TrayIcon.cs`, `StartupRegistration.cs`

Minor startup work; ensure `TrayIcon` disposal releases native icon/balloon resources; registry read/write in `StartupRegistration` currently runs during startup/settings changes and could be deferred/batched. Balloon tips on every startup are user-facing noise and shell overhead; consider showing only on first run/errors.

### 7.6 P1 — `WidgetHostService` output/logic (covered in §5.1) and `GalleryService` (covered §2.9).

---

## 8. Storage (`JsonStore<T>`)

`src/WillowTools.Core/Storage/JsonStore.cs`

- **P0/P1:** `Save(value)` serializes on the caller thread before debounce (`L69-93`), so every rapid drag/slider/toggle pays full serialization even though disk writes coalesce. `Flush`/`Dispose` holds `_gate` across synchronous file I/O (`L98-111`, `L157-175`); timer callback runs on thread-pool and `TryWrite` invokes `_onSaveError` while holding lock/without containment; `Load` is synchronous on constructors.
- **Fix:** debounce *serialization and writing*: capture/version flag and serialize the latest snapshot inside a single background writer/flush, never on the hot caller; use a dedicated writer loop/channel so `Save` is an O(1) dirty marker; async `LoadAsync`/`FlushAsync` for startup/shutdown; cache last written JSON to skip identical writes; invoke error callbacks outside lock with try/catch; make options static and configure `DefaultIgnoreCondition`/source generation if models are large. JSON indented writes are larger/slower to serialize — consider compact JSON for internal state files where human readability isn’t required.

---

## 9. WinUI Dashboard (Shell, Pages, Controls, XAML)

### 9.1 P1 — No page caching; every navigation recreates UI and reloads from Core
`MainWindow.xaml.cs:203-269`, all pages’ `OnNavigatedTo`

`ContentFrame.Navigate(pageType)` creates a new page each time; `NavigationCacheMode` is default Disabled. Every visit rebuilds entire visual trees, reloads thumbnails and WebView2, and re-fetches data. `OnNavigatedTo` handlers are `async void` and pages don’t guard against overlapping loads (some use `_loading`, others like HomePage/Profiles/Taskbar partially do).

**Fix:** set `NavigationCacheMode="Required"`/`Enabled` with explicit refresh on activation, or keep pages alive in a shell cache; combine with incremental card updates and cheap Core snapshot RPCs. Guard navigation/loading with cancellation/version tokens.

### 9.2 P1 — Sequential RPCs on page entry where independent
- `HomePage.xaml.cs:66-69`: 4 sequential awaits (`GetDisplaysAsync`, `GetWallpapersAsync`, `GetWidgetsAsync`, `GetTaskbarStateAsync`).
- `WallpapersPage.xaml.cs:168-169`: `MonitorPicker.LoadAsync` then `GetWallpapersAsync`.
- `WidgetsPage.xaml.cs:123-124`: monitor picker then widgets.
- `ProfilesPage.xaml.cs:135-136`: profiles then schedule.
- `App.xaml.cs:88-89` + `ProfilesPage.xaml.cs:225-228`: refresh then re-fetch settings for theme; `App.ConnectAsync` fetches settings again after connect.
- `TaskbarPage.xaml.cs:257-264`: restore sends 4 sequential RPCs.

**Fix:** `Task.WhenAll` independent calls (displays+wallpapers+widgets+taskbar; profiles+schedule; picker+items with shared display fetch); share a settings/theme snapshot from initial connect; add a batch `RestoreTaskbar` endpoint (or local UI changes) to avoid 4 round trips/persists.

### 9.3 P1 — MainWindow health poll allocations/continuous polling
`MainWindow.xaml.cs:39-41, 108-130, 284-301`

Pings Core every 4 s forever; on every ping `SetCoreState` creates a new `SolidColorBrush`, sets ToolTip/AutomationProperties even when state/label unchanged. **Fix:** cache connected/disconnected/connecting brushes as resources; skip UI updates when state unchanged; consider health subscription/push stream or exponential backoff when connected (e.g., 8–15 s) and faster retry only when offline.

### 9.4 P1 — Sidebar/layout `SizeChanged` handlers run work on every resize frame
`HomePage.xaml.cs:23-54`, `WidgetsPage.xaml.cs:187-221`, `GalleryPage.xaml.cs:99-116`, `TaskbarPage.xaml.cs:38-58`, `SettingsPage.xaml.cs:28-41`, `ProfilesPage.xaml.cs:30-112`, `WallpapersPage.xaml.cs:690-740`, `GuidePage.xaml.cs:13-61`

Every `SizeChanged` resets GridLengths, attached Grid.Row/Column, Thickness, Visibility, widths, and (WallpapersPage) runs `UpdateCardMetrics` twice (page SizeChanged + grid SizeChanged) plus `UpdateSettingsLayout`. Setting identical values/layout properties repeatedly causes unnecessary measure/arrange passes during live resize. `ProfilesPage.UpdateResponsiveLayout` rewrites all attached properties even if narrow state didn’t change; `Days` array allocated per click; `HomePage` rebuilds monitor list visuals and `Ui.LoadThumbnail` 1280px hero on each load.

**Fix:** cache last `narrow/compact` booleans and early-return unless a threshold crossed; coalesce card metric updates (single path, debounce via dispatcher or only when width changes); avoid `DispatcherQueue.TryEnqueue(UpdateCardMetrics)` plus synchronous SizeChanged duplication; reuse monitor row visuals or use ItemsRepeater; cap hero thumbnail decode/cache.

### 9.5 P1 — Brush property getters allocate new brushes on every binding read
`src/WillowTools.UI.WinUI/Ui.cs:804-812, 846-850, 881-888`

`SelectableCardItem.SelectionBadgeBrush`/`SelectionGlyphBrush`, `WallpaperCardItem.CardBorderBrush`, `WidgetCardItem.CardBorderBrush`/`StatusBrush` each construct a new `SolidColorBrush` every getter call; selection changes notify these properties and trigger new allocations/visual tree brush updates. **Fix:** static frozen/shared `SolidColorBrush` instances or `ThemeResource` brushes; update only changed properties.

### 9.6 P1 — XAML template cost & classic bindings
`WallpapersPage.xaml:358-538` (includes always-instantiated `MediaPlayerElement` + heavy border stack), `WidgetsPage.xaml:121-241`, `GalleryPage.xaml:90-198`, `ProfilesPage.xaml:78-146, 210-261`

Templates use classic `{Binding}` reflection bindings rather than compiled `x:Bind`, and include many decorative borders/icons/tooltips per card. **Fix:** switch templates to `x:Bind` with `x:DataType`, use `x:Load` for optional overlays/media controls, simplify/factor reusable card templates, and ensure `ItemsWrapGrid`/GridView recycling works (see §2.7/§2.8).

### 9.7 P1 — `WallpapersPage` per-card preview/tree/misc details
Covered in §2.7 and §2.10; additionally:
- `SettingsPreviewImage` loads a 720px image again in `UpdateSelectedPanel` (`L789-800`) every selection/refresh; cache by path+width.
- `QueueSelectionOutline` uses double nested `DispatcherQueue.TryEnqueue(Low, ...)` and visual-tree search (`L1007-1033`), adding latency/layout churn.
- `ApplyRoundedClip` creates new composition clip/geometry on every web preview start (`L622-633`).

### 9.8 P2 — `RefreshButton` animation cost can dominate data load
`Controls/RefreshButton.xaml.cs:21-25, 55-125, 189-244, 246-280`

For N realized cards, it creates two `DoubleAnimation`s + a `Storyboard` per card and staggers 55 ms each; total completion time scales linearly with card count (e.g., 40 cards ≈ 3.9 s) even if reload is fast. It also loops all item indices to collect containers and attaches per-card transforms; fallback `Task.Delay(duration+250)` timers linger after completion. **Fix:** cap stagger count/duration (e.g., first 12–16 cards or total ≤ 600 ms), reuse single storyboard, cancel timers/CTS on completion, iterate realized panel children instead of all indices, skip/shorten animations when system “reduce motion” is enabled or list is large.

### 9.9 P2 — Misc UI allocations
- `GalleryPage.ToCard` / `Ui.ParseColor` per filter (see §2.8).
- `Ui.LoadThumbnail` has no cache and returns new `BitmapImage` per call (`Ui.cs:122-143`); add bounded cache keyed by path+mtime+decodeWidth and use async/lazy loading.
- `Ui.SelectionController`/`FitCardColumns`: repeated `FitCardColumns` sets `ItemWidth` every SizeChanged even when computed width is same; compare before assigning.
- `Ui.Debouncer` creates one `DispatcherQueueTimer` per page; fine; ensure `Stop` and callback clearing prevents retaining page after unload (currently `_callback` remains referencing page after firing/stop — set `_callback = null` after invoke/stop to avoid retention when pages cached).
- `MonitorPicker.LoadAsync`: repopulates `ItemsSource` on every load even if display list unchanged; diff/replace only if changed.
- `TaskbarPage.UpdatePreview` brush allocations covered §4.4.

---

## 10. Shared Common / AppPaths

### 10.1 P1 — `FindProjectExecutable` walks parent dirs and recursively enumerates/sorts all bin files per call
`src/WillowTools.Common/AppPaths.cs:23-73`

Every call can traverse up to 8 parent directories; inside each `src/<assembly>/bin` it runs `Directory.EnumerateFiles(projectBin, fileName, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()`, enumerating/sorting all build outputs (Debug/Release/obj/ref etc.) synchronously. Used during startup/lookup and can be repeated.

**Fix:** memoize results in a static `ConcurrentDictionary<(string,string?), string?>`; stream enumeration tracking max `LastWriteTimeUtc` without full sort; prefer direct known candidate paths (Release/Debug current RID folder) before recursive fallback; skip recursion once installed/next to exe.

---

## 11. CLI

`tools/WillowTools.Cli/Program.cs`

- **P2:** CLI creates `WillowClient` and calls `EnsureCoreAsync()` before parsing/dispatching the command (`L5-12`), so even `--help`/invalid commands start/poll/wake Core; first command can take up to 15 s (`EnsureCoreAsync` 400 ms poll). Parse/validate command first, connect lazily only for Core-backed commands, parallelize independent `status` queries (`PrintStatusAsync` does 5 sequential awaits, `L171-195`), and consider reusable/shorter pipe connect timeout for CLI.
- `schedule add` fetches then updates full schedule; acceptable small scale.

---

## 12. Build / Publish / Installer / Samples / Dev Tools

### 12.1 P2 — Publish output and build settings
`Directory.Build.props`, `tools/publish.ps1`, project csproj files

- `Directory.Build.props:7` sets `GenerateDocumentationFile=true` for every project, producing/shipping XML doc files unless overridden (CLI sets false). Set false or exclude XML docs from publish output to reduce publish/installer size and build IO.
- Release builds still emit portable PDBs (`pdbonly`); consider `DebugType=none`/embedded if not shipping PDBs.
- `publish.ps1:18-32` runs three sequential `dotnet publish` invocations, each doing restore/build; run one restore/build then `--no-restore`/`--no-build`, or publish a shared dependency graph to cut build time. Consider `PublishReadyToRun=true` (test compatibility/size) to reduce cold-start JIT latency for Core/UI/CLI.
- Project package references appear broader than needed (e.g., UI references `Microsoft.Extensions.Hosting`, DI, Configuration, Logging, Serilog, `System.Reactive`, `CommunityToolkit.Mvvm`; Core references `System.Management`, `System.Reactive`, etc.). Audit unused references to reduce deployment size/startup probing/JIT surface.
- `publish.ps1:34-57` post-processes WebView2 managed DLL because publish flattens native/managed conflict; okay functionally, but verify idempotency and consider a cleaner project copy target instead of post-hoc file replacement.
- `installer/WillowTools.iss`: `Compression=lzma2` + `SolidCompression=yes` yields best size but slower installer compression/decompression; optional `Compression=lzma2/fast` or benchmark if setup build/install time matters. `Compress-Archive -CompressionLevel Optimal` similarly costs publish time; only change if build time is a concern.

### 12.2 P2 — Sample plugin & capture scripts (dev-only, low impact)
- `samples/WillowTools.SampleWidgetPlugin/OrbitWidgetPlugin.cs`: 1 s `DispatcherTimer` updates all text/greeting/date/week progress every second and calls `DateTime.Now` repeatedly; it’s a sample, but avoid waking every widget if used for load testing; consolidate to single tick/change detection.
- `tools/capture-*.ps1`: each invocation compiles inline C# via `Add-Type` (startup cost) and uses fixed sleeps; dev-only tooling, not in product runtime.

---

## 13. Cross-Cutting Quick Wins (Low Risk / High Return)

1. **Add a bounded thumbnail/metadata cache** used by both Core scans and UI cards; stop reparsing `.webs` and re-decoding images on filter changes.
2. **Debounce UI search boxes** (Wallpapers, Widgets, Gallery) and **avoid recreating card objects** when only filtering; reuse `ObservableCollection` items.
3. **Replace sync-over-async** (`GetAwaiter().GetResult`, `.Result`) everywhere on RPC/timer/startup paths with `async/await` or in-memory snapshots.
4. **Reuse static/thread-local buffers** for `StringBuilder` in `NativeMethods.IsDesktopWindow`, `PlaybackService.IsFullscreenAppForeground`, and `TaskbarManager.FindTaskbars`.
5. **Cache brushes/colors** in `Ui` card models and `TaskbarPage.UpdatePreview`; skip UI updates when state unchanged (status dot, text values).
6. **Fix gRPC event-stream cancellation/unsubscription + serialized writes** before any further RPC work.
7. **Event-drive pollers** (Playback, Taskbar, Widget visibility, Display, Profile schedule) where feasible, and lower frequencies when idle.
8. **Batch persistence**: settings/taskbar/widget layout/profile store should mark dirty and serialize/write once on a background worker; avoid full JSON on drag/slider/RPC loops.
9. **Measure before/after**: there is currently no test/benchmark project. Add lightweight Stopwatch/log timing around Core startup steps, first `GetWallpapers`, scan duration/item count, preview latency, and UI page load/filter timing; optionally ETW/PerfView traces for the Core process. This will quantify gains and prevent regressions.

---

## 14. Suggested Implementation Waves

### Wave 1 (critical stability/perf)
- Fix gRPC event-stream leaks + unawaited writes + blocking `.Result` in gRPC.
- Introduce incremental cached `WallpaperLibrary` catalog with async coalesced refresh + lazy thumbnails; update `WallpaperEngine`, `GalleryService`, `WallpaperPreviewService` to use it.
- Fix UI wallpaper filter/card rebuild & disk reload per keystroke; add thumbnail/metadata caching.
- Remove sync-over-async from `PlaybackService`, constructors, startup, shutdown; make `PlaybackService` event-driven.
- Optimize `TaskbarManager` polling/marshalling and `MatchDesktopColorAsync`.

### Wave 2 (steady-state & UI smoothness)
- Rework `WallpaperPreviewService` to shared WebView2 host + event-based wait/cancellation.
- `WidgetHostService` drag persistence/startup loading; `JsonStore` background writer.
- `DesktopWallpaperController` COM caching, `GifPlayer` lazy decode, `SystemMetrics`/timers/shared ticker, `WidgetWindow` polling.
- WinUI page caching, parallel page RPCs, `x:Bind`/`x:Load` templates, layout threshold caching, `RefreshButton` cap, `MainWindow` health timer brush caching.
- `SettingsService`/`ProfileService`/`DisplayManager`/`WatchdogService` cleanups.

### Wave 3 (polish/tooling)
- `AppPaths` memoization, CLI lazy connect, logging level/sinks, publish/project trimming, docs/pdb output, optional installer compression tuning, sample/capture script minor cleanup.
- Add timing instrumentation and regression checks.

---

## Notes / Constraints Preserved

- The shared-API refactors (Passes 1–3) are complete and unchanged by this audit.
- No source files were modified by this audit.
- Installer build/publishing and chronological archiving of old artifacts into `artifacts\test` remain pending user manual testing and explicit approval.
