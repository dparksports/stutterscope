module StutterScope.Tests.LiveSmokeTests

// Live machine checks. Skipped by default: set STUTTERSCOPE_LIVE=1 to enable
// (they touch real PDH, the real event log, and the real cursor).

open System
open System.Threading
open Xunit
open StutterScope.Core
open StutterScope.Probes

let private liveEnabled () =
    Environment.GetEnvironmentVariable("STUTTERSCOPE_LIVE") = "1"

[<Fact>]
let ``pdh opens collects and publishes lane samples`` () =
    if liveEnabled () then
        let lanes = LaneSet()
        let probe = CounterProbe(lanes, None)
        probe.CollectOnce()
        Thread.Sleep(1100)
        probe.CollectOnce()
        // rate counters need two collections; the second must have produced data
        Assert.True(lanes.Dpc.Snapshot().Length >= 1)
        Assert.True(lanes.Mem.Snapshot().Length >= 1)
    else
        Assert.True(true, "live checks disabled (set STUTTERSCOPE_LIVE=1)")

[<Fact>]
let ``event log backfill parses without throwing and finds loop data when present`` () =
    if liveEnabled () then
        let lanes = LaneSet()
        let detector = CrashLoopDetector()
        let probe = CrashLoopProbe(lanes, None, detector)
        let found = probe.Backfill(48.0)
        // On this machine the ShieldsUp crash-loop of 2026-10-31 exists; on a clean
        // machine zero is valid. Either way the backfill must not throw.
        Assert.True(found >= 0)
    else
        Assert.True(true, "live checks disabled (set STUTTERSCOPE_LIVE=1)")

[<Fact>]
let ``cursor probe runs three seconds and publishes buckets`` () =
    if liveEnabled () then
        let lanes = LaneSet()
        let probe = CursorProbe(lanes, None)
        probe.Start()
        Thread.Sleep(3000)
        probe.Stop()
        // 100 ms buckets: 3 s must yield at least a handful of completed buckets
        Assert.True(lanes.Buckets.Count >= 5L)
    else
        Assert.True(true, "live checks disabled (set STUTTERSCOPE_LIVE=1)")

[<Fact>]
let ``pnp enumeration finds problem devices when present`` () =
    if liveEnabled () then
        let diag = HygieneProbe.ProblemDevicesDiag()
        let devices = HygieneProbe.ProblemDevices()
        Assert.True(devices.Length >= 1, sprintf "diag=[%s] got %d devices" diag devices.Length)
    else
        Assert.True(true, "live checks disabled (set STUTTERSCOPE_LIVE=1)")

[<Fact>]
let ``probe host starts snapshots and stops cleanly`` () =
    if liveEnabled () then
        let host = new ProbeHost(?storeDir = Some(AppContext.BaseDirectory))
        host.Start()
        Thread.Sleep(1500)
        let snap = host.Snapshot(60000L)
        let verdict = host.SessionVerdict()
        host.Stop()
        host.Dispose()
        Assert.True(snap.NowMs > 0L)
        Assert.NotNull verdict
    else
        Assert.True(true, "live checks disabled (set STUTTERSCOPE_LIVE=1)")
