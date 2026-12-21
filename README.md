# StutterScope

**Pointer stutter diagnostics for Windows** — a native WinUI 3 app that runs the
mouse-stutter investigation continuously instead of ad-hoc, correlates every
signal, and generates an evidence-backed verdict automatically.

Born from a manual investigation on 2026-11-01 that diagnosed pointer stutter
with four PowerShell scripts and human correlation (the surviving PnP diag
script ships here as `mouse-stutter-diag/pnp-diag.ps1`). StutterScope automates
that investigation: its first-run verdict reproduced all four manual findings
from live data.

## How it works

Five read-only probes publish timestamped samples into lock-guarded lane rings;
a pure F# correlation engine cuts a ±5 s window around every detected hitch and
attributes causes with weights; a session verdict aggregates standing suspects
plus **ruled-out checks (negative evidence is first-class)**.

| Probe | What it watches | Rate |
|---|---|---|
| `CursorProbe` | high-frequency cursor sampling; hitches = >30 ms gaps confirmed by motion **resume** (mouse *stops* are not hitches); self-budgeting — publishes its own CPU cost and adapts | ~1 kHz moving / 50 Hz idle |
| `CounterProbe` | PDH: DPC %, interrupt %, disk, memory; per-process CPU deltas (top 5) | 1 Hz / 0.5 Hz |
| `CrashLoopProbe` | Application log watcher (Application Error / .NET Runtime) + 48 h backfill; ≥3 same-app crashes in 120 s = loop | event-driven |
| `PowerProbe` | USB selective suspend state (the classic after-idle stutter cause) | 60 s |
| `HygieneProbe` | problem PnP devices (CfgMgr32), service states, install date / fresh-install flag, Defender signature age (WMI) | hourly |

Correlation rules (weights): crash-loop 0.9 · single app crash 0.75 ·
DPC ≥15 % 0.95 / ≥5 % 0.8 · CPU churn ≥50 % of total 0.7 · disk ≥80 % 0.6 ·
after-idle (>20 s) + selective suspend on 0.85. Fresh-install context is
attached as a note. A check is only
claimed "ruled out" when its lane actually has data.

## Projects

```
src/StutterScope.Core      F#    domain, rings, correlation, verdict, JSONL store
src/StutterScope.Probes    F#    Win32 interop + probe workers (read-only)
src/StutterScope.Bridge    C#    the ONLY F# consumer — UI-facing DTOs + HostBridge
src/StutterScope.App       C#    WinUI 3 unpackaged (timeline, verdict card, markers)
tests/StutterScope.Core.Tests  F# xUnit — behavioral, deterministic clock
```

**Why the Bridge exists:** the WinUI XAML compiler (WindowsAppSDK 2.5.1 line)
fails with `WMC9999` whenever the project graph contains F# assemblies, even
indirectly. The App therefore references only the C# Bridge.

Sessions persist as append-only JSONL under
`%LOCALAPPDATA%\StutterScope\sessions\<timestamp>\` (`events.jsonl`,
`hitches.jsonl`, `verdict.json`). Raw cursor samples are intentionally not
persisted (~30 kHz).

## Build & run

Requires the .NET SDK pinned in `global.json` (10.0.401) on Windows.

```powershell
dotnet build StutterScope.slnx -c Release
dotnet run --project src/StutterScope.App -c Release
```

If your network blocks nuget.org but the global package cache is warm
(`~/.nuget/packages`), restore with:

```powershell
dotnet restore StutterScope.slnx --ignore-failed-sources
```

The app runs **non-elevated and read-only**: it changes nothing on the system.
Suggested fixes are offered as copyable commands (e.g. the two `powercfg` lines
that disable USB selective suspend), never applied automatically.

## Tests

```powershell
dotnet test                                  # 24 behavioral tests, deterministic
$env:STUTTERSCOPE_LIVE = "1"                 # + live machine checks (real PDH,
dotnet test --filter "FullyQualifiedName~LiveSmokeTests"   # event log, cursor, PnP)
```

Live checks include: PDH collection, 48 h event-log backfill, a 3 s cursor
probe run, host start/snapshot/stop, and problem-device enumeration.

## Honest limits (MVP)

- No per-driver DPC attribution (that needs ETW kernel tracing + admin) — v2.
- No fix-apply flow; commands are copied, not executed.
- Third input lane (Raw Input `WM_INPUT`) is reserved but not wired; frame
  pacing (`DwmGetCompositionTimingInfo`) likewise.
- Hitch thresholds (30 ms gap / 200 ms resume window) are heuristics from one
  investigation, not trained models. Manual markers ("It just stuttered")
  exist precisely to calibrate them.
- Cursor-probe CPU cost is measured and shown in the header (typically <0.1 %
  of total CPU); it backs off automatically if it exceeds 0.5 %.
- Event-log crash times are mapped into the monotonic tick domain by
  wall-clock subtraction; events older than the current boot clamp to 0.

## Governance

Apache-2.0 (`LICENSE`). Third-party packages: `THIRDPARTY.md`. This project
practices what the tiny11builder review preached: license on day one,
warnings-as-errors, verify-after-mutate, and tests that assert behavior rather
than mock theater.

---

Copyright © 2026 Dan Park.
Released under the [Apache License 2.0](LICENSE).
Made with ❤️ in California.
