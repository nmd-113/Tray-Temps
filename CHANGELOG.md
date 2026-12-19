# Changelog

## 2.5.1.4

### Fixed

- The OSD Layout display order hint has room to wrap at higher DPI and larger text sizes.

### Maintenance

- Simplified NuGet assembly resolution for the WinForms project, preserving the existing package versions and single-EXE build.
- Made native payload validation and release packaging independent of the inherited PowerShell module search path. Release packaging can replace the distribution executable while a previous build is running.
- Added an opt-in live automatic OSD regression test and optional native OpenGL, Vulkan and OpenGL/DXGI fullscreen fixtures.
- Documented how to verify exclusive presentation with PresentMon. The live automatic OSD checks passed on TFM and native graphics targets, including explicit Vulkan fullscreen acquisition and OpenGL rendering through an exclusive DXGI swap chain.

### Verification

- The published executable passed 5,355 managed regression checks. DWM passive-update mode remained enabled across OSD handle recreation, and synthetic regular and multiplane-overlay DXGI events produced the expected FPS and 1% Low readings.
- The released executable passed manual and automatic OSD tests in TFM OpenGL and Vulkan. The final controlled comparison covered 15 PresentMon captures with 8,621 frames across OpenGL/DXGI, native Vulkan and native OpenGL, including 2,303 Legacy Flip frames in the OpenGL/DXGI fixture. The reported failure did not recur, and [issue #7](https://github.com/nmd-113/Tray-Temps/issues/7) was closed as apparently resolved.

### Known limitations

- On the tested AMD driver, TFM and native WGL used Independent Flip. The native Vulkan fixture acquired fullscreen-exclusive access through the Vulkan API and used Hardware Composed Independent Flip. Physical OSD visibility in traditional exclusive fullscreen remains unverified. See the [test results](Tests/README.md#fullscreen-verification-for-2514).

## 2.5.1.3

### Added

- An **Excluded processes** list for automatic OSD visibility in **OSD Settings → General**. It accepts exact process names with or without `.exe`, and loading a preset preserves the list.
- A **Refresh** action for hardware reports and an **Include device IDs** option for copied reports. Serial numbers and other device identifiers are omitted from copies by default.

### Changed

- Reorganized CPU, GPU, memory, storage, motherboard and BIOS reports. Updated memory units, GPU adapter and active display reporting, and storage SMART and live sensor matching.
- Live hardware sensors poll while the Sensors page is visible. Copy All can fetch a fresh sensor snapshot on demand.
- ETW flushes run off the UI thread, and tray icons avoid unnecessary redraws when only one device's color changes.

### Fixed

- Windows Start and Search no longer trigger the game-only OSD. Saving an updated exclusion list invalidates the previous detection result.
- Performance History opens centered on the main window's display. The OSD priority hint stays aligned below the order buttons, and the hardware dialog actions fit along the bottom at its minimum size.
- Sensor polling handles individual device failures. The main telemetry timers pause during lock or suspend and resume when the session is available again.
- Improved font, graphics and tray icon cleanup. The app can fall back to a system font if an embedded font is unavailable.
- FPS capture reports the specific ETW startup error, avoids repeated attempts after access is denied, and can retry if the running trace consumer exits.

### Maintenance

- Updated the bundled System.Text.Json package and its related assemblies to 10.0.16.
- Verified live Direct3D 11 capture for FPS, 1% Low, frametime, graph updates and clean ETW shutdown with an elevated test process.

### Known limitations

- FPS telemetry requires Windows permission to control ETW sessions. Run TrayTemps as administrator if Windows denies access.
- True exclusive fullscreen can hide the desktop OSD. Use borderless mode when you need the overlay.

## 2.5.1.2

### Added

- Optional foreground game detection for OSD visibility, with support for common graphics runtimes and a fallback when Windows denies inspection.

### Changed

- Renamed the OSD Presets tab to General and moved Global hotkey there alongside presets and game detection.
- Added subtle row separators to the main Settings and Components Info panels.
- Improved automatic FPS limiter discovery for games such as DIRT 5, and made Direct3D and OpenGL adapter checks use one module enumeration.

### Fixed

- Preserved the main window layout and saved size when moving between displays with different DPI or restoring from the tray after switching displays.
- Recalculated OSD position and background size when the active display or its working area changes.
- Paused hidden OSD graph updates and reused the FPS capture session across game focus changes. Performance History continues collecting when enabled.
- Added one automatic retry for a completed limiter renderer initialization failure while the same game is eligible.

### Known limitations

- True exclusive fullscreen can hide the desktop OSD. Use borderless mode when you need the overlay.
- Limiter attachment reports the requested cap. Actual frame pacing depends on the game, renderer and driver.

## 2.5.1.1

### Added

- History graph hover tooltips with nearest recorded values, units, time relative to the latest edge and distinct peaks. Missing-data and source-change gaps remain unavailable.

### Changed

- Horizontal dashboard's Current time label uses the clock icon without a trailing colon.
- Refreshed Spectrum stack with a 160 × 30 graph, separate 1% Low/frametime grouping, and updated clock, memory and group spacing.
- OSD frametime graphs use a thin trace over a transparent background with subtle top and bottom guide lines, visible even without game samples. Graph and text are vertically centered in shared dashboard rows.
- Graph size supports widths of 20–800 and heights of 8–400 logical pixels, with compact 80 × 20 defaults. Existing saved dimensions are preserved.
- FPS, average FPS, 1% Low and frametime use three-digit slots with `---` / `---.-- ms` placeholders. Each slot expands for larger formatted readings and stays expanded until data becomes unavailable or capture changes, avoiding jumps around 1000. Unavailable sensor readings retain compact `N/A` text.

### Fixed

- Live history refresh resetting the highlighted Show last option while its dropdown is open. Recording and graph updates continue during range selection.

### Maintenance

- Updated app version metadata, README and portable release packaging to 2.5.1.1.

## 2.5.1.0

### Added

- Four built-in OSD presets: Classic stack, Horizontal dashboard, Minimal transparent and Spectrum stack, plus custom JSON preset loading/saving. Spectrum stack uses a 250 × 30 frametime graph and a 0.25-second FPS refresh interval.
- Independent OSD metrics for 1% Low, average FPS, frametime and a frametime graph, sharing the existing capture session and working with the FPS limiter off.
- Layout **Graph size** controls for width (80–800) and height (20–400 logical pixels), defaulting to 160 × 42, with live preview, DPI scaling and preset support.
- A resizable performance history window with up to 30 minutes of graphs. Optional recording continues with the window closed and OSD disabled; samples remain in memory only.
- Editable metric labels, named groups, and individual fonts and label/value colors.
- A customizable FPS limiter toggle shortcut, defaulting to Ctrl+Shift+F11.

### Changed

- Fresh OSD settings use CPU/GPU temperatures, white 10 pt labels and values, and OSD disabled. Built-in presets are loaded explicitly.
- All grouped text metrics, including FPS and 1% Low, use the same separator, group-gap percentage and per-metric label/value spacing rules. Group names supply captions; legacy settings migrate to the common controls.
- `N/A` readings use compact text widths. Availability changes can resize the OSD; numeric readings return to stable reserved slots.
- Current time appears last in the Metrics and Appearance lists while saved Layout display order is preserved.
- Automatic limiter detection recognizes more custom-folder games through game SDK and graphics modules, with inspection kept in the background.

### Fixed

- Frametime graph gaps during long frames and visibly slow scrolling. Graph presentation now runs independently of numeric FPS refresh, reuses unchanged text/background rendering, and retains stale-data and source-reset boundaries. Concurrent primary/fallback capture reads no longer produce false unavailable samples.
- Preset import, validation, preview and Save/Cancel behavior, including preservation of the current OSD enable state and shortcut.
- RAM/VRAM alignment, zero row spacing, hidden-metric group order, oversized OSD layout fitting and empty-settings defaults.
- OSD frame-metric refresh timing while history records, history range synchronization after reset, and unnecessary RAM polling when neither OSD nor history needs it.
- History window sizing, colors, text layout and range-selector alignment after font initialization or theme changes.
- Invisible zero-value history traces and isolated samples at plot edges. History scrolling now adapts to the displayed range, reuses sample snapshots between data updates, and skips unchanged paused/hidden views while retaining genuine missing-data and source-change gaps.
- Unnecessary horizontal scrolling in FPS profiles, hardware-dialog subtitle clipping and missing hardware/save-button glyphs.
- Live-sensor refresh clearing text selections or replacing unchanged text. Hidden/minimized hardware windows now skip live queries.
- Malformed update-response entries causing unhandled exceptions.
- Uninstall stopping when Windows denies deletion of a running executable. Cleanup validates settings paths before removal, retries locked files, removes generated runtime configuration, and reports deferred failures with an error log. Custom presets and unrelated files are preserved.
- Safer atomic settings saves and recovery from incomplete writes.

### Maintenance

- Removed obsolete audit/handover documents, old generated review folders, the unused Visual Studio settings scaffold and a duplicate icon.
- Refreshed build/test documentation and the portable EXE, versioned ZIP and SHA-256 checksums for 2.5.1.0.

## 2.4.0.0

### Added

- Optional FPS limiter in Settings, independent of the OSD FPS counter.
- Default and per-executable caps, process exclusions, and an optional Ctrl+Shift+F12 toggle.
- Limiter configuration and third-party notices dialogs with light/dark themes.
- Complete Visual Studio solution builds, including both native architectures, the managed controller, application and test projects.
- Automatic native payload staging, verification, release ZIP and SHA-256 checksums; no separate packaging command is needed after a Release build.
- Pinned Vulkan C headers bundled with their licenses, removing the separate Vulkan SDK prerequisite.

### Fixed

- Limiter shutdown and restart coordination, including cancellation and pending attachment.
- Unsupported 32-bit and elevated Vulkan candidates preserve an existing supported target.
- Window-size drift when moving between monitors with different DPI.
- Exclusions now preserve executable names containing spaces.
- Vulkan instance/device tracking is reclaimed on destruction, with clean failure and recovery when tracking capacity is exhausted.
- Full uninstall removes all limiter-cache versions and reports locked files so cleanup can be retried.

### Compatibility

- Controlled x64 Direct3D 9/11/12, OpenGL and Vulkan checks passed on the Radeon RX 7800 XT. Earlier checks also ran on a GTX 1050.
- Vulkan games must start after the limiter is enabled and run without administrator rights. TrayTemps may run elevated.
- x86 attachment and elevated Vulkan targets remain unsupported. Real-game, anti-cheat, exclusive-fullscreen, VRR and long-duration compatibility are not established by the controlled fixtures.
