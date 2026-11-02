namespace StutterScope.Core

open System

/// Session-level verdict: standing suspects from environment state + aggregate
/// negative evidence. This is the automated version of the manual findings report.
[<CLIMutable>]
type SessionVerdict =
    { GeneratedUtc: DateTime
      NowMs: int64
      UptimeDays: float option
      FreshInstall: bool option
      EnvironmentFindings: EnvFinding[]
      StandingSuspects: Attribution[]
      RuledOut: RuledOut[]
      HitchCount: int
      AfterIdleCount: int
      ManualMarkerCount: int
      RecentHitches: HitchDto[] }

/// Inputs assembled from lane state by the host; kept as a record so tests
/// can construct sessions synthetically.
[<CLIMutable>]
type SessionInputs =
    { EnvFindings: EnvFinding[]
      UsbSuspend: bool option
      FreshInstall: bool option
      UptimeDays: float option
      Hitches: Hitch[]
      Verdicts: HitchVerdict[]
      MarkerCount: int
      DpcMax: float option
      CpuMax: float option
      DiskMax: float option
      MemMin: float option
      RecentLoops: LoopPoint[] }

module Verdict =

    let Summarize (generatedUtc: DateTime) (nowMs: int64) (inputs: SessionInputs) : SessionVerdict =
        let suspects = ResizeArray<Attribution>()

        match inputs.UsbSuspend with
        | Some true ->
            suspects.Add
                { Cause = "USB selective suspend is enabled"
                  Weight = 0.85
                  Evidence = "wireless receivers can be powered down between moves — classic cause of after-idle stutter" }
        | _ -> ()

        inputs.RecentLoops
        |> Array.iter (fun l ->
            suspects.Add
                { Cause = sprintf "Crash-looping app: %s" l.App
                  Weight = 0.9
                  Evidence = sprintf "%d crashes within %d ms (recent history)" l.Count l.SpanMs })

        match inputs.FreshInstall with
        | Some true ->
            suspects.Add
                { Cause = "Fresh install settling"
                  Weight = 0.5
                  Evidence = "Windows was installed recently; Defender/indexing/update churn causes transient hitches and fades with time" }
        | _ -> ()

        let ruled = ResizeArray<RuledOut>()
        match inputs.DpcMax with
        | Some m when m < 1.0 ->
            ruled.Add { Check = "Driver DPC latency"; Evidence = sprintf "session peak %.1f%%" m }
        | _ -> ()
        match inputs.CpuMax with
        | Some m when m < 10.0 ->
            ruled.Add { Check = "Sustained CPU churn"; Evidence = sprintf "session peak %.1f%% of total CPU" m }
        | _ -> ()
        match inputs.DiskMax with
        | Some m when m < 20.0 ->
            ruled.Add { Check = "Disk saturation"; Evidence = sprintf "session peak %.1f%% busy" m }
        | _ -> ()
        match inputs.MemMin with
        | Some m when m > 2048.0 ->
            ruled.Add { Check = "Memory pressure"; Evidence = sprintf "session minimum %.0f MB free" m }
        | _ -> ()

        { GeneratedUtc = generatedUtc
          NowMs = nowMs
          UptimeDays = inputs.UptimeDays
          FreshInstall = inputs.FreshInstall
          EnvironmentFindings = inputs.EnvFindings
          StandingSuspects = suspects.ToArray() |> Array.sortByDescending (fun a -> a.Weight)
          RuledOut = ruled.ToArray()
          HitchCount = inputs.Hitches.Length
          AfterIdleCount =
            inputs.Verdicts
            |> Array.filter (fun v -> v.Classification = StutterClass.AfterIdle)
            |> Array.length
          ManualMarkerCount = inputs.MarkerCount
          RecentHitches =
            inputs.Verdicts
            |> Array.sortByDescending (fun v -> v.Hitch.TickMs)
            |> Array.truncate 20
            |> Array.map HitchDto.OfVerdict }
