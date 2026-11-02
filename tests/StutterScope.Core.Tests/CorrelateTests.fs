module StutterScope.Tests.CorrelateTests

open Xunit
open StutterScope.Core

let private valuePoints (pairs: (int64 * float) list) =
    pairs |> List.map (fun (t, v) -> { TickMs = t; Value = v }) |> Array.ofList

let private emptyWindow idle usb fresh =
    { T0 = 0L
      T1 = 0L
      Cpu = [||]
      Dpc = [||]
      Intr = [||]
      Disk = [||]
      Mem = [||]
      Crashes = [||]
      CrashLoops = [||]
      UsbSuspend = usb
      IdleBeforeMs = idle
      FreshInstall = fresh }

let private hitch t = { TickMs = t; DurationMs = 40.0; Kind = InputGap; DisplacementPx = 12.0 }

[<Fact>]
let ``dpc burst of 18 percent attributes driver burst with weight 095`` () =
    let w = { emptyWindow 100L None false with Dpc = valuePoints [ (1000L, 18.0) ] }
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.True(v.Attributed |> Array.exists (fun a -> a.Cause = "Driver DPC burst" && a.Weight = 0.95))
    Assert.Equal(StutterClass.UnderLoad, v.Classification)

[<Fact>]
let ``dpc of 6 percent attributes with weight 08`` () =
    let w = { emptyWindow 100L None false with Dpc = valuePoints [ (1000L, 6.0) ] }
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.True(v.Attributed |> Array.exists (fun a -> a.Cause = "Driver DPC burst" && a.Weight = 0.8))

[<Fact>]
let ``hitch with nothing concurrent yields ruled-out-only verdict`` () =
    let w =
        { emptyWindow 1000L None false with
            Dpc = valuePoints [ (1000L, 0.3) ]
            Intr = valuePoints [ (1000L, 0.2) ]
            Mem = valuePoints [ (1000L, 40000.0) ]
            Disk = valuePoints [ (1000L, 0.5) ] }
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.Equal(0, v.Attributed.Length)
    Assert.True(v.RuledOut.Length >= 3)
    Assert.Equal(StutterClass.Random, v.Classification)

[<Fact>]
let ``cpu churn by a process attributes that process`` () =
    let w =
        { emptyWindow 500L None false with
            Cpu = [| { TickMs = 1000L; Process = "msmpeng"; PctOfTotal = 65.0 } |] }
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.True(v.Attributed |> Array.exists (fun a -> a.Cause = "CPU churn: msmpeng"))
    Assert.Equal(StutterClass.UnderLoad, v.Classification)

[<Fact>]
let ``after idle with usb suspend enabled attributes wake and classifies after-idle`` () =
    let w = emptyWindow 45000L (Some true) false
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.Equal(StutterClass.AfterIdle, v.Classification)
    Assert.True(v.Attributed |> Array.exists (fun a -> a.Cause = "USB selective suspend wake" && a.Weight = 0.85))

[<Fact>]
let ``after idle without usb suspend classifies after-idle without wake attribution`` () =
    let w = emptyWindow 45000L (Some false) false
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.Equal(StutterClass.AfterIdle, v.Classification)
    Assert.False(v.Attributed |> Array.exists (fun a -> a.Cause = "USB selective suspend wake"))

[<Fact>]
let ``severe dpc burst outranks crash loop and both are attributed`` () =
    let w =
        { emptyWindow 500L None false with
            CrashLoops = [| { TickMs = 1100L; App = "ShieldsUp.exe"; Count = 7; SpanMs = 56000L } |]
            Dpc = valuePoints [ (1000L, 18.0) ] }
    let v = Correlate.Attribute (hitch 1000L) w
    // DPC >= 15% carries weight 0.95, crash-loop 0.9 — both present, DPC first
    Assert.Equal("Driver DPC burst", v.Attributed.[0].Cause)
    Assert.Equal("Crash-looping app: ShieldsUp.exe", v.Attributed.[1].Cause)

[<Fact>]
let ``fresh install adds a context note`` () =
    let w = emptyWindow 100L None true
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.Equal(1, v.Notes.Length)

[<Fact>]
let ``empty lanes claim no lane-based ruled-out checks`` () =
    let w = emptyWindow 100L None false
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.True(v.RuledOut |> Array.exists (fun r -> r.Check = "Crash-looping apps"))
    Assert.False(v.RuledOut |> Array.exists (fun r -> r.Check = "Driver DPC latency"))
    Assert.False(v.RuledOut |> Array.exists (fun r -> r.Check = "Memory pressure"))

[<Fact>]
let ``single crash attributes but loops outrank it`` () =
    let w =
        { emptyWindow 500L None false with
            Crashes = [| { TickMs = 1050L; App = "ShieldsUp.exe"; Provider = "Application Error"; Detail = "0xc000027b" } |]
            CrashLoops = [| { TickMs = 1100L; App = "WslSelfTest.exe"; Count = 4; SpanMs = 90000L } |] }
    let v = Correlate.Attribute (hitch 1000L) w
    Assert.Equal("Crash-looping app: WslSelfTest.exe", v.Attributed.[0].Cause)
    Assert.True(v.Attributed |> Array.exists (fun a -> a.Cause = "App crash: ShieldsUp.exe"))
