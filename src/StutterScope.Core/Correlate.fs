namespace StutterScope.Core

open System

/// Pure attribution rules: window of lane data + hitch -> verdict.
/// This module encodes the findings of the manual investigation of 2026-11-01.
module Correlate =

    let private maxOf (pts: ValuePoint[]) =
        if pts.Length = 0 then 0.0
        else (pts |> Array.maxBy (fun p -> p.Value)).Value

    let private minOf (pts: ValuePoint[]) =
        if pts.Length = 0 then Double.PositiveInfinity
        else (pts |> Array.minBy (fun p -> p.Value)).Value

    /// Attribute one hitch given its surrounding window.
    let Attribute (hitch: Hitch) (w: Window) : HitchVerdict =
        let dpcMax = maxOf w.Dpc
        let intrMax = maxOf w.Intr
        let diskMax = maxOf w.Disk
        let memMin = minOf w.Mem
        let cpuTop =
            if w.Cpu.Length = 0 then None
            else Some (w.Cpu |> Array.maxBy (fun p -> p.PctOfTotal))
        let cpuMax = cpuTop |> Option.map (fun p -> p.PctOfTotal) |> Option.defaultValue 0.0

        let candidates = ResizeArray<Attribution>()

        // Crash-loops and single crashes in the window.
        w.CrashLoops
        |> Array.iter (fun l ->
            candidates.Add
                { Cause = sprintf "Crash-looping app: %s" l.App
                  Weight = 0.9
                  Evidence = sprintf "%d crashes within %d ms ending near the hitch" l.Count l.SpanMs })
        w.Crashes
        |> Array.iter (fun c ->
            candidates.Add
                { Cause = sprintf "App crash: %s" c.App
                  Weight = 0.75
                  Evidence = sprintf "crashed via %s inside the window" c.Provider })

        // Driver DPC bursts.
        if dpcMax >= 15.0 then
            candidates.Add { Cause = "Driver DPC burst"; Weight = 0.95; Evidence = sprintf "peak DPC %.1f%% in window" dpcMax }
        elif dpcMax >= 5.0 then
            candidates.Add { Cause = "Driver DPC burst"; Weight = 0.8; Evidence = sprintf "peak DPC %.1f%% in window" dpcMax }

        // CPU churn (a single busy-looping process, e.g. a poller).
        match cpuTop with
        | Some p when p.PctOfTotal >= 50.0 ->
            candidates.Add
                { Cause = sprintf "CPU churn: %s" p.Process
                  Weight = 0.7
                  Evidence = sprintf "%.0f%% of total CPU during the window" p.PctOfTotal }
        | _ -> ()

        // Disk saturation.
        if diskMax >= 80.0 then
            candidates.Add { Cause = "Disk saturation"; Weight = 0.6; Evidence = sprintf "disk busy %.0f%% in window" diskMax }

        // Classification: when did this happen?
        let classification =
            if w.IdleBeforeMs > 20000L then StutterClass.AfterIdle
            elif cpuMax >= 50.0 || dpcMax >= 5.0 || not (Array.isEmpty w.Crashes) then StutterClass.UnderLoad
            else StutterClass.Random

        // After-idle + selective suspend on => receiver wake attribution.
        if classification = StutterClass.AfterIdle && w.UsbSuspend = Some true then
            candidates.Add
                { Cause = "USB selective suspend wake"
                  Weight = 0.85
                  Evidence = "selective suspend is enabled and the cursor was idle >20 s before the hitch" }

        let notes = ResizeArray<string>()
        if w.FreshInstall then
            notes.Add "Fresh install (<7 days): post-install background churn is expected and settles over time"

        // Ruled-out checks: only claimed when the lane actually has data.
        let ruled = ResizeArray<RuledOut>()
        if w.Dpc.Length > 0 && dpcMax < 1.0 then
            ruled.Add { Check = "Driver DPC latency"; Evidence = sprintf "peak %.1f%% in window" dpcMax }
        if w.Intr.Length > 0 && intrMax < 1.0 then
            ruled.Add { Check = "Interrupt storm"; Evidence = sprintf "peak %.1f%% in window" intrMax }
        if w.Cpu.Length > 0 && cpuMax < 10.0 then
            ruled.Add { Check = "CPU churn"; Evidence = sprintf "peak %.1f%% of total CPU" cpuMax }
        if w.Disk.Length > 0 && diskMax < 20.0 then
            ruled.Add { Check = "Disk saturation"; Evidence = sprintf "peak %.1f%% busy" diskMax }
        if w.Mem.Length > 0 && memMin > 2048.0 then
            ruled.Add { Check = "Memory pressure"; Evidence = sprintf "min %.0f MB available" memMin }
        if Array.isEmpty w.Crashes && Array.isEmpty w.CrashLoops then
            ruled.Add { Check = "Crash-looping apps"; Evidence = "no crash events in window" }

        { Hitch = hitch
          Classification = classification
          Attributed = candidates.ToArray() |> Array.sortByDescending (fun a -> a.Weight)
          RuledOut = ruled.ToArray()
          Notes = notes.ToArray() }
