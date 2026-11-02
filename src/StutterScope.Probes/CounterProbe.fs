namespace StutterScope.Probes

open System
open System.Diagnostics
open System.Threading
open StutterScope.Core

/// PDH counter probe (DPC, interrupts, disk, memory) + per-process CPU deltas.
/// 1 Hz for scalar lanes, 0.5 Hz for the per-process top-5.
type CounterProbe(lanes: LaneSet, store: SessionStore option, ?clock: IClock) =
    let clock = defaultArg clock Clock.Realtime
    let cores = float Environment.ProcessorCount
    let mutable query = 0n
    let mutable dpcH = 0n
    let mutable intrH = 0n
    let mutable diskIdleH = 0n
    let mutable memH = 0n
    let mutable prevProc: Map<int, string * float> = Map.empty
    let mutable prevWall = DateTime.UtcNow
    let mutable thread: Thread = null
    let mutable cts: CancellationTokenSource = null

    member this.IsRunning = thread <> null && thread.IsAlive

    member private this.ReadDouble(handle: nativeint) : float option =
        if handle = 0n then None
        else
            let mutable v = PdhFmtCounterValue()
            let rc = Native.PdhGetFormattedCounterValue(handle, Native.PdhFmtDouble, 0n, &v)
            if rc = 0u && (v.CStatus = 0u || v.CStatus = 1u) then Some v.DoubleValue else None

    member private this.Publish(e: ProbeEvent) =
        match e with
        | CpuProc (_, _, _) -> lanes.Cpu.Push(e |> function CpuProc (t, p, v) -> { TickMs = t; Process = p; PctOfTotal = v } | _ -> Unchecked.defaultof<CpuPoint>)
        | Dpc (t, v) -> lanes.Dpc.Push({ TickMs = t; Value = v })
        | Intr (t, v) -> lanes.Intr.Push({ TickMs = t; Value = v })
        | DiskBusy (t, v) -> lanes.Disk.Push({ TickMs = t; Value = v })
        | MemAvail (t, v) -> lanes.Mem.Push({ TickMs = t; Value = v })
        | _ -> ()
        store |> Option.iter (fun s -> s.AppendEvent(clock.NowUtc(), e))

    member this.Open() : unit =
        let mutable q = 0n
        if Native.PdhOpenQuery(null, 0un, &q) = 0u then
            query <- q
            let add (path: string) : nativeint =
                let mutable h = 0n
                if Native.PdhAddEnglishCounterW(q, path, 0un, &h) = 0u then h else 0n
            dpcH <- add @"\Processor(_Total)\% DPC Time"
            intrH <- add @"\Processor(_Total)\% Interrupt Time"
            diskIdleH <- add @"\PhysicalDisk(_Total)\% Idle Time"
            memH <- add @"\Memory\Available MBytes"

    member this.Close() : unit =
        if query <> 0n then
            Native.PdhCloseQuery(query) |> ignore
            query <- 0n

    /// One 1 Hz collection pass (exposed for live tests).
    member this.CollectOnce() : unit =
        if query = 0n then this.Open()
        if Native.PdhCollectQueryData(query) = 0u then
            let t = Environment.TickCount64
            match this.ReadDouble dpcH with
            | Some v -> this.Publish(Dpc(t, v))
            | None -> ()
            match this.ReadDouble intrH with
            | Some v -> this.Publish(Intr(t, v))
            | None -> ()
            match this.ReadDouble diskIdleH with
            | Some idle -> this.Publish(DiskBusy(t, max 0.0 (100.0 - idle)))
            | None -> ()
            match this.ReadDouble memH with
            | Some v -> this.Publish(MemAvail(t, v))
            | None -> ()

    /// One per-process CPU delta pass (exposed for live tests).
    member this.CollectProcesses() : unit =
        let now = DateTime.UtcNow
        let tick = Environment.TickCount64
        let wallDelta = (now - prevWall).TotalSeconds
        let current: ResizeArray<int * string * float> = ResizeArray()
        let procs = Process.GetProcesses()
        try
            for p in procs do
                try
                    if p.Id <> 0 then
                        let cpu = p.TotalProcessorTime.TotalSeconds
                        current.Add((p.Id, p.ProcessName, cpu))
                with _ -> ()
        finally
            for p in procs do
                try p.Dispose() with _ -> ()
        let points = ResizeArray<CpuPoint>()
        let nextPrev = ResizeArray<int * string * float>()
        for (pid, name, cpu) in current do
            nextPrev.Add((pid, name, cpu))
            match Map.tryFind pid prevProc with
            | Some (_, prevCpu) when wallDelta > 0.0 ->
                let pct = (cpu - prevCpu) / wallDelta / cores * 100.0
                if pct > 0.05 then points.Add({ TickMs = tick; Process = name; PctOfTotal = pct })
            | _ -> ()
        prevProc <- Map.ofSeq (nextPrev |> Seq.map (fun (pid, name, cpu) -> (pid, (name, cpu))))
        prevWall <- now
        points
        |> Seq.sortByDescending (fun p -> p.PctOfTotal)
        |> Seq.truncate 5
        |> Seq.iter (fun pt -> this.Publish(CpuProc(pt.TickMs, pt.Process, pt.PctOfTotal)))

    member this.Start() =
        if thread <> null then invalidOp "CounterProbe already started"
        this.Open()
        cts <- new CancellationTokenSource()
        thread <- Thread((fun () -> this.Loop(cts.Token)), IsBackground = true)
        thread.Name <- "stutterscope-counters"
        thread.Priority <- ThreadPriority.BelowNormal
        thread.Start()

    member this.Stop() =
        if cts <> null then
            cts.Cancel()
            thread.Join(3000) |> ignore
            (cts :> IDisposable).Dispose()
            cts <- null
            thread <- null
        this.Close()

    member private this.Loop(token: CancellationToken) =
        let mutable iter = 0
        while not token.IsCancellationRequested do
            try
                iter <- iter + 1
                this.CollectOnce()
                if iter % 2 = 0 then this.CollectProcesses()
            with _ -> ()
            Thread.Sleep(1000)
