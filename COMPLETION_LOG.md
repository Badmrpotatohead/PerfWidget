# Completion Log — PerfWidget
Append entries here after every prompt ships. See CLAUDE.md for format.
---

## PROMPT #1 — App-level performance monitor widget
**Status:** ✅ Shipped
**Date:** 2026-11-16
**Commit:** 5e4460c
**Files changed:** PerfWidget.csproj, app.manifest, Native.cs, Collector.cs, App.xaml, App.xaml.cs, MainWindow.xaml, MainWindow.xaml.cs, README.md, .gitignore, screenshot*.png
**Notes:**
- WPF (.NET 10) always-on-top widget with a tray icon. Processes are rolled up into apps by process tree. A headline names the bottleneck plus the apps responsible.
- Verified against Windows' own counters: RAM free, commit, page file and CPU all match within sampling noise.
- Verified by test: row expansion, plus a 12 s synthetic 32-thread CPU load that raised a red "CPU maxed" headline with correct blame and switched auto-sort to CPU.
- Overhead measured at ~0.15% CPU, ~120 MB RAM.
- Per-app I/O comes from process I/O counters, so it includes network and pipe traffic (true per-app disk I/O needs admin ETW). It is labelled "most I/O" in the UI.
- Swap, RAM, VRAM and low-disk alerts are implemented, but this machine had no such pressure, so they were not triggered live.
- "Start with Windows" is a right-click menu toggle (HKCU Run key). Not enabled automatically.
- Local git repo only; no remote, so no PR/merge.

## PROMPT #2 — Single-core detection, command lines, temps/throttling, history, decluttered layout
**Status:** ✅ Shipped
**Date:** 2026-11-16
**Commit:** afeb7a3
**Files changed:** Collector.cs, Native.cs, Sensors.cs (new), History.cs (new), MainWindow.xaml, MainWindow.xaml.cs, App.xaml.cs, PerfWidget.csproj, README.md, screenshot*.png
**Notes:**
- Per-thread CPU from the same NtQuerySystemInformation snapshot. Verified: one pinned thread (28% total CPU) raised "Claude is maxing one core" within ~6 s.
- Command lines read via NtQueryInformationProcess (no admin). Script-based naming verified ("server.js (node)").
- CPU clock and firmware limit via PDH (4.49 GHz vs 3.30 base observed).
- GPU temp, power, clocks and throttle reasons via NVML (verified 41°C / 27 W). NVIDIA's "Reliability" flag (0x400) is deliberately ignored.
- CPU temperature: this machine has no driver-free source (no ACPI thermal zones, no HW monitor). Reader for LibreHardwareMonitor WMI added but UNTESTED, since LHM isn't installed. Installing it needs the user's OK.
- History: 10 s JSONL lines, 7-day retention. Verified the --history digest reconstructs a synthetic CPU burst, its culprit, the minimum clock and a single-core event.
- Memory-creep alert needs 30+ min of runtime to arm; not triggered live.
- Layout redesigned after "wall of data" feedback: title + detail alerts, one line per resource, one number per app, details in tooltips. Settings "Rows" renamed to "AppRows" (default 5).
- Overhead re-measured: ~0.12% CPU, ~140 MB private RAM.

## PROMPT #3 — Live JSON feed for Orbit + Orbit Machine Health prompt
**Status:** ✅ Shipped
**Date:** 2026-11-16
**Commit:** 188ac50, 96079ef
**Files changed:** LiveFeed.cs (new), App.xaml.cs, MainWindow.xaml.cs, README.md
**Notes:**
- The widget now rewrites %APPDATA%\PerfWidget\live.json every 2 s, replacing the whole file at once. Schema v1 covers the verdict, issues, cpu, memory, gpu, disks, drives, the top 20 apps, and the exe path.
- New `--json <file>` one-shot mode. Verified on this machine: real values, refreshes every 2 s.
- The Orbit side was queued through Orbit's own queue as orbit #8543, on the Windows node, because the default node is the Mac, where the feed doesn't exist. It covers a reader module, /api/machine-health, the orbit_machine_health MCP tool and a Diagnostics "Machine" panel. It is optional and does nothing when PerfWidget is absent. As of logging it is pending Orbit's AI review and approval; not built yet.

## PROMPT #4 — macOS and Linux versions
**Status:** ⚠️ Partial (built; not yet run on a real Mac or Linux machine)
**Date:** 2026-11-16
**Commit:** 0e792cd, 7e64d13, a788888, f10d901
**Files changed:** src/PerfWidget.Core/* (new shared core + Windows/Mac/Linux samplers), src/PerfWidget.Wpf/* (moved), src/PerfWidget.App/* (new Avalonia app), .github/workflows/ci.yml, scripts/check-snapshot.ps1, scripts/make-mac-app.sh, .gitattributes, README.md
**Notes:**
- Split into a shared Core (collector, grouping, alerts, history, live feed) plus an IPlatform sampler per OS.
- Windows behaviour is unchanged. Checked by a dump, a screenshot, and the live feed after the refactor.
- The macOS and Linux samplers were written by two Opus subagents. Both build cleanly. They were checked on Windows only:
  - macOS: the self-test (argument parser, bundle-name parser, struct sizes and offsets) passes, and grouping was simulated.
  - Linux: 128 harness checks pass, against a fake /proc and /sys plus the parsers.
- The Avalonia UI was verified on Windows. It matches the WPF layout at about 0.3% CPU.
- CI (Windows/macOS/Ubuntu live sample with a CPU hog, plus packaging) is written, and its checker passes locally on Windows. It has NOT run: creating the private GitHub repo was blocked by the permission classifier, so it is waiting for the user's OK.
- macOS limits: no per-app GPU; no CPU temperature or clock on Apple Silicon; processes run by root or other users show zero CPU and RAM without root.
- Linux could not be tested locally, because virtualization is disabled in this PC's firmware so WSL won't start.
- Orbit: an amendment to the running #8543 was not delivered (agent disconnected). Queued follow-up orbit #8544 (depends on #8543) so Orbit reads the macOS and Linux feed paths and fields. It is pending review and approval.

## PROMPT #5 — GitHub repo + CI on real macOS/Linux, Mac grouping fix
**Status:** ✅ Shipped
**Date:** 2026-11-17
**Commit:** 9744389
**Files changed:** src/PerfWidget.Core/Collector.cs, src/PerfWidget.Core/Fmt.cs, scripts/check-snapshot.ps1, .github/workflows/ci.yml
**Notes:**
- Follows up #4. With the user's OK, created the private repo Badmrpotatohead/PerfWidget and pushed. The first CI run passed on windows-latest, macos-latest (Apple Silicon) and ubuntu-latest, and all four packages built.
- That real-runner run showed a macOS bug. The Python hog was folded into the runner's `hosted-compute-agent` daemon, because the Mac sampler followed launchd's "responsible process" link to a non-app. It now only follows that link to a real .app that isn't a launcher.
- CI now also checks that the hog is listed under its own name. Merged via PR #1 after CI passed on all three OSes.
- Report text now prints n/a for unknown clocks and "shared with RAM" for unified GPU memory. CI actions moved to v5 (Node 20 deprecation).
- Orbit #8543 and #8544 both shipped to Orbit's master (macOS and Linux feed paths included). They take effect at Orbit's next restart, which was not done here.
- Still not run on the user's own Mac. The .app is ad-hoc signed, not notarized, so Gatekeeper needs a right-click → Open the first time.

## PROMPT #6 — Hidden sampler so Orbit has Machine Health on every machine
**Status:** ✅ Shipped
**Date:** 2026-11-18
**Commit:** ea6acd8 (release tag sampler-v1.2.0)
**Files changed:** src/PerfWidget.Core/Headless.cs, src/PerfWidget.Core/LiveFeed.cs, src/PerfWidget.Sampler/*, src/PerfWidget.App/Program.cs, scripts/check-feed.ps1, .github/workflows/ci.yml, README.md
**Notes:**
- The user clarified that they want this view inside Orbit on every machine (Settings → Developer → System monitoring), with no separate widget to install. #8543/#8544 only read a feed that the user's own widget writes, under Diagnostics → Machine.
- New `perfwidget-sampler`: the collector with no window. `--feed --parent-pid N` keeps live.json and history current, goes idle while an open widget is writing, and exits when Orbit exits. The feed gains a `writer` field.
- Tested on Windows against the running widget: idle at 0.008% CPU while the widget was open, took over with no history gap when it closed, stepped back when it reopened, and exited when its parent died. ~0.15% CPU and 130 MB while feeding.
- CI tests the published single-file sampler on Windows, macOS and Linux, including feed mode. Release sampler-v1.2.0 was published with SHA256SUMS. The Windows asset was downloaded independently; its hash matched and it ran.
- Queued Orbit #8546 (pending review and approval): Orbit downloads the pinned, hash-checked sampler with gh, runs and supervises it, and shows the widget view on Settings → Developer.
- The repo is private, so each machine's `gh` must be signed in to an account that can read it. Testers' machines would need the repo or release made public, or the sampler bundled into Orbit's installer.

## PROMPT #7 — Bundle the sampler into Orbit
**Status:** ⚠️ Partial (queued in Orbit, not yet run)
**Date:** 2026-11-18
**Commit:** see README commit below (README only; no PerfWidget code change)
**Files changed:** README.md, COMPLETION_LOG.md
**Notes:**
- The user decided the sampler should be bundled into Orbit, so alpha testers can't hit the private-repo problem.
- Orbit #8546 had already shipped (8cee18860) with a runtime `gh release download`, which fails on testers' machines.
- Queued Orbit #8548 (queue row 13280, pending review and approval):
  - Orbit's build step fetches and hash-checks the pinned asset, and packages only the target OS's binary.
  - Installed Orbit runs the bundled copy and never calls gh.
  - Source checkouts (how Orbit runs on the PC and Mac mini) keep the gh download.
  - Release builds without the sampler fail.
- Orbit installers are built by Dispatch on the operator's own machines, which can read the private repo, so the PerfWidget repo can stay private.

## PROMPT #8 — Make the repo public
**Status:** ✅ Shipped
**Date:** 2026-11-18
**Commit:** see README commit below (repo visibility change plus README; no code change)
**Files changed:** README.md, COMPLETION_LOG.md
**Notes:**
- At the user's request, Badmrpotatohead/PerfWidget was made public.
- The pre-check found no keys, tokens or passwords in the 42 tracked files. The user was told that the commit author email becomes visible.
- No LICENSE file was added, so the code is visible but not licensed for reuse.
- Confirmed anonymous HTTP 200 for the sampler-v1.2.0 release assets.
- Orbit #8548 had already shipped, so Orbit #8551 (queue row 13283) was queued to replace `gh release download` with a plain HTTPS fetch, with the same pinned hashes. It is pending review and approval.

## PROMPT #9 — Orbit #8551 shipped: sampler over plain HTTPS
**Status:** ✅ Shipped (in Orbit)
**Date:** 2026-11-19
**Commit:** Orbit 596c80bef (pushed to code-orbit master); no PerfWidget code change
**Files changed:** COMPLETION_LOG.md
**Notes:**
- The user asked to run #8551 in a Claude Code session because Orbit's queue row was stuck on a dependency block.
- A subagent built it in an Orbit session worktree.
- Results:
  - 50/50 sampler tests pass.
  - A real Windows staging run with gh removed from PATH staged `perfwidget-sampler.exe` with the pinned SHA-256.
- Not yet done, because Orbit was off:
  - recording the completion in Orbit;
  - cancelling queue row 13288.

## PROMPT #10 — One busy core is a note, not the headline
**Status:** ✅ Shipped
**Date:** 2026-12-03
**Commit:** 2d1896c
**Files changed:** src/PerfWidget.Core/Model.cs, Collector.cs, LiveFeed.cs, CmdLine.cs; src/PerfWidget.Wpf/MainWindow.xaml.cs; src/PerfWidget.App/MainWindow.cs, Widgets.cs; README.md
**Notes:**
- Trigger: the widget headlined "Claude is maxing one core · 1 thread at 98%" with an amber CPU bar while the machine was at 10–45%. Today's history showed the warning up for nearly all of 5–10 AM at ~10% total load (the busy core was the Logi Options+ agent), so it read as "the machine is maxed".
- The single-core alert is now severity 1, a note: it is kept in `issues[]` in live.json but never sets the verdict, headline or bottleneck. Orbit's Machine Health view already accepts severities 0–3, so it shows the note quietly.
- The CPU line now names the program that owns the busy thread ("vite using 1 core"). The bar shows total load and no longer turns amber for one busy core. App rows say "1 core busy" in grey.
- Fixed in passing: script names didn't resolve `..`, so npm shims (`node_modules\.bin\..\vite\bin\vite.js`) were labelled ".bin". They now show "vite".
- Verified on Windows: Core, Wpf, App and Sampler build with 0 errors. The republished widget was restarted and watched in live.json: "All clear" at 40–60% load, with "vite is using one full core · started by Claude" as a severity-1 note. A window capture shows the headline "All clear", a green CPU bar at 51%, "Claude using 1 core" on the CPU line and a grey "1 core busy" tag.
- The macOS/Linux window (PerfWidget.App) got the same change and compiles. It was not run on a Mac or Linux machine here; the PR's CI covers those builds.
- No test project exists in this repo.

## PROMPT #11 — Machine section: CPU, memory speed, GPU, drives
**Status:** ✅ Shipped
**Date:** 2026-12-04
**Commit:** 2ba622c (merged as 6b18588, PR #4)
**Files changed:** src/PerfWidget.Core/MachineInfo.cs (new), Collector.cs, Model.cs, LiveFeed.cs, Mac/MacNative.cs, src/PerfWidget.Wpf/MainWindow.xaml(.cs), src/PerfWidget.App/MainWindow.cs, Widgets.cs, scripts/check-feed.ps1, README.md
**Notes:** Replaces the free-space footer with a MACHINE section (CPU model/cores/clock, RAM size/type/speed and modules, GPU/VRAM, per-drive used bar and free space). Specs read once at startup; live feed gains "machine". Memory type/speed are Windows-only. The Avalonia build has built-in COM off, so on Windows it uses a registry fallback (CPU name only). CI macOS jobs sat unassigned for 15 min twice (no runner); third re-run passed. Orbit's bundled sampler (v1.2.0) won't report "machine" until a new sampler-v tag release.

## PROMPT #12 — CI: one run per change, package only for releases
**Status:** ✅ Shipped
**Date:** 2026-12-04
**Commit:** 72c30d8 (PR #5)
**Files changed:** .github/workflows/ci.yml
**Notes:** All 6 PerfWidget CI failures since Dec 3 were macOS jobs GitHub never started (queued ~15 min, cancelled, 0 steps). Push now triggers only on main and sampler tags (PRs run once via pull_request); packaging runs only on sampler-v tags or manual dispatch, max-parallel 1. Ordinary runs now have a single macOS job. PR #5's own run: one run, all three platforms passed, packaging skipped.

## PROMPT #13 — NET row (internet up/down, speed, latency, slow-DNS warning) + LibreHardwareMonitor web reader
**Status:** ✅ Shipped
**Date:** 2026-12-06
**Commit:** 5797fa7 (merged as cead94c, PR #6)
**Files changed:** src/PerfWidget.Core/NetSampler.cs (new), Model.cs, Collector.cs, Fmt.cs, LiveFeed.cs, Windows/CpuTempReader.cs, src/PerfWidget.Wpf/MainWindow.xaml.cs, README.md
**Notes:** New NET line in the Windows widget: OK/SLOW/DOWN, download and upload (summed over every adapter with a gateway, because Ethernet and Wi-Fi can both be up), latency and DNS time. Offline or slow DNS raise a warning in the verdict. Found while testing: a disconnected ExpressVPN adapter at the head of the DNS list made every lookup wait about a second; clearing its DNS entry fixed it. The Avalonia (macOS/Linux) UI does not show the NET row yet; the data is in the feed and text report. LibreHardwareMonitor 0.9.6 has no WMI provider, so CpuTempReader now reads its web server first, WMI second; web reader verified live: CPU temp 85 C in the widget feed with LHM's web server on 127.0.0.1:8085. LHM runs elevated, starts at login via a scheduled task.

## PROMPT #14 — Sustained CPU heat: red temperature + temperature digest in the history log
**Status:** ✅ Shipped
**Date:** 2026-12-06
**Commit:** c4ab36a (merged as 5c90d0b, PR #7)
**Files changed:** src/PerfWidget.Core/Model.cs, Collector.cs, History.cs, src/PerfWidget.Wpf/MainWindow.xaml.cs, README.md
**Notes:** The history log already stored CPU temperature every 10 s (7 days kept), so no new log file. New: Snapshot.CpuTempHotSecs counts how long the CPU has been at 90 C or more (resets under 88 C). At 2 minutes the verdict turns red ("CPU over 90 C for N min") and the temperature on the CPU line turns red; the streak is seeded from the history log at startup (HistoryLog.HotRunSeconds), so a restart does not reset it. The history digest (menu "What happened in the last hour/24 hours", or --history) now shows average, low, and minutes over 90 C and 85 C. Verified: seed function returned 56.99 s against a 57 s streak found in the real log; a test build with 70 C / 5 s thresholds rendered the red headline and red temperature on screen; production build (90 C / 120 s) is deployed. Real log, 627 min on 2026-12-05/06: avg 80 C, low 70 C, 10.3 min over 90 C, 88 min over 85 C, longest unbroken run at or above 88 C about 1 min, so the red state has not fired on past data. The Avalonia (macOS/Linux) UI does not colour the temperature; the verdict issue still appears there.

## PROMPT #15 — Uptime next to the headline
**Status:** ✅ Shipped
**Date:** 2026-12-16
**Commit:** a987741 (PR #8)
**Files changed:** src/PerfWidget.Core/MachineInfo.cs, src/PerfWidget.Core/Fmt.cs, src/PerfWidget.Core/Mac/MacNative.cs, src/PerfWidget.Wpf/MainWindow.xaml, src/PerfWidget.Wpf/MainWindow.xaml.cs, src/PerfWidget.App/MainWindow.cs
**Notes:** Grey "up 3d 22h" label at the right of the headline line (Windows + Mac/Linux), start time in the tooltip. Boot time read once: Windows tick count (runs through sleep), Linux /proc/uptime, macOS kern.boottime. Verified on Windows against the OS boot time; CI green on all three. dist\PerfWidget.exe rebuilt and restarted. Orbit's bundled sampler copy unaffected (UI-only change).

## PROMPT #16 — Boot time + uptime in the live feed; sampler-v1.3.0 release
**Status:** ✅ Shipped
**Date:** 2026-12-16
**Commit:** 24d53a0 (PR #9), tag sampler-v1.3.0
**Files changed:** src/PerfWidget.Core/LiveFeed.cs, scripts/check-feed.ps1
**Notes:** machine.bootTimeUtc + machine.uptimeSeconds added to live.json (additive, schema v1); CI feed check asserts uptime. Released sampler-v1.3.0 for Orbit (first release since 1.2.0: includes #10-#16). GitHub cancelled the macOS package jobs twice before they ran (queue drop, not code); the third attempt published all four samplers. Orbit side: PC gauge in the right rail (code-orbit PR #124, f272c96a0) and pin bump to 1.3.0 (separate PR).

## PROMPT #17 — Widget returns to its saved spot after restarts
**Status:** ✅ Shipped
**Date:** 2026-12-20
**Commit:** 6322444 (PR #11)
**Files changed:** src/PerfWidget.Wpf/MainWindow.xaml.cs, src/PerfWidget.Wpf/WindowPlacement.cs
**Notes:** After a restart the portrait monitor could be missing or asleep when the widget started, or Windows moved the widget off it while it slept; the widget never retried its saved spot. It now re-checks every 5 s and after display changes, and logs automatic moves to %APPDATA%\PerfWidget\placement.log. Verified by pushing the window onto the main monitor: it returned within 5 s. Not yet seen across a real reboot. Windows build only; the Mac/Linux app is unchanged.
