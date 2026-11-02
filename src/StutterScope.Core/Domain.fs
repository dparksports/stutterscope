namespace StutterScope.Core

open System

/// Kind of a detected pointer hitch.
type HitchKind =
    | InputGap
    | Teleport

/// Classification of the situation a hitch occurred in.
type StutterClass =
    | AfterIdle
    | Random
    | UnderLoad

/// A detected pointer hitch. TickMs is the END of the hitch (monotonic ms domain).
[<Struct; CLIMutable>]
type Hitch =
    { TickMs: int64
      DurationMs: float
      Kind: HitchKind
      DisplacementPx: float }

/// One 100 ms cursor-activity bucket (Count = cursor samples observed in it).
[<Struct; CLIMutable>]
type ActivityBucket = { TickMs: int64; Count: int }

/// A point on a scalar lane.
[<Struct; CLIMutable>]
type ValuePoint = { TickMs: int64; Value: float }

/// Per-process CPU point. PctOfTotal is percent of ALL logical cores.
[<Struct; CLIMutable>]
type CpuPoint = { TickMs: int64; Process: string; PctOfTotal: float }

/// A single app crash observed in the event log.
[<Struct; CLIMutable>]
type CrashPoint = { TickMs: int64; App: string; Provider: string; Detail: string }

/// A detected crash-loop (same app crashing >= threshold times inside the window).
[<Struct; CLIMutable>]
type LoopPoint = { TickMs: int64; App: string; Count: int; SpanMs: int64 }

/// A manual marker ("it just stuttered").
[<Struct; CLIMutable>]
type MarkerPoint = { TickMs: int64; Label: string }

/// A standing environment/hygiene finding.
[<CLIMutable>]
type EnvFinding = { Id: string; Severity: string; Text: string }

/// A crash sample as parsed from the event log (input to the loop detector).
[<Struct; CLIMutable>]
type CrashSample = { TickMs: int64; App: string }

/// Non-cursor probe events (1 Hz or rarer; safe to persist).
type ProbeEvent =
    | CpuProc of TickMs: int64 * ProcName: string * PctOfTotal: float
    | Dpc of TickMs: int64 * Pct: float
    | Intr of TickMs: int64 * Pct: float
    | DiskBusy of TickMs: int64 * Pct: float
    | MemAvail of TickMs: int64 * Mb: float
    | AppCrash of TickMs: int64 * App: string * Provider: string * Detail: string
    | CrashLoopDetected of TickMs: int64 * App: string * Count: int * SpanMs: int64
    | UsbSelectiveSuspend of TickMs: int64 * Enabled: bool
    | DefenderStatus of TickMs: int64 * AgeDays: float option
    | HygieneFinding of TickMs: int64 * Id: string * Severity: string * Text: string
    | ManualMarker of TickMs: int64 * Label: string
    | SelfOverhead of TickMs: int64 * PctOfTotal: float

module ProbeEvent =
    /// Monotonic tick of an event.
    let Tick (e: ProbeEvent) : int64 =
        match e with
        | CpuProc (t, _, _) -> t
        | Dpc (t, _) -> t
        | Intr (t, _) -> t
        | DiskBusy (t, _) -> t
        | MemAvail (t, _) -> t
        | AppCrash (t, _, _, _) -> t
        | CrashLoopDetected (t, _, _, _) -> t
        | UsbSelectiveSuspend (t, _) -> t
        | DefenderStatus (t, _) -> t
        | HygieneFinding (t, _, _, _) -> t
        | ManualMarker (t, _) -> t
        | SelfOverhead (t, _) -> t

    /// Stable lowercase kind tag used by the JSONL store and UI filters.
    let Kind (e: ProbeEvent) : string =
        match e with
        | CpuProc _ -> "cpu"
        | Dpc _ -> "dpc"
        | Intr _ -> "intr"
        | DiskBusy _ -> "disk"
        | MemAvail _ -> "mem"
        | AppCrash _ -> "crash"
        | CrashLoopDetected _ -> "loop"
        | UsbSelectiveSuspend _ -> "usb"
        | DefenderStatus _ -> "defender"
        | HygieneFinding _ -> "hygiene"
        | ManualMarker _ -> "marker"
        | SelfOverhead _ -> "overhead"

/// Attribution candidate produced by a correlation rule.
[<CLIMutable>]
type Attribution = { Cause: string; Weight: float; Evidence: string }

/// A check that passed — negative evidence is first-class in this product.
[<CLIMutable>]
type RuledOut = { Check: string; Evidence: string }

/// The verdict for a single hitch.
[<CLIMutable>]
type HitchVerdict =
    { Hitch: Hitch
      Classification: StutterClass
      Attributed: Attribution[]
      RuledOut: RuledOut[]
      Notes: string[] }

/// Window of lane data cut around a hitch (pure input to correlation).
[<CLIMutable>]
type Window =
    { T0: int64
      T1: int64
      Cpu: CpuPoint[]
      Dpc: ValuePoint[]
      Intr: ValuePoint[]
      Disk: ValuePoint[]
      Mem: ValuePoint[]
      Crashes: CrashPoint[]
      CrashLoops: LoopPoint[]
      UsbSuspend: bool option
      IdleBeforeMs: int64
      FreshInstall: bool }

/// Serialization-safe hitch DTO (DU kinds flattened to strings).
[<CLIMutable>]
type HitchDto =
    { TickMs: int64
      DurationMs: float
      Kind: string
      DisplacementPx: float
      Classification: string
      Attributed: Attribution[]
      RuledOut: RuledOut[]
      Notes: string[] }

module HitchDto =
    let KindString (k: HitchKind) : string =
        match k with
        | InputGap -> "gap"
        | Teleport -> "teleport"

    let ClassString (c: StutterClass) : string =
        match c with
        | AfterIdle -> "after-idle"
        | Random -> "random"
        | UnderLoad -> "under-load"

    let OfVerdict (v: HitchVerdict) : HitchDto =
        { TickMs = v.Hitch.TickMs
          DurationMs = v.Hitch.DurationMs
          Kind = KindString v.Hitch.Kind
          DisplacementPx = v.Hitch.DisplacementPx
          Classification = ClassString v.Classification
          Attributed = v.Attributed
          RuledOut = v.RuledOut
          Notes = v.Notes }
