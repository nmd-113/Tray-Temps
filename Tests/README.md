# Testing TrayTemps

Build `Tray-Temps.sln` in Visual Studio. The managed test harness and native lifecycle test are built automatically; interactive tests are not run by the build.

Raw logs, screenshots and recovery files are local diagnostics, not repository content. The [changelog](../CHANGELOG.md) records release changes; the sections below describe test coverage and compatibility limits.

## Focused checks

From a Developer PowerShell after a Release/x64 build:

```powershell
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --app-audit
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --audit-fixes
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --release-safety
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --game-detection
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --osd-spacing
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --performance-history
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --frametime-graph
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --history-graph
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --history-ui-audit
.\Tests\VulkanLayerLifecycleTest\x64\Release\VulkanLayerLifecycleTest.exe
```

The app-audit checks cover malformed update-response entries, native profile-list scrollbars and caption alignment with empty/populated lists through repeated resizing in both themes, hardware subtitle bounds, live-text selection and error recovery, unchanged CRLF samples, hidden/minimized polling, shutdown guards and completion after a dialog closes. They use controlled text factories and draft profiles; no real sensor queries, preferences or game attachments are involved.

With two active monitors, the OSD spacing suite also moves test windows between their working areas. On a mixed-DPI setup it checks the main window during the move, the deferred restart request, recovery bounds, and the OSD position and background surface on the first frame after each move. It sends a display-change notification to test reanchoring with unchanged metrics. Switching Windows projection modes is a separate manual check.

The frametime-graph checks reproduce slow frames and hitches spanning empty buckets, verify continuous clipped rendering and reset/stale boundaries, and compare cached frames pixel-for-pixel with uncached rendering at 96/144/192 DPI and transparent/translucent/opaque backgrounds. Compact rendering checks cover minimum/default/maximum dimensions, subtle top/bottom guides with a transparent interior even without samples in both light and dark backgrounds, thin flat traces, large peaks, and horizontal/vertical alignment at 96/120/144/192 DPI. They also stress concurrent primary/fallback capture reads, check selection of the fast graph timer, independent numeric/history cadence, graph-disable cleanup and surface disposal, and report local graph-redraw timings. The live performance-history check additionally verifies graph scrolling between numeric refreshes using actual ETW capture.

The history-graph checks cover visible zero/isolated/edge samples, continuous irregular readings, preserved missing/source/pause gaps, peak-preserving pixel bins, both themes and simulated 96/144/192 DPI. Hover checks cover nearest multi-trace values, units, zero/isolated/latest samples, distinct peaks, empty/gap regions, stationary refresh and tooltip cleanup on leave, hide, resize and disposal. Range-selector checks reproduce native uncommitted highlights during recording, confirm that live/forced refresh leaves the open dropdown alone, and verify commit, cancel and deferred external synchronization. They also check adaptive presentation, bounded data refresh, snapshot reuse/expiry, immediate Clear, paused/hidden/minimized behavior and timer disposal, and report a local thirty-minute rendering benchmark.

The audit checks exercise exclusions, cache cleanup, transactional candidate rejection (refusal, timeout, hook failure and exit), retry suppression, next-target recovery, full-path module identity and deferred loader-buffer cleanup. They use a mock injector, temporary payloads and child processes; they do not inject hooks, change user preferences or register Vulkan layers.

The release-safety checks cover verified installation cleanup, preservation of unknown files and custom presets, locked-executable retries, safe write probes and atomic settings recovery, stable group ordering with hidden metrics, OSD-only RAM polling, and embedded preset captions. Uninstall regressions include a real running executable producing access denied, cleanup after exit, generated runtime configuration and numeric-PID temporary files, preserved unknown runtime files, rejected runtime links, and retained failure logs. All filesystem fixtures are temporary; installers, user preferences and real games are not changed.

The game-detection checks cover custom-folder Steam/Epic SDK games, supported rendering runtimes, ordinary graphics applications, existing engine/store recognition, exclusions, delayed renderer loading, process identity and foreground changes, and shutdown while inspection is pending.

For a live check of **OSD → General → Auto-detect games**, build the optional `VulkanGraphicsTest` and `OpenGlGraphicsTest` projects in Release/x64. The Vulkan project takes `VulkanSdkRoot` pointing to an SDK with headers and libraries. The OpenGL project only needs the Windows SDK. Both accept `--borderless`, `--exclusive`, and `--duration-ms <milliseconds>`.

```powershell
$game = Start-Process .\Tests\VulkanGraphicsTest\x64\Release\VulkanGraphicsTest.exe -ArgumentList '--exclusive','--duration-ms','90000' -PassThru
.\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --osd-game-live $game.Id vulkan-1.dll
```

For OpenGL, use `Tests\OpenGlGraphicsTest\x64\Release\OpenGlGraphicsTest.exe` and `opengl32.dll`. The optional DLL argument verifies a live runtime with no recognized game engine. Omit it for TFM or another engine-based target. Focus the renderer, follow the prompt to switch to Windows Search, Start, or the taskbar, then return to the renderer. The test checks the actual automatic OSD path, same-process exclusion and removal, manual mode, and focus loss and recovery. It uses in-memory settings and leaves the limiter off. Use `--require-pixels` when testing a mode where the desktop OSD should be visible. The test otherwise reports window visibility and desktop-capture visibility separately.

The Vulkan fixture logs successful exclusive acquisition and presentation. The OpenGL fixture requests a temporary Windows fullscreen display mode and restores the original mode when focus leaves or the fixture closes. A successful OpenGL mode request alone does not establish hardware-exclusive presentation. Use a display trace, such as PresentMon's **Hardware: Legacy Flip** or **Hardware: Legacy Copy to front buffer** mode, to distinguish that from composition or independent flip.

### OpenGL rendering with exclusive DXGI presentation

Build the optional `Tests/OpenGlDxgiTest/OpenGlDxgiTest.vcxproj` project in Release/x64 using Visual Studio 2022 and the Windows SDK. It requires a working GPU driver with `WGL_NV_DX_interop2`. OpenGL draws into an interop texture, and a D3D11/DXGI swap chain presents it using requested exclusive fullscreen on the primary display. The fixture releases fullscreen on focus loss or exit, and reacquires it on return. Press Esc to close it or let the configured duration expire.

Use the portable [PresentMon console application](https://github.com/GameTechDev/PresentMon/releases) (tested with 2.4.1 x64). Close other TrayTemps/TrayFPS instances before the test. In an **elevated Developer PowerShell**, from the repository root, set the path to your PresentMon executable and run:

```powershell
msbuild .\Tests\OpenGlDxgiTest\OpenGlDxgiTest.vcxproj /t:Build /p:Configuration=Release /p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed' }
$pm = 'C:\Tools\PresentMon-2.4.1-x64.exe'
$results = Join-Path $env:TEMP ('TrayTemps-Dxgi-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $results | Out-Null
$traceSession = 'TrayTemps-Dxgi-' + [guid]::NewGuid().ToString('N')
$rendererLog = Join-Path $results 'renderer.log'
$previous = $env:__COMPAT_LAYER
try {
    # Disable Fullscreen Optimizations for the fixture's launch only.
    $env:__COMPAT_LAYER = 'DISABLEDXMAXIMIZEDWINDOWEDMODE'
    $game = Start-Process .\Tests\OpenGlDxgiTest\x64\Release\OpenGlDxgiTest.exe -ArgumentList '--duration-ms','150000' -RedirectStandardOutput $rendererLog -PassThru
} finally {
    $env:__COMPAT_LAYER = $previous
}
try {
    # Focus the renderer if necessary. Wait for the first successful frame.
    $deadline = (Get-Date).AddSeconds(15)
    while (!$game.HasExited -and (Get-Date) -lt $deadline) {
        if (Select-String -Quiet -LiteralPath $rendererLog -Pattern 'OpenGL drawing and DXGI presentation succeeded') { break }
        Start-Sleep -Milliseconds 250
    }
    if ($game.HasExited -or !(Select-String -Quiet -LiteralPath $rendererLog -Pattern 'OpenGL drawing and DXGI presentation succeeded')) {
        throw 'Renderer did not present a fullscreen frame'
    }
    $baseline = Join-Path $results 'baseline.csv'
    & $pm --process_id $game.Id --timed 10 --terminate_after_timed --no_console_stats --session_name $traceSession --output_file $baseline
    if ($LASTEXITCODE -ne 0) { throw 'PresentMon baseline failed' }
    Import-Csv $baseline | Group-Object PresentMode | Select-Object Name,Count

    $trace = Join-Path $results 'osd.csv'
    $capture = Start-Process $pm -ArgumentList @('--process_id',$game.Id,'--timed','80','--terminate_after_timed','--no_console_stats','--session_name',$traceSession,'--output_file',"`"$trace`"") -WindowStyle Hidden -PassThru
    .\Tests\bin\Release\TrayTemps.FpsLimiterTests.exe --osd-game-live $game.Id opengl32.dll
    $testResult = $LASTEXITCODE
    $capture.WaitForExit()
    if ($capture.ExitCode -ne 0) { throw 'PresentMon OSD trace failed' }
    Import-Csv $trace | Group-Object PresentMode | Select-Object Name,Count
    if ($testResult -ne 0) { throw 'Live OSD regression failed' }
} finally {
    if (!$game.HasExited) { $game.CloseMainWindow() | Out-Null }
}
```

Keep the renderer focused during the baseline. During the OSD test, follow the focus prompts in the console. Switch back promptly and check that the renderer log confirms reacquisition. PresentMon should report **Hardware: Legacy Flip** (or **Hardware: Legacy Copy to front buffer**) for displayed frames in the exclusive phases. A successful DXGI fullscreen request alone can still be presented via Independent Flip or composition on modern Windows. The compatibility flag applies only to the fixture launch. This hybrid fixture tests OpenGL rendering with DXGI presentation, while `OpenGlGraphicsTest` continues to cover native WGL/SwapBuffers. Desktop-capture marker visibility and physical display visibility can differ in true exclusive mode; assess separately, using PresentMon for presentation mode and the live harness for the automatic OSD decision. Use `--require-pixels` when testing a mode where desktop capture should contain the overlay.

### Released executable checks for 2.5.1.4

The SHA-256-verified public executable passed 5,355 managed checks across 13 suites. A separate comparison with 2.5.1.3 confirmed that Windows accepted the DWM passive-update setting on initial OSD handle creation and after handle recreation. The overlay retained layered, click-through, non-activating and topmost window styles, and both regular and multiplane-overlay DXGI event replays produced 50 FPS and 50 FPS 1% Low for the same controlled input. Physical MPO/VRR combinations and long-duration behavior remain separate manual checks.

### Fullscreen verification for 2.5.1.4

The published 2.5.1.4 executable was tested on Windows 11 (build 26100), Ryzen 7 5800X and Radeon RX 7800 XT, with PresentMon 2.4.1 running elevated. TFM v1.0 OpenGL and Vulkan both passed manual and automatic OSD visibility checks. Requesting exclusive fullscreen and disabling Fullscreen Optimizations for the test processes resulted in Independent Flip on this driver, including at a lower fullscreen resolution.

The final controlled comparison used the released executable's OSD code with an in-memory configuration and captured 15 runs with the OSD off, manual and automatic. The foreground PID matched the renderer, automatic inspection accepted it, and the OSD marker appeared in desktop captures for both visibility modes.

| Target | PresentMon presentation mode | Frames | Manual OSD | Automatic OSD |
| --- | --- | ---: | --- | --- |
| OpenGL/DXGI | Hardware: Legacy Flip | 2,303 | Pass | Pass |
| Native Vulkan | Hardware Composed: Independent Flip | 5,163 | Pass | Pass |
| Native OpenGL (WGL) | Hardware: Independent Flip | 1,155 | Pass | Pass |

All 8,621 recorded frames used the presentation modes shown above. The Vulkan fixture successfully acquired fullscreen-exclusive access through `VK_EXT_full_screen_exclusive`; the OpenGL/DXGI fixture confirmed traditional exclusive presentation in all phases. Physical scanout visibility during Legacy Flip remains unverified. [Issue #7](https://github.com/nmd-113/Tray-Temps/issues/7) was closed after the original failure could not be reproduced on the released version. If it returns, record the executable, TrayTemps version, GPU/driver, presentation mode, OSD exclusions and whether the OSD is physically visible with manual and automatic visibility.

The optional `--game-detection-live <pid>` mode requires that game to remain in the foreground. It attaches the limiter, requests a 60 FPS default and a temporary 75 FPS profile, verifies exclusion and reattachment, then disables the cap in `finally`. It saves no preferences, changes no game files and does not activate the game window. Use this mode only for an intended live game check with other limiter instances closed. Its assertions verify hook attachment and requested cap values; they do not measure delivered frame pacing.

Build `Tests/HookFailureTest/HookFailureTest.vcxproj` for Release/x64 and run `Tests/HookFailureTest/x64/Release/HookFailureTest.exe` for simulated MinHook creation/activation failures against the production adapters. This separate test uses the installed graphics runtime for bootstrap, installs no hooks, and checks API-specific results, partial DXGI success, rollback and the D3D9 swap-chain hook.

The native test runs the production layer against a controlled next layer: instance/device recreation, shared dispatch and table-capacity failure/recovery. It requires no GPU, registration or injection.

## Integration and graphics

The `--performance-history` mode checks rolling average FPS, refresh-window frametime, peak-preserving buckets, delayed ETW delivery, stale/source resets, allocation-free numeric reads, bounded history, settings migration, optional capture lifetime, closed-window recording, OSD refresh preservation, themes, DPI margins and standalone graph layout. Graph-size coverage includes legacy and width-only defaults, independent width/height previews, Save/Cancel, preset files and loading, invalid imports, exact saved dimensions, rendered height bounds, geometry reuse, large captions, DPI scaling and narrow screens with multiple columns and zero/positive row gaps. Screenshots stay in the temporary folder. Recording preferences and real hardware are not changed.

The `--history-ui-audit` mode checks history header alignment, graph widths, minimum/large window sizes, vertical scrolling, stable metric colors, light/dark legend contrast and hover colors, window sizing, OSD field alignment and per-row gap editing. It captures all four OSD pages at minimum and larger sizes in both themes; evidence stays in the temporary folder. Graph tests also cover larger fonts at simulated 96/120/144/192 DPI.

The optional `--performance-history-live <absolute-D3D11-fixture-path>` mode checks actual ETW timing metrics with the limiter and OSD off, opening/closing the history window, continued recording, OSD graph rendering and shared-session cleanup. Keep keyboard/mouse idle while it selects the controlled fixture; no user settings or game files are changed.

Use a fixture that remains active throughout the live check. A short-lived fixture can expire during ETW/desktop warm-up; allow at least 30 seconds when preparing one for this mode.

The --metric-list mode checks three-column metric editing, group-name captions, group/member ordering, the five-column appearance grid, migration/JSON/deep-copy isolation, independent low selection, native group double-click behavior, Unicode group editing, themes, scaling, mixed-font baselines, built-in gaps, stable numeric slots and color-only repaint behavior. It saves local UI/OSD screenshots without changing user preferences.

The --osd-spacing mode checks two-digit RAM/VRAM slots and capacities above 100 GB, natural left-to-right grouped rows, editable per-row and group gaps, compact zero-spacing row glyph/outline bounds, positive spacing compatibility, compact N/A slots, numeric layout reuse, Unicode fallback and narrow/multiple-column layouts. Missing-data checks cover labeled and unlabeled frame groups, all/partial availability, legacy N/A inputs and full glyph bounds. Adaptive production frame slots are checked with dash placeholders, stable three-digit readings, four-digit expansion without threshold oscillation, missing-data resets, independent metrics, rounding at 1000, capture/source resets, and grouped/standalone layouts at 96/144/192 DPI. Numeric updates retain stable positions; availability transitions can resize the OSD. It simulates renderer DeviceDpi plus matching bitmap resolution at 96/144/192 DPI, with Segoe UI, JetBrains Mono and Consolas. Physical monitor handover remains a separate manual check. Legacy group-caption and separator fields remain JSON-loadable and are ignored for rendering.

The metric-list suite also checks the General tab, neutral fresh defaults with OSD disabled, embedded preset isolation, custom JSON round trips and overwrite, extraction from full settings files, rejection of unrelated JSON, repeated appearance refresh, preserved OSD enable state and shortcut, the existing preview/Save behavior, legacy label editing, migration ordering, active-edit preview suppression, failed overwrite cleanup, oversized input/output rejection, and minimum-size layout.

Audit regressions also cover empty OSD sections versus explicit legacy appearance, height fitting for oversized layouts, hardware updates respecting the displayed FPS interval while history records current values, immediate source/appearance changes, history reset synchronization, and optional timing collection without resetting 1% Low samples.

For the optional FPS 1% low metric, run `TrayTemps.FpsLimiterTests.exe --one-percent-low`. This checks the slowest-1% average, 100-interval warm-up, ten-second expiry, stale gaps, source/generation resets, concurrent capture/sorting, overflow handling, and reports capture/sort timings at 60/144/1000/9999 FPS. Use `--metric-list` separately for the OSD metric selection, grouping, appearance, Save/Cancel, and rendering UI checks. These timings are local microbenchmarks, not a guarantee for all games.

`TrayTemps.FpsLimiterTests.exe --one-percent-text` exhaustively measures values 0–9999 plus the unavailable `N/A` value in JetBrains Mono ExtraBold/Regular, Segoe UI, Arial and Consolas at 16/24/32/48 pt. It also verifies that fitting into constrained widths preserves every glyph of the low label and value, without substituting an ellipsis. This covers the mixed-digit bearing regression (e.g. `6007` at 32 pt exceeded the old repeated-digit slot by one pixel).

`TrayTemps.FpsLimiterTests.exe --one-percent-live <absolute-D3D11-fixture-path>` exercises the existing ETW session against a real foreground graphics fixture, verifies standalone low display with FPS hidden and the limiter disabled, refresh across separate hardware groups, and stable geometry, option OFF and OSD OFF/ON cleanup/warm-up. Keep keyboard/mouse idle while it selects the fixture. It creates local logs and an OSD screenshot without changing user settings. MPO ON/OFF, exclusive fullscreen, VRR and real-game comparisons remain manual acceptance checks; this test does not change MPO settings.

Run `Tests/bin/Release/TrayTemps.FpsLimiterTests.exe` without arguments for settings, UI, theme, hotkeys, ownership and host lifecycle checks. The harness bypasses normal hardware/PawnIO startup. Runtime checks temporarily register the per-user Vulkan layer and clean up on shutdown.

These checks also cover exact OFF cleanup after manifest deletion, stale registrations at OFF startup, ownership release and preservation of unrelated manifest names. Custom toggle shortcut checks cover old-settings defaults, serialization, normalization, registration replacement, occupied bindings, window recreation, Save/Cancel, and capturing existing FPS/OSD shortcuts without toggling either feature. The default toggle shortcut is Ctrl+Shift+F11.

Optional positional arguments add controlled graphics checks:

1. A TrayFPS `tests` directory containing built x64 Release D3D9, D3D11, D3D12 and OpenGL fixtures.
2. The absolute path to a built Vulkan graphics fixture.

These cover cap enforcement, OFF/ON, live changes, shutdown pass-through, profiles and exclusions. OpenGL uses 30/20 FPS; other fixtures use 60/90 FPS. The executable profile and exclusion tests require an interactive desktop. Close existing TrayTemps/TrayFPS instances and keep keyboard/mouse idle while foreground tests run.

`Tests/VulkanGraphicsTest`, `Tests/OpenGlGraphicsTest`, `Tests/OpenGlDxgiTest` and `Tests/ReviewTargets` contain optional fixture projects, separate from the normal solution. The Vulkan graphics fixture requires SDK headers/import libraries; the x86 fixture references the original TrayFPS D3D11 test source through `TrayFpsTestsRoot`. The x86 check verifies safe rejection, not x86 attachment support.

## Review modes

`TrayTemps.FpsLimiterTests.exe --review <mode>` provides additional diagnostics:

- `unit`, `startup`: lifecycle, settings, UI geometry and clean-folder startup combinations.
- `capture`, `ownership`: shortcut capture and exclusive engine ownership.
- `preflight`, `x86`, `vulkan`: candidate rejection, target-exit recovery and Vulkan restart behavior.
- `mixed-vulkan`, `host-vulkan-60`: elevated controller/host with normal Vulkan targets.
- `compare`, `pacing`, `steady`: controlled comparisons requiring the original baseline binaries.
- `interactive`, `cancel`, `cancel-cap`, `pending-exit`, `hardware`, `dpi`, `dpi-roundtrip`, `finish-dpi`, `host-vulkan`, `real-osd`: machine-specific or manual acceptance procedures.

Paths and prerequisites are defined in `ReviewTests.cs` and `HandoverTests.cs`; some modes require the original standalone fixtures or supplied Unity targets. They are developer diagnostics, not portable unattended CI tests. Real-process modes back up preferences, restore them on scope exit and retain recovery copies in their temporary evidence folder. Unknown modes fail explicitly.

`--review mixed-vulkan <absolute-fixture-path>` overrides the historical fixture location. It verifies caps, OFF pass-through, absence of the layer in a new Vulkan process after OFF, OFF/ON reuse, and elevated-candidate rejection. Use this mode when the harness is elevated: the ordinary Vulkan graphics mode inherits elevation, and elevated Vulkan targets are intentionally unsupported.

Release solution builds refresh `dist` automatically. Packaging can be checked by copying only the shipping EXE and test EXE to a clean folder and running the focused checks there; no sidecar DLLs should be needed.

Controlled presentation intervals establish functional behavior, not input latency or broad real-game/driver compatibility. Physical monitor handover, exclusive fullscreen, MPO/VRR combinations and protected games require separate manual acceptance checks.
