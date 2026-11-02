namespace StutterScope.Probes

open System
open System.IO
open StutterScope.Core

/// Owns all probes and the lane set; the single entry point the UI talks to.
/// Sessions persist under %LOCALAPPDATA%\StutterScope\sessions by default.
type ProbeHost(?storeDir: string) =
    let clock = Clock.Realtime
    let dir =
        match storeDir with
        | Some d when not (String.IsNullOrWhiteSpace d) -> d
        | _ -> Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StutterScope", "sessions")
    let store =
        try Some (new SessionStore(dir))
        with _ -> None
    let lanes = LaneSet()
    let detector = CrashLoopDetector()
    let verdictGate = obj ()
    let verdictCache: ResizeArray<HitchVerdict> = ResizeArray<HitchVerdict>()
    let mutable cursor: CursorProbe option = None
    let mutable counter: CounterProbe option = None
    let mutable crash: CrashLoopProbe option = None
    let mutable power: PowerProbe option = None
    let mutable hygiene: HygieneProbe option = None

    member this.Lanes = lanes
    member this.SessionDirectory = match store with Some s -> s.Directory | None -> ""

    member this.Start() : unit =
        if cursor.IsSome then invalidOp "ProbeHost already started"
        let c = CursorProbe(lanes, store)
        c.Start()
        cursor <- Some c
        let ct = CounterProbe(lanes, store)
        ct.Start()
        counter <- Some ct
        let cl = CrashLoopProbe(lanes, store, detector)
        cl.Start()
        crash <- Some cl
        let pp = PowerProbe(lanes, store)
        pp.Start()
        power <- Some pp
        let hp = HygieneProbe(lanes, store)
        hp.Start()
        hygiene <- Some hp

    member this.Stop() : unit =
        cursor |> Option.iter (fun p -> p.Stop())
        counter |> Option.iter (fun p -> p.Stop())
        crash |> Option.iter (fun p -> p.Stop())
        power |> Option.iter (fun p -> p.Stop())
        hygiene |> Option.iter (fun p -> p.Stop())
        cursor <- None
        counter <- None
        crash <- None
        power <- None
        hygiene <- None

    member this.Snapshot(rangeMs: int64) : UiSnapshot = lanes.UiSnapshot(rangeMs, clock.NowMs())

    /// Verdict for a hitch (also persisted + cached for the session verdict).
    member this.VerdictFor(hitch: Hitch) : HitchVerdict =
        let idle =
            match cursor with
            | Some c -> c.IdleBeforeMsAt(hitch.TickMs)
            | None -> 0L
        let window = lanes.Cut(hitch.TickMs - 5000L, hitch.TickMs + 5000L, idle)
        let verdict = Correlate.Attribute hitch window
        lock verdictGate (fun () -> verdictCache.Add(verdict))
        store |> Option.iter (fun s -> s.AppendHitchVerdict(clock.NowUtc(), verdict))
        verdict

    member this.MarkStutter(label: string) : unit =
        let tick = clock.NowMs()
        lanes.Markers.Push({ TickMs = tick; Label = label })
        store |> Option.iter (fun s -> s.AppendEvent(clock.NowUtc(), ManualMarker(tick, label)))

    member this.SessionVerdict() : SessionVerdict =
        let dpc = lanes.Dpc.Snapshot()
        let cpu = lanes.Cpu.Snapshot()
        let disk = lanes.Disk.Snapshot()
        let mem = lanes.Mem.Snapshot()
        let verdicts = lock verdictGate (fun () -> verdictCache.ToArray())
        let markers = lanes.Markers.Snapshot()
        let inputs: SessionInputs =
            { EnvFindings = lanes.EnvFindings()
              UsbSuspend = lanes.UsbSuspend
              FreshInstall = lanes.FreshInstall
              UptimeDays = lanes.UptimeDays
              Hitches = lanes.Hitches.Snapshot()
              Verdicts = verdicts
              MarkerCount = markers.Length
              DpcMax = if dpc.Length = 0 then None else Some (dpc |> Array.maxBy (fun p -> p.Value)).Value
              CpuMax = if cpu.Length = 0 then None else Some (cpu |> Array.maxBy (fun p -> p.PctOfTotal)).PctOfTotal
              DiskMax = if disk.Length = 0 then None else Some (disk |> Array.maxBy (fun p -> p.Value)).Value
              MemMin = if mem.Length = 0 then None else Some (mem |> Array.minBy (fun p -> p.Value)).Value
              RecentLoops = lanes.CrashLoops.Snapshot() }
        let verdict = Verdict.Summarize (clock.NowUtc()) (clock.NowMs()) inputs
        store |> Option.iter (fun s -> s.WriteVerdict verdict)
        verdict

    member this.Dispose() : unit =
        this.Stop()
        store |> Option.iter (fun s -> s.Dispose())

    interface IDisposable with
        member this.Dispose() = this.Dispose()
