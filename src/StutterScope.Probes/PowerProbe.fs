namespace StutterScope.Probes

open System
open System.Threading
open StutterScope.Core

/// Polls USB selective suspend (AC) state every 60 s and publishes changes.
/// GUIDs: USB settings subgroup / USB selective suspend setting.
type PowerProbe(lanes: LaneSet, store: SessionStore option, ?clock: IClock) =
    let clock = defaultArg clock Clock.Realtime
    let subGroup = Guid("2a737441-1930-4402-8d77-b2bebba308a3")
    let setting = Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226")
    let mutable thread: Thread = null
    let mutable cts: CancellationTokenSource = null

    member this.IsRunning = thread <> null && thread.IsAlive

    /// Reads the AC power index of USB selective suspend for the active scheme.
    static member ReadUsbSuspendAc() : bool option =
        try
            let mutable scheme = 0n
            if Native.PowerGetActiveScheme(0n, &scheme) = 0u && scheme <> 0n then
                try
                    let mutable sub = Guid("2a737441-1930-4402-8d77-b2bebba308a3")
                    let mutable set = Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226")
                    let mutable idx = 0u
                    if Native.PowerReadACValueIndex(0n, scheme, &sub, &set, &idx) = 0u then
                        Some (idx = 1u)
                    else None
                finally
                    Native.LocalFree(scheme) |> ignore
            else None
        with _ -> None

    member private this.Apply(enabled: bool) : unit =
        lanes.SetUsbSuspend(enabled)
        lanes.AddEnv(
            { Id = "usb-suspend"
              Severity = if enabled then "warn" else "ok"
              Text =
                if enabled then
                    "USB selective suspend (AC): Enabled — classic cause of after-idle stutter with wireless mice"
                else
                    "USB selective suspend (AC): Disabled" })
        store |> Option.iter (fun s -> s.AppendEvent(clock.NowUtc(), UsbSelectiveSuspend(clock.NowMs(), enabled)))

    member this.CheckOnce() : unit =
        match PowerProbe.ReadUsbSuspendAc() with
        | Some enabled ->
            if lanes.UsbSuspend <> Some enabled then this.Apply(enabled)
        | None -> ()

    member this.Start() : unit =
        if thread <> null then invalidOp "PowerProbe already started"
        cts <- new CancellationTokenSource()
        thread <- Thread((fun () -> this.Loop(cts.Token)), IsBackground = true)
        thread.Name <- "stutterscope-power"
        thread.Priority <- ThreadPriority.Lowest
        thread.Start()

    member this.Stop() =
        if cts <> null then
            cts.Cancel()
            thread.Join(2000) |> ignore
            (cts :> IDisposable).Dispose()
            cts <- null
            thread <- null

    member private this.Loop(token: CancellationToken) =
        while not token.IsCancellationRequested do
            try this.CheckOnce() with _ -> ()
            Thread.Sleep(60000)
