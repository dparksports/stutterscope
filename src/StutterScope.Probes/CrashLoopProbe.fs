namespace StutterScope.Probes

open System
open System.Diagnostics.Eventing.Reader
open System.Text.RegularExpressions
open System.Threading
open StutterScope.Core

/// Watches the Application log for crashes (Application Error / .NET Runtime),
/// feeds them into the pure CrashLoopDetector, and backfills recent history at
/// startup so past crash-loops (e.g. ShieldsUp's 7x) appear immediately.
type CrashLoopProbe(lanes: LaneSet, store: SessionStore option, detector: CrashLoopDetector, ?clock: IClock) =
    let clock = defaultArg clock Clock.Realtime
    let mutable watcher: EventLogWatcher = null
    let mutable thread: Thread = null
    let mutable cts: CancellationTokenSource = null

    static let appErrorRegex = Regex("Faulting application name: ([^,]+),", RegexOptions.Compiled)
    static let netRuntimeRegex = Regex("Application: ([^\r\n]+)", RegexOptions.Compiled)

    static let eventToTick (eventTime: DateTime) : int64 =
        let age = DateTime.UtcNow - eventTime.ToUniversalTime()
        max 0L (Environment.TickCount64 - int64 age.TotalMilliseconds)

    static let timeOf (record: EventRecord) : DateTime option =
        if record.TimeCreated.HasValue then Some record.TimeCreated.Value else None

    member this.IsRunning = watcher <> null && watcher.Enabled

    static member ParseApp (provider: string) (message: string) : string option =
        if String.IsNullOrEmpty message then None
        elif provider = "Application Error" then
            let m = appErrorRegex.Match(message)
            if m.Success then Some (m.Groups.[1].Value.Trim()) else None
        elif provider = ".NET Runtime" then
            let m = netRuntimeRegex.Match(message)
            if m.Success then Some (m.Groups.[1].Value.Trim()) else None
        else None

    member private this.PublishLoop(loopPoint: LoopPoint) : unit =
        lanes.CrashLoops.Push(loopPoint)
        lanes.AddEnv({ Id = "crashloop:" + loopPoint.App
                       Severity = "warn"
                       Text = sprintf "%s crash-looped %d times within %d s" loopPoint.App loopPoint.Count (loopPoint.SpanMs / 1000L) })
        store
        |> Option.iter (fun s ->
            s.AppendEvent(clock.NowUtc(), CrashLoopDetected(loopPoint.TickMs, loopPoint.App, loopPoint.Count, loopPoint.SpanMs)))

    member private this.Feed(sample: CrashSample) : unit =
        match detector.Feed(sample) with
        | Some loop -> this.PublishLoop(loop)
        | None -> ()

    member private this.Handle(record: EventRecord) : unit =
        try
            if record <> null then
                let level = if record.Level.HasValue then int record.Level.Value else 99
                let provider = try record.ProviderName with _ -> null
                if level <= 2 && provider <> null then
                    let message = try record.FormatDescription() with _ -> null
                    match CrashLoopProbe.ParseApp provider message with
                    | Some app ->
                        let tick =
                            match timeOf record with
                            | Some t -> eventToTick t
                            | None -> Environment.TickCount64
                        lanes.Crashes.Push({ TickMs = tick; App = app; Provider = provider; Detail = "" })
                        store |> Option.iter (fun s -> s.AppendEvent(clock.NowUtc(), AppCrash(tick, app, provider, "")))
                        this.Feed({ TickMs = tick; App = app })
                    | None -> ()
        with _ -> ()

    /// Backfill recent history (returns number of crash-loops found).
    /// Reads newest-first but FEEDS the detector oldest-first (its window logic
    /// assumes ascending time), so loops spanning the read order are found.
    member this.Backfill(hours: float) : int =
        let q = EventLogQuery("Application", PathType.LogName, "*[System[(Level=1 or Level=2)]]")
        q.ReverseDirection <- true
        use reader = new EventLogReader(q)
        let cutoff = DateTime.UtcNow.AddHours(-hours)
        let samples = ResizeArray<CrashSample>()
        let mutable more = true
        let mutable failures = 0
        while more && failures < 5 do
            try
                match reader.ReadEvent() with
                | null -> more <- false
                | record ->
                    let time = timeOf record
                    let isOld = match time with Some t -> t.ToUniversalTime() < cutoff | None -> false
                    if isOld then
                        more <- false
                    else
                        this.Collect(record, samples)
                    (record :> IDisposable).Dispose()
                failures <- 0
            with _ ->
                failures <- failures + 1

        let mutable loops = 0
        for sample in samples |> Seq.sortBy (fun s -> s.TickMs) do
            match detector.Feed(sample) with
            | Some loop ->
                this.PublishLoop(loop)
                loops <- loops + 1
            | None -> ()
        loops

    /// Parse one record into a crash sample if it is a relevant crash.
    member private this.Collect(record: EventRecord, into: ResizeArray<CrashSample>) : unit =
        try
            if record <> null then
                let level = if record.Level.HasValue then int record.Level.Value else 99
                let provider = try record.ProviderName with _ -> null
                if level <= 2 && provider <> null then
                    let message = try record.FormatDescription() with _ -> null
                    match CrashLoopProbe.ParseApp provider message with
                    | Some app ->
                        let tick =
                            match timeOf record with
                            | Some t -> eventToTick t
                            | None -> Environment.TickCount64
                        into.Add({ TickMs = tick; App = app })
                    | None -> ()
        with _ -> ()

    member private this.BackfillThread() : unit =
        try this.Backfill(48.0) |> ignore with _ -> ()

    member this.Start() : unit =
        if watcher <> null then invalidOp "CrashLoopProbe already started"
        cts <- new CancellationTokenSource()
        // backfill on a background thread so startup is never blocked
        thread <- Thread(this.BackfillThread, IsBackground = true)
        thread.Name <- "stutterscope-crashbackfill"
        thread.Start()
        let query = EventLogQuery("Application", PathType.LogName, "*[System[(Level=1 or Level=2)]]")
        watcher <- new EventLogWatcher(query)
        watcher.EventRecordWritten.Add(fun args ->
            try
                if args.EventRecord <> null then this.Handle(args.EventRecord)
            with _ -> ())
        watcher.Enabled <- true

    member this.Stop() : unit =
        if watcher <> null then
            watcher.Enabled <- false
            watcher.Dispose()
            watcher <- null
        if cts <> null then
            cts.Cancel()
            (cts :> IDisposable).Dispose()
            cts <- null
