namespace StutterScope.Core

open System

/// Clock abstraction: monotonic ms (Environment.TickCount64 domain) + wall clock.
/// All lane storage and correlation use monotonic ms only; wall time is for persistence/display.
type IClock =
    abstract NowMs: unit -> int64
    abstract NowUtc: unit -> DateTime

module Clock =
    /// The real machine clock.
    let Realtime: IClock =
        { new IClock with
            member _.NowMs() = Environment.TickCount64
            member _.NowUtc() = DateTime.UtcNow }

/// Deterministic clock for tests and replay.
type FakeClock(startTickMs: int64, startUtc: DateTime) =
    let mutable tick = startTickMs
    let mutable utc = startUtc

    new(startTickMs: int64) = FakeClock(startTickMs, DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc))

    interface IClock with
        member _.NowMs() = tick
        member _.NowUtc() = utc

    member _.Tick = tick
    member _.Utc = utc
    member _.Advance(ms: int64) =
        tick <- tick + ms
        utc <- utc.AddMilliseconds(float ms)
