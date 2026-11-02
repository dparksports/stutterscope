namespace StutterScope.Core

/// Detects crash-loops: the same app crashing >= Threshold times inside WindowMs.
/// Pure and deterministic — the probe feeds parsed crash samples in (oldest-first;
/// the probe sorts backfill samples ascending) and emits detections into the lane
/// set. Re-arms after the app goes quiet.
type CrashLoopDetector(?windowMs: int64, ?threshold: int) =
    let windowMs = defaultArg windowMs 120000L
    let threshold = defaultArg threshold 3
    let mutable byApp: Map<string, int64 list> = Map.empty
    let mutable flagged: Set<string> = Set.empty
    let mutable totalCrashes = 0

    member _.TotalCrashes = totalCrashes

    /// Feed one observed crash; returns a loop detection when the threshold is newly crossed.
    /// Feeds may arrive out of order (backfill walks newest-first) — only crashes
    /// at or before the sample tick, within the window, count.
    member _.Feed(sample: CrashSample) : LoopPoint option =
        totalCrashes <- totalCrashes + 1
        let t = sample.TickMs
        let app = sample.App
        let kept =
            byApp
            |> Map.tryFind app
            |> Option.defaultValue []
            |> List.filter (fun old ->
                let age = t - old
                age >= 0L && age <= windowMs)
        let updated = t :: kept
        byApp <- Map.add app updated byApp
        let count = List.length updated
        if count >= threshold then
            let span = List.max updated - List.min updated
            if Set.contains app flagged then None
            else
                flagged <- Set.add app flagged
                Some { TickMs = t; App = app; Count = count; SpanMs = span }
        else
            flagged <- Set.remove app flagged
            None
