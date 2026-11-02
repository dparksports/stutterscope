namespace StutterScope.Core

open System
open System.IO
open System.Text
open System.Text.Json
open System.Threading

/// One flat persisted record (JSONL line). Deliberately versionable — no DUs.
[<CLIMutable>]
type PersistedRecord =
    { WallUtc: DateTime
      TickMs: int64
      Kind: string
      App: string
      Value: float
      Text: string }

module Persist =

    let private mk wall t kind app v text =
        { WallUtc = wall; TickMs = t; Kind = kind; App = app; Value = v; Text = text }

    let EventToRecord (wall: DateTime) (e: ProbeEvent) : PersistedRecord =
        match e with
        | CpuProc (t, p, v) -> mk wall t "cpu" p v ""
        | Dpc (t, v) -> mk wall t "dpc" "" v ""
        | Intr (t, v) -> mk wall t "intr" "" v ""
        | DiskBusy (t, v) -> mk wall t "disk" "" v ""
        | MemAvail (t, v) -> mk wall t "mem" "" v ""
        | AppCrash (t, a, p, d) -> mk wall t "crash" a 0.0 (p + ": " + d)
        | CrashLoopDetected (t, a, c, span) -> mk wall t "loop" a (float c) (sprintf "span=%dms" span)
        | UsbSelectiveSuspend (t, enabled) -> mk wall t "usb" "" (if enabled then 1.0 else 0.0) ""
        | DefenderStatus (t, age) -> mk wall t "defender" "" (age |> Option.defaultValue -1.0) ""
        | HygieneFinding (t, id, sev, text) -> mk wall t "hygiene" id 0.0 (sev + ": " + text)
        | ManualMarker (t, label) -> mk wall t "marker" "" 0.0 label
        | SelfOverhead (t, v) -> mk wall t "overhead" "" v ""

    let HitchToRecord (wall: DateTime) (v: HitchVerdict) : PersistedRecord =
        let h = v.Hitch
        let causes =
            v.Attributed
            |> Array.map (fun a -> sprintf "%.2f %s" a.Weight a.Cause)
            |> String.concat "; "
        mk wall h.TickMs ("hitch-" + HitchDto.KindString h.Kind) "" h.DurationMs
            (sprintf "class=%s | %s" (HitchDto.ClassString v.Classification) causes)

/// Append-only JSONL session store. Raw cursor samples are intentionally NOT
/// persisted (~30 kHz); lanes, hitches and verdicts are. Flushes every second.
type SessionStore(rootDir: string) =
    do if String.IsNullOrWhiteSpace rootDir then invalidArg "rootDir" "root directory required"
    let dir = Path.Combine(rootDir, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"))
    do Directory.CreateDirectory(dir) |> ignore
    let gate = obj ()
    let mutable disposed = false
    let eventsPath = Path.Combine(dir, "events.jsonl")
    let hitchesPath = Path.Combine(dir, "hitches.jsonl")
    let verdictPath = Path.Combine(dir, "verdict.json")
    let options = JsonSerializerOptions()
    let openWriter (p: string) = new StreamWriter(p, true, UTF8Encoding(false))
    let evWriter = openWriter eventsPath
    let hitWriter = openWriter hitchesPath
    let flusher =
        new Timer(
            (fun _ ->
                lock gate (fun () ->
                    if not disposed then
                        evWriter.Flush()
                        hitWriter.Flush())),
            null, 1000, 1000)

    member _.Directory = dir

    member _.AppendEvent(wall: DateTime, e: ProbeEvent) =
        lock gate (fun () -> evWriter.WriteLine(JsonSerializer.Serialize(Persist.EventToRecord wall e, options)))

    member _.AppendHitchVerdict(wall: DateTime, v: HitchVerdict) =
        lock gate (fun () -> hitWriter.WriteLine(JsonSerializer.Serialize(Persist.HitchToRecord wall v, options)))

    /// Best-effort: verdict.json is a write-only diagnostic dump; failures never propagate.
    member _.WriteVerdict(verdict: SessionVerdict) =
        lock gate (fun () ->
            try
                let tmp = verdictPath + ".tmp"
                File.WriteAllText(tmp, JsonSerializer.Serialize(verdict, options))
                File.Move(tmp, verdictPath, true)
            with _ -> ())

    member _.Dispose() =
        lock gate (fun () ->
            if not disposed then
                disposed <- true
                flusher.Dispose()
                evWriter.Flush()
                evWriter.Dispose()
                hitWriter.Flush()
                hitWriter.Dispose())

    interface IDisposable with
        member this.Dispose() = this.Dispose()

    /// Tolerant replay: malformed lines are skipped and counted, never thrown.
    static member ReplayEvents(path: string) : PersistedRecord[] * int =
        if not (File.Exists path) then [||], 0
        else
            let ok = ResizeArray<PersistedRecord>()
            let mutable skipped = 0
            use sr = new StreamReader(path)
            while not sr.EndOfStream do
                match sr.ReadLine() with
                | null -> ()
                | line when String.IsNullOrWhiteSpace line -> ()
                | line ->
                    (try
                        match JsonSerializer.Deserialize<PersistedRecord> line with
                        | null -> skipped <- skipped + 1
                        | record -> ok.Add(record)
                     with _ -> skipped <- skipped + 1)
            ok.ToArray(), skipped
