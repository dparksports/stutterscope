module StutterScope.Tests.LanesStoreTests

open System
open System.IO
open Xunit
open StutterScope.Core

[<Fact>]
let ``ring evicts oldest and returns recent oldest-first`` () =
    let r = Ring<int>(4)
    for i in 1..6 do r.Push(i)
    Assert.Equal(4, int r.Count)
    Assert.Equal<int>([| 3; 4; 5; 6 |], r.Snapshot())

[<Fact>]
let ``ring snapshotRecent respects max`` () =
    let r = Ring<int>(8)
    for i in 1..6 do r.Push(i)
    Assert.Equal<int>([| 5; 6 |], r.SnapshotRecent(2))

[<Fact>]
let ``lanes cut window filters by tick and carries environment state`` () =
    let lanes = LaneSet()
    lanes.SetUsbSuspend(true)
    lanes.SetSystem(Some(DateTime(2026, 10, 29)), Some 3.0, Some true)
    lanes.Dpc.Push({ TickMs = 1000L; Value = 0.3 })
    lanes.Dpc.Push({ TickMs = 9000L; Value = 0.4 })
    let w = lanes.Cut(500L, 2000L, 30000L)
    Assert.Equal(1, w.Dpc.Length)
    Assert.True(w.FreshInstall)
    Assert.Equal(30000L, w.IdleBeforeMs)

[<Fact>]
let ``env finding replaces by id instead of accumulating`` () =
    let lanes = LaneSet()
    lanes.AddEnv({ Id = "usb"; Severity = "warn"; Text = "a" })
    lanes.AddEnv({ Id = "usb"; Severity = "warn"; Text = "b" })
    let found = lanes.EnvFindings()
    Assert.Equal(1, found.Length)
    Assert.Equal("b", found.[0].Text)

[<Fact>]
let ``ui snapshot respects range`` () =
    let lanes = LaneSet()
    for i in 1..10 do
        lanes.Buckets.Push({ TickMs = int64 i * 100L; Count = i })
    let snap = lanes.UiSnapshot(300L, 1000L)
    // range = now - 300 = 700, so buckets at 700, 800, 900, 1000
    Assert.Equal(4, snap.Buckets.Length)

[<Fact>]
let ``store roundtrip and tolerant replay`` () =
    let dir =
        Path.Combine(Path.GetTempPath(), "stutterscope-tests-" + Guid.NewGuid().ToString("N"))
    try
        let store = new SessionStore(dir)
        store.AppendEvent(DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc), Dpc(1000L, 0.3))
        store.AppendEvent(DateTime(2026, 11, 1, 12, 0, 1, DateTimeKind.Utc), CpuProc(1000L, "msmpeng", 65.0))
        store.Dispose()
        let eventsFile = Path.Combine(store.Directory, "events.jsonl")
        File.AppendAllText(eventsFile, "NOT JSON\n")
        let records, skipped = SessionStore.ReplayEvents(eventsFile)
        Assert.Equal(2, records.Length)
        Assert.Equal(1, skipped)
        Assert.Equal("msmpeng", records.[1].App)
    finally
        if Directory.Exists dir then Directory.Delete(dir, true)

[<Fact>]
let ``store hitch record flattens du kinds`` () =
    let dir =
        Path.Combine(Path.GetTempPath(), "stutterscope-tests-" + Guid.NewGuid().ToString("N"))
    try
        let store = new SessionStore(dir)
        let h = { TickMs = 5000L; DurationMs = 45.0; Kind = Teleport; DisplacementPx = 88.0 }
        let verdict =
            { Hitch = h
              Classification = StutterClass.Random
              Attributed = [||]
              RuledOut = [||]
              Notes = [||] }
        store.AppendHitchVerdict(DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc), verdict)
        store.Dispose()
        let file = Path.Combine(store.Directory, "hitches.jsonl")
        let records, skipped = SessionStore.ReplayEvents(file)
        Assert.Equal(0, skipped)
        Assert.Equal(1, records.Length)
        Assert.Equal("hitch-teleport", records.[0].Kind)
    finally
        if Directory.Exists dir then Directory.Delete(dir, true)

[<Fact>]
let ``verdict summarize surfaces usb suspect and clean dpc ruled-out`` () =
    let inputs: SessionInputs =
        { EnvFindings = [| { Id = "usb"; Severity = "warn"; Text = "USB selective suspend: Enabled" } |]
          UsbSuspend = Some true
          FreshInstall = Some true
          UptimeDays = Some 3.0
          Hitches = [| { TickMs = 1000L; DurationMs = 40.0; Kind = InputGap; DisplacementPx = 5.0 } |]
          Verdicts = [||]
          MarkerCount = 0
          DpcMax = Some 0.3
          CpuMax = Some 5.0
          DiskMax = Some 2.0
          MemMin = Some 40000.0
          RecentLoops = [| { TickMs = 1000L; App = "ShieldsUp.exe"; Count = 7; SpanMs = 56000L } |] }
    let v = Verdict.Summarize (DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc)) 1000L inputs
    Assert.True(v.StandingSuspects.Length >= 2)
    Assert.True(v.StandingSuspects |> Array.exists (fun a -> a.Cause.Contains("USB selective suspend")))
    Assert.True(v.RuledOut.Length >= 2)
    Assert.Equal(1, v.HitchCount)
    Assert.Equal(1, v.EnvironmentFindings.Length)
