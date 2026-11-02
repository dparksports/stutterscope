namespace StutterScope.Probes

open System
open System.Diagnostics
open System.Text
open System.Threading
open Microsoft.Win32
open StutterScope.Core

/// Standing environment findings: problem PnP devices, service states,
/// install date / uptime / fresh-install flag, Defender signature age (WMI).
type HygieneProbe(lanes: LaneSet, store: SessionStore option, ?clock: IClock) =
    let clock = defaultArg clock Clock.Realtime
    let mutable thread: Thread = null
    let mutable cts: CancellationTokenSource = null

    member this.IsRunning = thread <> null && thread.IsAlive

    /// Stage-by-stage diagnostic for the enumeration (used by live tests).
    static member ProblemDevicesDiag() : string =
        try
            let mutable size = 0u
            let rc1 = Native.CM_Get_Device_ID_List_SizeW(&size, null, Native.CmGetIdListFilterPresent)
            if rc1 <> 0 then sprintf "stage1 rc=%d" rc1
            else
                let buffer = Array.zeroCreate<byte> (int size * 2)
                let rc2 = Native.CM_Get_Device_ID_ListW(null, buffer, size, Native.CmGetIdListFilterPresent)
                if rc2 <> 0 then sprintf "stage2 rc=%d size=%d" rc2 size
                else
                    let text = Encoding.Unicode.GetString(buffer, 0, int size * 2)
                    let all = text.Split(char 0) |> Array.filter (fun s -> not (String.IsNullOrWhiteSpace s))
                    let mutable located = 0
                    let mutable problemDevs = 0
                    let firstProblems = ResizeArray<string>()
                    for id in all do
                        let mutable devInst = 0u
                        if Native.CM_Locate_DevNodeW(&devInst, id, 0u) = 0 then
                            located <- located + 1
                            let mutable status = 0u
                            let mutable problem = 0u
                            if Native.CM_Get_DevNode_Status(&status, &problem, devInst, 0u) = 0
                               && (status &&& Native.DnHasProblem) <> 0u then
                                problemDevs <- problemDevs + 1
                                if firstProblems.Count < 3 then firstProblems.Add(sprintf "%s code=%u" id problem)
                        ()
                    sprintf "ids=%d located=%d problems=%d [%s]" all.Length located problemDevs (String.Join("; ", firstProblems))
        with ex ->
            "EXCEPTION: " + ex.Message

    static member ProblemDevices() : (string * uint32 * string)[] =
        try
            let mutable size = 0u
            if Native.CM_Get_Device_ID_List_SizeW(&size, null, Native.CmGetIdListFilterPresent) <> 0 then [||]
            else
                let buffer = Array.zeroCreate<byte> (int size * 2)
                if Native.CM_Get_Device_ID_ListW(null, buffer, size, Native.CmGetIdListFilterPresent) <> 0 then [||]
                else
                    let text = Encoding.Unicode.GetString(buffer, 0, int size * 2)
                    let all = text.Split(char 0)
                    let results = ResizeArray<string * uint32 * string>()
                    for id in all do
                        if not (String.IsNullOrWhiteSpace id) then
                            let mutable devInst = 0u
                            if Native.CM_Locate_DevNodeW(&devInst, id, 0u) = 0 then
                                let mutable status = 0u
                                let mutable problem = 0u
                                if Native.CM_Get_DevNode_Status(&status, &problem, devInst, 0u) = 0
                                   && (status &&& Native.DnHasProblem) <> 0u then
                                    let readName (prop: uint32) : string option =
                                        try
                                            let sb = StringBuilder(512)
                                            let mutable len = uint32 sb.Capacity
                                            if Native.CM_Get_DevNode_Registry_PropertyW(devInst, prop, 0n, sb, &len, 0u) = 0
                                               && len > 0u then
                                                // the API reports bytes; clamp defensively and strip the terminator
                                                let chars = min (int len / 2) sb.Length
                                                let s = sb.ToString(0, chars).TrimEnd(char 0)
                                                if s.Length > 0 then Some s else None
                                            else None
                                        with ex ->
                                            Some (sprintf "<name-lookup failed: %s>" ex.Message)
                                    let name =
                                        match readName Native.CmDrpFriendlyName with
                                        | Some n -> n
                                        | None ->
                                            match readName Native.CmDrpDeviceDesc with
                                            | Some n -> n
                                            | None -> id
                                    results.Add((id, problem, name))
                    results.ToArray()
        with _ -> [||]

    static member ServiceState(name: string) : string option =
        let scm = Native.OpenSCManagerW(null, null, Native.ScManagerConnect)
        if scm = 0n then None
        else
            try
                let svc = Native.OpenServiceW(scm, name, Native.ServiceQueryStatus)
                if svc = 0n then Some "not-installed"
                else
                    try
                        let mutable st = Native.ServiceStatus()
                        if Native.QueryServiceStatus(svc, &st) then
                            match st.dwCurrentState with
                            | 1u -> Some "Stopped"
                            | 2u -> Some "StartPending"
                            | 3u -> Some "StopPending"
                            | 4u -> Some "Running"
                            | 7u -> Some "Paused"
                            | other -> Some (sprintf "0x%X" other)
                        else Some "query-failed"
                    finally
                        Native.CloseServiceHandle(svc) |> ignore
            finally
                Native.CloseServiceHandle(scm) |> ignore

    static member InstallDateUtc() : DateTime option =
        try
            use key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")
            match key with
            | null -> None
            | k ->
                match k.GetValue("InstallDate") with
                | :? int as epoch -> Some (DateTime.UnixEpoch.AddSeconds(float epoch))
                | _ -> None
        with _ -> None

    static member DefenderSignatureAgeDays() : float option =
        try
            use searcher =
                new System.Management.ManagementObjectSearcher(
                    "root\\Microsoft\\Windows\\Defender",
                    "SELECT AntivirusSignatureAge FROM MSFT_MpComputerStatus")
            let mutable found = None
            for obj in searcher.Get() do
                if found.IsNone then
                    let v = obj.["AntivirusSignatureAge"]
                    if v <> null then
                        match UInt32.TryParse(v.ToString()) with
                        | true, age -> found <- Some (float age)
                        | false, _ -> ()
                    (obj :> IDisposable).Dispose()
            found
        with _ -> None

    member private this.Publish(text: string, severity: string, id: string) : unit =
        let f = { Id = id; Severity = severity; Text = text }
        lanes.AddEnv(f)
        store |> Option.iter (fun s -> s.AppendEvent(clock.NowUtc(), HygieneFinding(clock.NowMs(), f.Id, f.Severity, f.Text)))

    member this.RunOnce() : unit =
        // problem devices
        let devices = HygieneProbe.ProblemDevices()
        if devices.Length = 0 then
            this.Publish("PnP: no problem devices", "ok", "pnp-problems")
        else
            let summary =
                devices
                |> Seq.truncate 8
                |> Seq.map (fun (_, code, name) -> sprintf "%s (code %u)" name code)
                |> String.concat "; "
            this.Publish(sprintf "PnP: %d problem device(s): %s" devices.Length summary, "warn", "pnp-problems")
        // service states
        for name in [ "wuauserv"; "WSearch"; "bits" ] do
            match HygieneProbe.ServiceState name with
            | Some state -> this.Publish(sprintf "%s: %s" name state, "info", "svc:" + name)
            | None -> this.Publish(sprintf "%s: unknown (access denied)" name, "info", "svc:" + name)
        // install date / uptime / fresh install
        match HygieneProbe.InstallDateUtc() with
        | Some installed ->
            let uptimeDays = (DateTime.UtcNow - installed).TotalDays
            let fresh = uptimeDays < 7.0
            lanes.SetSystem(Some installed, Some uptimeDays, Some fresh)
            if fresh then
                this.Publish(sprintf "Windows installed %s (%d days old) — post-install background churn is active"
                                (installed.ToString("yyyy-MM-dd")) (int uptimeDays), "warn", "fresh-install")
            else
                this.Publish(sprintf "Windows installed %s (%d days old)" (installed.ToString("yyyy-MM-dd")) (int uptimeDays), "ok", "fresh-install")
        | None ->
            lanes.SetSystem(None, None, None)
            this.Publish("Windows install date unavailable", "info", "fresh-install")
        // defender signature age
        match HygieneProbe.DefenderSignatureAgeDays() with
        | Some age ->
            lanes.SetDefender(Some age)
            if age > 3.0 then
                this.Publish(sprintf "Defender signatures %d days stale (wuauserv may be stopped)" (int age), "warn", "defender-sigs")
            else
                this.Publish(sprintf "Defender signatures %d day(s) old" (int age), "ok", "defender-sigs")
        | None ->
            lanes.SetDefender(None)
            this.Publish("Defender status unavailable via WMI", "info", "defender-sigs")

    member this.Start() : unit =
        if thread <> null then invalidOp "HygieneProbe already started"
        cts <- new CancellationTokenSource()
        thread <- Thread((fun () -> this.Loop(cts.Token)), IsBackground = true)
        thread.Name <- "stutterscope-hygiene"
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
        try this.RunOnce() with _ -> ()
        while not token.IsCancellationRequested do
            Thread.Sleep(3600000)
            try this.RunOnce() with _ -> ()
