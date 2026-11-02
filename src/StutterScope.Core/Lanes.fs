namespace StutterScope.Core

open System

/// Immutable snapshot of all lanes for the UI, bounded to a time range.
[<CLIMutable>]
type UiSnapshot =
    { NowMs: int64
      RangeMs: int64
      Buckets: ActivityBucket[]
      Cpu: CpuPoint[]
      Dpc: ValuePoint[]
      Intr: ValuePoint[]
      Disk: ValuePoint[]
      Mem: ValuePoint[]
      Crashes: CrashPoint[]
      CrashLoops: LoopPoint[]
      Hitches: Hitch[]
      Markers: MarkerPoint[]
      Overhead: ValuePoint[]
      UsbSuspend: bool option
      FreshInstall: bool option
      UptimeDays: float option
      DefenderAgeDays: float option
      EnvironmentFindings: EnvFinding[] }

/// All probe lane storage + standing environment state.
/// Probes publish into lanes; the UI and correlator read from them.
/// Every member is lock-guarded; published lane rates are <= 10 Hz so this is cheap.
type LaneSet() =
    let gate = obj ()
    let mutable usbSuspend: bool option = None
    let mutable defenderAgeDays: float option = None
    let mutable freshInstall: bool option = None
    let mutable installDateUtc: DateTime option = None
    let mutable uptimeDays: float option = None
    let env: ResizeArray<EnvFinding> = ResizeArray<EnvFinding>()

    // 2 h of 100 ms buckets = 72 000 entries (~1 MB)
    member val Buckets = Ring<ActivityBucket>(72000) with get
    // 2 h at 1 Hz
    member val Cpu = Ring<CpuPoint>(7200) with get
    member val Dpc = Ring<ValuePoint>(7200) with get
    member val Intr = Ring<ValuePoint>(7200) with get
    member val Disk = Ring<ValuePoint>(7200) with get
    member val Mem = Ring<ValuePoint>(7200) with get
    member val Crashes = Ring<CrashPoint>(10000) with get
    member val CrashLoops = Ring<LoopPoint>(1000) with get
    member val Hitches = Ring<Hitch>(10000) with get
    member val Markers = Ring<MarkerPoint>(1000) with get
    member val Overhead = Ring<ValuePoint>(720) with get

    member this.SetUsbSuspend(enabled: bool) = lock gate (fun () -> usbSuspend <- Some enabled)
    member this.UsbSuspend = lock gate (fun () -> usbSuspend)
    member this.SetDefender(ageDays: float option) = lock gate (fun () -> defenderAgeDays <- ageDays)
    member this.DefenderAgeDays = lock gate (fun () -> defenderAgeDays)
    member this.SetSystem(installDate: DateTime option, uptime: float option, fresh: bool option) =
        lock gate (fun () ->
            installDateUtc <- installDate
            uptimeDays <- uptime
            freshInstall <- fresh)
    member this.UptimeDays = lock gate (fun () -> uptimeDays)
    member this.FreshInstall = lock gate (fun () -> freshInstall)

    /// Add/replace a standing finding by Id.
    member this.AddEnv(finding: EnvFinding) =
        lock gate (fun () ->
            let existing = env |> Seq.tryFindIndex (fun f -> f.Id = finding.Id)
            match existing with
            | Some i -> env.[i] <- finding
            | None -> env.Add(finding))

    member this.EnvFindings() : EnvFinding[] = lock gate (fun () -> env.ToArray())

    /// Cut a correlation window around a hitch. Reads full rings and filters —
    /// fine because hitches are rare and rings are small.
    member this.Cut(t0: int64, t1: int64, idleBeforeMs: int64) : Window =
        let inRange (tick: int64) = tick >= t0 && tick <= t1
        { T0 = t0
          T1 = t1
          Cpu = this.Cpu.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          Dpc = this.Dpc.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          Intr = this.Intr.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          Disk = this.Disk.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          Mem = this.Mem.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          Crashes = this.Crashes.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          CrashLoops = this.CrashLoops.Snapshot() |> Array.filter (fun p -> inRange p.TickMs)
          UsbSuspend = this.UsbSuspend
          IdleBeforeMs = idleBeforeMs
          FreshInstall = this.FreshInstall = Some true }

    /// Recent bounded snapshot for rendering.
    member this.UiSnapshot(rangeMs: int64, nowMs: int64) : UiSnapshot =
        let from = nowMs - rangeMs
        let lane (ring: Ring<'T>) (tickOf: 'T -> int64) = ring.SnapshotRecent(200000) |> Array.filter (fun p -> tickOf p >= from)
        { NowMs = nowMs
          RangeMs = rangeMs
          Buckets = lane this.Buckets (fun b -> b.TickMs)
          Cpu = lane this.Cpu (fun c -> c.TickMs)
          Dpc = lane this.Dpc (fun d -> d.TickMs)
          Intr = lane this.Intr (fun d -> d.TickMs)
          Disk = lane this.Disk (fun d -> d.TickMs)
          Mem = lane this.Mem (fun d -> d.TickMs)
          Crashes = lane this.Crashes (fun c -> c.TickMs)
          CrashLoops = lane this.CrashLoops (fun l -> l.TickMs)
          Hitches = lane this.Hitches (fun h -> h.TickMs)
          Markers = lane this.Markers (fun m -> m.TickMs)
          Overhead = lane this.Overhead (fun o -> o.TickMs)
          UsbSuspend = this.UsbSuspend
          FreshInstall = this.FreshInstall
          UptimeDays = this.UptimeDays
          DefenderAgeDays = this.DefenderAgeDays
          EnvironmentFindings = this.EnvFindings() }
