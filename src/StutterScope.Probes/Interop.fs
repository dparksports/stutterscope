namespace StutterScope.Probes

open System
open System.Runtime.InteropServices
open System.Text

[<Struct; StructLayout(LayoutKind.Sequential)>]
type POINT =
    val mutable public X: int
    val mutable public Y: int

[<Struct; StructLayout(LayoutKind.Explicit)>]
type PdhFmtCounterValue =
    [<FieldOffset(0)>] val mutable public CStatus: uint32
    [<FieldOffset(8)>] val mutable public DoubleValue: double

/// Win32 interop for the probes. Read-only access only.
module internal Native =

    // winmm — 1 ms timer resolution for the cursor loop
    [<DllImport("winmm.dll")>]
    extern uint32 timeBeginPeriod(uint32 period)

    [<DllImport("winmm.dll")>]
    extern uint32 timeEndPeriod(uint32 period)

    // user32
    [<DllImport("user32.dll")>]
    extern bool GetCursorPos(POINT& point)

    // kernel32
    [<DllImport("kernel32.dll")>]
    extern nativeint LocalFree(nativeint memory)

    // pdh (English counter paths are locale-proof)
    [<Literal>]
    let PdhFmtDouble = 0x00000200u

    [<DllImport("pdh.dll", CharSet = CharSet.Unicode)>]
    extern uint32 PdhOpenQuery(string dataSource, unativeint userData, nativeint& query)

    [<DllImport("pdh.dll", CharSet = CharSet.Unicode)>]
    extern uint32 PdhAddEnglishCounterW(nativeint query, string counterPath, unativeint userData, nativeint& counter)

    [<DllImport("pdh.dll")>]
    extern uint32 PdhCollectQueryData(nativeint query)

    [<DllImport("pdh.dll")>]
    extern uint32 PdhGetFormattedCounterValue(nativeint counter, uint32 format, nativeint counterType, PdhFmtCounterValue& value)

    [<DllImport("pdh.dll")>]
    extern uint32 PdhCloseQuery(nativeint query)

    // powrprof
    [<DllImport("powrprof.dll")>]
    extern uint32 PowerGetActiveScheme(nativeint userRootPowerKey, nativeint& activeScheme)

    [<DllImport("powrprof.dll")>]
    extern uint32 PowerReadACValueIndex(nativeint rootPowerKey, nativeint schemeGuid, Guid& subGroupGuid, Guid& settingGuid, uint32& valueIndex)

    // cfgmgr32 — problem devices
    [<Literal>]
    let CmGetIdListFilterPresent = 0x00000100u

    [<Literal>]
    let DnHasProblem = 0x00000400u

    [<Literal>]
    let CmDrpFriendlyName = 0x0000000Du

    [<Literal>]
    let CmDrpDeviceDesc = 0x00000001u

    [<DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)>]
    extern int CM_Get_Device_ID_List_SizeW(uint32& length, string filter, uint32 flags)

    // NOTE: a char[] here is out-marshaled as ANSI and mangles the wide buffer;
    // take raw bytes and decode UTF-16 at the call site.
    [<DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)>]
    extern int CM_Get_Device_ID_ListW(string filter, byte[] buffer, uint32 length, uint32 flags)

    [<DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)>]
    extern int CM_Locate_DevNodeW(uint32& devInst, string deviceId, uint32 flags)

    [<DllImport("cfgmgr32.dll")>]
    extern int CM_Get_DevNode_Status(uint32& status, uint32& problemNumber, uint32 devInst, uint32 flags)

    [<DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)>]
    extern int CM_Get_DevNode_Registry_PropertyW(uint32 devInst, uint32 property, nativeint dataType, StringBuilder buffer, uint32& length, uint32 flags)

    // advapi32 — service states
    [<Literal>]
    let ScManagerConnect = 0x0001u

    [<Literal>]
    let ServiceQueryStatus = 0x0004u

    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type ServiceStatus =
        val mutable public dwServiceType: uint32
        val mutable public dwCurrentState: uint32
        val mutable public dwControlsAccepted: uint32
        val mutable public dwWin32ExitCode: uint32
        val mutable public dwServiceSpecificExitCode: uint32
        val mutable public dwCheckPoint: uint32
        val mutable public dwWaitHint: uint32

    [<DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern nativeint OpenSCManagerW(string machine, string database, uint32 access)

    [<DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern nativeint OpenServiceW(nativeint scm, string name, uint32 access)

    [<DllImport("advapi32.dll")>]
    extern bool QueryServiceStatus(nativeint service, ServiceStatus& status)

    [<DllImport("advapi32.dll")>]
    extern bool CloseServiceHandle(nativeint handle)
