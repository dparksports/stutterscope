module StutterScope.Tests.CrashLoopTests

open Xunit
open StutterScope.Core

let private crash t app = { TickMs = t; App = app }

[<Fact>]
let ``three crashes inside window trigger exactly one detection`` () =
    let d = CrashLoopDetector()
    Assert.True(d.Feed(crash 0L "ShieldsUp.exe") |> Option.isNone)
    Assert.True(d.Feed(crash 1000L "ShieldsUp.exe") |> Option.isNone)
    let detected = d.Feed(crash 2000L "ShieldsUp.exe")
    Assert.True(detected |> Option.isSome)
    Assert.Equal(3, detected.Value.Count)
    // ongoing loop does not re-emit
    Assert.True(d.Feed(crash 3000L "ShieldsUp.exe") |> Option.isNone)

[<Fact>]
let ``two crashes never trigger`` () =
    let d = CrashLoopDetector()
    Assert.True(d.Feed(crash 0L "a.exe") |> Option.isNone)
    Assert.True(d.Feed(crash 5000L "a.exe") |> Option.isNone)

[<Fact>]
let ``crashes of different apps do not aggregate`` () =
    let d = CrashLoopDetector()
    Assert.True(d.Feed(crash 0L "a.exe") |> Option.isNone)
    Assert.True(d.Feed(crash 1000L "b.exe") |> Option.isNone)
    Assert.True(d.Feed(crash 2000L "c.exe") |> Option.isNone)

[<Fact>]
let ``detector re-arms after the app goes quiet past the window`` () =
    let d = CrashLoopDetector()
    for t in [ 0L; 2000L; 4000L ] do
        d.Feed(crash t "x.exe") |> ignore
    let far = 400000L
    Assert.True(d.Feed(crash far "x.exe") |> Option.isNone)
    Assert.True(d.Feed(crash (far + 1000L) "x.exe") |> Option.isNone)
    let again = d.Feed(crash (far + 2000L) "x.exe")
    Assert.True(again |> Option.isSome)

[<Fact>]
let ``crashes older than the window expire`` () =
    let d = CrashLoopDetector()
    Assert.True(d.Feed(crash 0L "a.exe") |> Option.isNone)
    Assert.True(d.Feed(crash 1000L "a.exe") |> Option.isNone)
    // far beyond the 120 s window: earlier crashes must have expired
    let far = 1000000L
    Assert.True(d.Feed(crash far "a.exe") |> Option.isNone)
    Assert.True(d.Feed(crash (far + 1000L) "a.exe") |> Option.isNone)
    let detected = d.Feed(crash (far + 2000L) "a.exe")
    Assert.True(detected |> Option.isSome)
    // only the 3 recent crashes count, not the expired ones
    Assert.Equal(3, detected.Value.Count)

[<Fact>]
let ``ascending feeds (sorted backfill) aggregate within the window only`` () =
    // the detector's contract: feed oldest-first (the probe sorts backfill samples)
    let d = CrashLoopDetector()
    Assert.True(d.Feed(crash 19501000L "BridgeSelfTest.exe") |> Option.isNone)
    Assert.True(d.Feed(crash 19502000L "BridgeSelfTest.exe") |> Option.isNone)
    let detected = d.Feed(crash 19503000L "BridgeSelfTest.exe")
    Assert.True(detected |> Option.isSome)
    Assert.Equal(3, detected.Value.Count)
    Assert.Equal(2000L, detected.Value.SpanMs)
    // an ancient crash in the same window-expired history must not leak in
    let d2 = CrashLoopDetector()
    Assert.True(d2.Feed(crash 0L "x.exe") |> Option.isNone)
    Assert.True(d2.Feed(crash 4000000L "x.exe") |> Option.isNone)
    Assert.True(d2.Feed(crash 4001000L "x.exe") |> Option.isNone)
    let detected2 = d2.Feed(crash 4002000L "x.exe")
    Assert.True(detected2 |> Option.isSome)
    Assert.Equal(2000L, detected2.Value.SpanMs)
