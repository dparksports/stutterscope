Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class PnpDiag2 {
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    public static extern int CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    public static extern int CM_Get_Device_ID_ListW(string filter, byte[] buffer, uint len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    public static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
}
"@

$len = [uint32]0
$rc1 = [PnpDiag2]::CM_Get_Device_ID_List_SizeW([ref]$len, $null, 0x100)
"size rc=0x{0:X} len={1}" -f $rc1, $len
$buf = New-Object byte[] ([int]$len * 2)
$rc2 = [PnpDiag2]::CM_Get_Device_ID_ListW($null, $buf, $len, 0x100)
"list rc=0x{0:X}" -f $rc2
$text = [Text.Encoding]::Unicode.GetString($buf, 0, [int]$len * 2)
$ids = $text.Split([char]0) | Where-Object { $_ }
"id count: " + ($ids | Measure-Object).Count
"first ids: " + (($ids | Select-Object -First 3) -join ' | ')
$problems = 0
$statusFails = 0
foreach ($id in $ids) {
    $dev = [uint32]0
    $rcL = [PnpDiag2]::CM_Locate_DevNodeW([ref]$dev, $id, 0)
    if ($rcL -eq 0) {
        $st = [uint32]0; $pb = [uint32]0
        $rcS = [PnpDiag2]::CM_Get_DevNode_Status([ref]$st, [ref]$pb, $dev, 0)
        if ($rcS -eq 0) {
            if (($st -band 0x400) -ne 0) {
                $problems++
                ("PROBLEM: {0} status=0x{1:X} code={2}" -f $id, $st, $pb)
            }
        } else { $statusFails++ }
    }
}
"total problem devices: $problems (status-fails: $statusFails)"
