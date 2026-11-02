namespace StutterScope.Probes

open System
open System.Diagnostics
open System.Threading
open StutterScope.Core

/// High-frequency cursor sampler + hitch detector.
/// Pacing: ~1 kHz while the cursor moves (Sleep 1), 50 Hz while idle (Sleep 20).
/// Self-budgeting: every 10 s the probe measures its own duty cycle, converts it
/// to percent of TOTAL machine CPU, publishes it, and adapts the moving sleep.
type CursorProbe(lanes: LaneSet, store: SessionStore option, ?clock: IClock) =
    let clock = defaultArg clock Clock.Realtime
    let cores = float Environment.ProcessorCount
    let stateGate = obj ()
    let moveHistory: ResizeArray<int64> = ResizeArray<int64>()
    let mutable lastMoveTick = 0L
    let mutable haveMove = false
    let mutable thread: Thread = null
    let mutable cts: CancellationTokenSource = null
    let mutable movingSleepMs = 1
    let idleSleepMs = 20

    member this.IsRunning = thread <> null && thread.IsAlive

    /// True if the cursor moved within the last 500 ms (as of `nowMs`).
    member private this.IsMoving(nowMs: int64) =
        lock stateGate (fun () -> haveMove && nowMs - lastMoveTick <= 500L)

    /// True if a movement happened within 500 ms before `gapStartMs`.
    member private this.MovedBefore(gapStartMs: int64) =
        lock stateGate (fun () ->
            if not haveMove then false
            else
                let mutable found = false
                for mt in moveHistory do
                    if not found && mt <= gapStartMs && gapStartMs - mt <= 500L then found <- true
                found)

    /// Cursor idle duration as of tick `asOfTick` (hitch time, not "now").
    member this.IdleBeforeMsAt(asOfTick: int64) =
        lock stateGate (fun () ->
            if not haveMove then 0L
            else
                // latest move at or before asOfTick
                let mutable latest = -1L
                for mt in moveHistory do
                    if mt <= asOfTick && mt > latest then latest <- mt
                if latest < 0L then 0L else asOfTick - latest)

    member private this.RecordMove(t: int64) =
        lock stateGate (fun () ->
            lastMoveTick <- t
            haveMove <- true
            moveHistory.Add(t)
            if moveHistory.Count > 256 then
                let cutoff = t - 60000L
                moveHistory.RemoveAll(fun mt -> mt < cutoff) |> ignore)

    member this.Start() =
        if thread <> null then invalidOp "CursorProbe already started"
        cts <- new CancellationTokenSource()
        Native.timeBeginPeriod(1u) |> ignore
        thread <- Thread((fun () -> this.Loop(cts.Token)), IsBackground = true)
        thread.Name <- "stutterscope-cursor"
        thread.Priority <- ThreadPriority.AboveNormal
        thread.Start()

    member this.Stop() =
        if cts <> null then
            cts.Cancel()
            thread.Join(3000) |> ignore
            (cts :> IDisposable).Dispose()
            cts <- null
            thread <- null
        Native.timeEndPeriod(1u) |> ignore

    member private this.Loop(token: CancellationToken) =
        let mutable p = POINT()
        let mutable lastX = 0
        let mutable lastY = 0
        let mutable lastT = Environment.TickCount64
        let mutable haveLast = false
        let mutable bucketStart = 0L
        let mutable bucketCount = 0
        let mutable busyMs = 0L
        let mutable windowStart = Environment.TickCount64
        // hitch candidate awaiting resume confirmation: (gapEndTick, gapMs, px, kind)
        let mutable pending: (int64 * float * float * HitchKind) option = None

        while not token.IsCancellationRequested do
            let t0 = Environment.TickCount64
            if Native.GetCursorPos(&p) then
                let t = Environment.TickCount64
                // aggregate 100 ms activity buckets
                let bs = t / 100L * 100L
                if bs <> bucketStart then
                    if bucketStart <> 0L then
                        lanes.Buckets.Push({ TickMs = bucketStart; Count = bucketCount })
                    bucketStart <- bs
                    bucketCount <- 0
                bucketCount <- bucketCount + 1
                if haveLast then
                    let dx = float (p.X - lastX)
                    let dy = float (p.Y - lastY)
                    let disp = sqrt (dx * dx + dy * dy)
                    let gap = float (t - lastT)

                    // (a) motion resuming confirms a pending hitch
                    if disp > 0.0 then
                        match pending with
                        | Some (gapEnd, gapMs, movedPx, kind) ->
                            lanes.Hitches.Push({ TickMs = gapEnd; DurationMs = gapMs; Kind = kind; DisplacementPx = movedPx })
                            pending <- None
                        | None -> ()
                        this.RecordMove(t)

                    // (b) new gap candidate while motion was recent
                    if gap > 30.0 && this.MovedBefore(t - int64 gap) then
                        if disp > 0.0 then
                            // position changed across the gap itself (e.g. teleport) — confirmed now
                            let kind = if disp > 30.0 then Teleport else InputGap
                            lanes.Hitches.Push({ TickMs = t; DurationMs = gap; Kind = kind; DisplacementPx = disp })
                            pending <- None
                        else
                            pending <- Some (t, gap, disp, InputGap)
                    // (c) no resume within 200 ms — the cursor just stopped, not a hitch
                    elif disp = 0.0 then
                        match pending with
                        | Some (gapEnd, _, _, _) when t - gapEnd > 200L -> pending <- None
                        | _ -> ()

                lastX <- p.X
                lastY <- p.Y
                lastT <- t
                haveLast <- true
            let busy = Environment.TickCount64 - t0
            busyMs <- busyMs + busy

            // pacing: high rate only while moving
            let now = Environment.TickCount64
            Thread.Sleep(if this.IsMoving(now) then movingSleepMs else idleSleepMs)

            // self-budget every 10 s
            if now - windowStart >= 10000L then
                let span = float (now - windowStart)
                let dutyPct = float busyMs / span * 100.0
                let pctOfTotal = dutyPct / cores
                lanes.Overhead.Push({ TickMs = now; Value = pctOfTotal })
                match store with
                | Some s -> s.AppendEvent(clock.NowUtc(), SelfOverhead(now, pctOfTotal))
                | None -> ()
                if pctOfTotal > 0.5 then movingSleepMs <- min 10 (movingSleepMs + 1)
                elif pctOfTotal < 0.1 && movingSleepMs > 1 then movingSleepMs <- movingSleepMs - 1
                busyMs <- 0L
                windowStart <- now
