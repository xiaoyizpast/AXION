<#
.SYNOPSIS
    AXION 控扇 / 功耗墙 (55W) / PawnIO (RyzenSMU) 专项定位诊断脚本 v1.0
.DESCRIPTION
    用于定位 HP OMEN 机型上「强冷无效 / 手动控扇无反应 / RyzenSMU 未连接 / 烤机锁 55W」的真实根因。
    包含：
      1. 主板型号 / BIOS / EC / CPU / GPU / OS / HVCI / 显卡模式 (MUX) 核验
      2. AXION 安装目录、版本、配置与最近日志采集（自动脱敏用户名/计算机名）
      3. 冲突进程 / 系统服务 (HPOmenCap 等) / 计划任务排查
      4. PawnIO 驱动服务、PawnIOLib.dll、modules 目录与 pawnio_open 实测返回码
      5. HP BIOS WMI (hpqBIntM) 只读全量快照 + 可选受控控扇/功耗写入矩阵测试（自动恢复 BIOS 自动控扇）
      6. 安全导出 DSDT / SSDT 固件散热定义表（永久跳过 MSDM / SLIC 密钥表）
#>
[CmdletBinding()]
param(
    [switch]$ReadOnlyOnly,
    [switch]$AutoYes,
    [switch]$SkipAcpiDump
)

$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'

# ─── 工具函数 ─────────────────────────────────────────────────────────────
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$LogLines = New-Object System.Collections.Generic.List[string]

function Add-Report {
    param([string]$Text, [ConsoleColor]$Color = [ConsoleColor]::Gray)
    [void]$LogLines.Add($Text)
    Write-Host $Text -ForegroundColor $Color
}

function Add-Section {
    param([string]$Title)
    $bar = ('=' * 72)
    Add-Report ""
    Add-Report $bar Cyan
    Add-Report ("  " + $Title) Cyan
    Add-Report $bar Cyan
}

function Sanitize-Text {
    param([string]$s)
    if ([string]::IsNullOrEmpty($s)) { return $s }
    $u = $env:USERNAME
    $c = $env:COMPUTERNAME
    $p = $env:USERPROFILE
    $r = $s
    if ($p) { $r = $r.Replace($p, '<USERPROFILE>') }
    if ($u -and $u.Length -ge 2) { $r = $r -replace [regex]::Escape($u), '<USER>' }
    if ($c -and $c.Length -ge 2) { $r = $r -replace [regex]::Escape($c), '<PC>' }
    $r = $r -replace 'S-1-5-21-[0-9-]+', '<SID>'
    return $r
}

function Test-IsAdmin {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        $pr = New-Object Security.Principal.WindowsPrincipal($id)
        return $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch { return $false }
}

function Format-HexBytes {
    param([byte[]]$Bytes, [int]$Max = 32)
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { return '<empty>' }
    $take = [Math]::Min($Bytes.Length, $Max)
    $parts = New-Object string[] $take
    for ($i = 0; $i -lt $take; $i++) { $parts[$i] = ('{0:X2}' -f $Bytes[$i]) }
    $s = ($parts -join ' ')
    if ($Bytes.Length -gt $Max) { $s += " ... (len=$($Bytes.Length))" }
    return $s
}

# ─── WMI hpqBIntM 底层封装 ────────────────────────────────────────────────
$script:WmiScope = $null
$script:WmiInstances = @()
$script:WmiInst = $null

function Init-HpWmi {
    try {
        $script:WmiScope = New-Object System.Management.ManagementScope('root\wmi')
        $script:WmiScope.Connect()
        $searcher = New-Object System.Management.ManagementObjectSearcher($script:WmiScope, (New-Object System.Management.ObjectQuery('SELECT * FROM hpqBIntM')))
        $col = $searcher.Get()
        $list = New-Object System.Collections.ArrayList
        foreach ($mo in $col) { [void]$list.Add($mo) }
        $script:WmiInstances = $list.ToArray()
        if ($script:WmiInstances.Count -gt 0) {
            $script:WmiInst = $script:WmiInstances[0]
            return $true
        }
        return $false
    } catch {
        Add-Report ("  [WMI ERROR] 连接 root\wmi\hpqBIntM 失败: " + $_.Exception.Message) Red
        return $false
    }
}

function Invoke-HpWmi {
    param(
        [uint32]$Command,
        [uint32]$CmdType,
        [byte[]]$Data = $null,
        [int]$OutSize = 0
    )
    $res = [ordered]@{
        ok      = $false
        rc      = '0xFFFFFFFF'
        rcDec   = -1
        hex     = ''
        bytes   = $null
        error   = ''
    }
    if ($null -eq $script:WmiInst) {
        $res.error = 'hpqBIntM instance is null'
        return $res
    }
    try {
        $inClass = New-Object System.Management.ManagementClass($script:WmiScope, (New-Object System.Management.ManagementPath('hpqBDataIn')), $null)
        $inData = $inClass.CreateInstance()
        $inData['Sign'] = [byte[]](0x53, 0x45, 0x43, 0x55)
        $inData['Command'] = [uint32]$Command
        $inData['CommandType'] = [uint32]$CmdType
        if ($null -ne $Data -and $Data.Length -gt 0) {
            $inData['hpqBData'] = $Data
            $inData['Size'] = [uint32]$Data.Length
        } else {
            $inData['Size'] = [uint32]0
        }
        $method = 'hpqBIOSInt' + $OutSize.ToString()
        $inParams = $script:WmiInst.GetMethodParameters($method)
        $inParams['InData'] = $inData
        $outParams = $script:WmiInst.InvokeMethod($method, $inParams, $null)
        $outData = $outParams['OutData']
        $rcVal = [uint32]$outData['rwReturnCode']
        $res.rc = ('0x{0:X}' -f $rcVal)
        $res.rcDec = [int64]$rcVal
        if ($rcVal -eq 0) {
            $res.ok = $true
            if ($OutSize -gt 0 -and $null -ne $outData['Data']) {
                $b = [byte[]]$outData['Data']
                $res.bytes = $b
                $res.hex = Format-HexBytes $b 32
            } else {
                $res.bytes = New-Object byte[] 0
                $res.hex = '<0 bytes>'
            }
        } else {
            $res.error = "BIOS 返回非零码 $($res.rc)"
        }
        $inData.Dispose(); $inClass.Dispose(); $inParams.Dispose(); $outParams.Dispose()
    } catch {
        $res.error = $_.Exception.Message
    }
    return $res
}

function Read-FanAndPowerSnapshot {
    $snap = [ordered]@{
        time     = (Get-Date).ToString('HH:mm:ss')
        fan0Rpm  = -1
        fan1Rpm  = -1
        gm2dHex  = ''
        gm26Max  = -1
        rtmpC    = -1
        ofptW    = -1
        osptPl2W = -1
        osplPl1W = -1
        atppW    = -1
        irTempC  = -1
        gm21Hex  = ''
    }
    $r0 = Invoke-HpWmi 0x00020008 0x11 ([byte[]](0,0,0,0)) 4
    if ($r0.ok -and $r0.bytes.Length -ge 4) { $snap.fan0Rpm = ([int]$r0.bytes[2] -shl 8) -bor [int]$r0.bytes[3] }
    $r1 = Invoke-HpWmi 0x00020008 0x11 ([byte[]](1,0,0,0)) 4
    if ($r1.ok -and $r1.bytes.Length -ge 4) { $snap.fan1Rpm = ([int]$r1.bytes[2] -shl 8) -bor [int]$r1.bytes[3] }
    $r2d = Invoke-HpWmi 0x00020008 0x2D ([byte[]](0,0,0,0)) 4
    if ($r2d.ok) { $snap.gm2dHex = $r2d.hex } else { $snap.gm2dHex = "FAIL($($r2d.rc))" }
    $r26 = Invoke-HpWmi 0x00020008 0x26 $null 4
    if ($r26.ok -and $r26.bytes.Length -ge 1) { $snap.gm26Max = [int]$r26.bytes[0] }
    $r2a = Invoke-HpWmi 0x00020008 0x2A ([byte[]](0,0,0,0)) 128
    if ($r2a.ok -and $r2a.bytes.Length -ge 8) {
        $snap.rtmpC    = [int]$r2a.bytes[0]
        $snap.ofptW    = [int]$r2a.bytes[2]
        $snap.osptPl2W = [int]$r2a.bytes[3]
        $snap.osplPl1W = [int]$r2a.bytes[4]
        $snap.atppW    = [int]$r2a.bytes[7]
    }
    $r23 = Invoke-HpWmi 0x00020008 0x23 ([byte[]](0,0,0,0)) 4
    if ($r23.ok -and $r23.bytes.Length -ge 1) { $snap.irTempC = [int]$r23.bytes[0] }
    $r21 = Invoke-HpWmi 0x00020008 0x21 ([byte[]](0,0,0,0)) 4
    if ($r21.ok) { $snap.gm21Hex = $r21.hex }
    return $snap
}

function Format-SnapLine {
    param($s)
    return ("[{0}] Fan={1}/{2} RPM | GM2D={3} | MaxFan(GM26)={4} | RTMP={5}C IR={6}C | PL1={7}W PL2={8}W TPP={9}W | GM21={10}" -f `
        $s.time, $s.fan0Rpm, $s.fan1Rpm, $s.gm2dHex, $s.gm26Max, $s.rtmpC, $s.irTempC, $s.osplPl1W, $s.osptPl2W, $s.atppW, $s.gm21Hex)
}

# ─── 主流程开始 ───────────────────────────────────────────────────────────
$isAdmin = Test-IsAdmin
$ts = Get-Date -Format 'yyyyMMdd_HHmmss'

Add-Section "AXION 控扇 / 55W 功耗 / PawnIO 专项诊断工具 v1.0"
Add-Report ("采集时间: " + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz')) White
Add-Report ("管理员权限: " + $isAdmin) $(if ($isAdmin) { [ConsoleColor]::Green } else { [ConsoleColor]::Red })
if (-not $isAdmin) {
    Add-Report "  [警告] 当前不是管理员权限！WMI / PawnIO / ACPI 检测将受限，请右键以管理员身份运行！" Red
}

$diag = [ordered]@{
    diagVersion = '1.0'
    timestamp   = (Get-Date).ToString('o')
    isAdmin     = $isAdmin
    system      = [ordered]@{}
    axion       = [ordered]@{}
    conflicts   = [ordered]@{}
    pawnIo      = [ordered]@{}
    wmiBaseline = [ordered]@{}
    liveTests   = @()
}

# ─── 1. 主板、BIOS、CPU、GPU、安全设置 ────────────────────────────────────
Add-Section "1. 系统、主板、BIOS、CPU/GPU 与内核隔离检查"
$bb   = Get-CimInstance Win32_BaseBoard -ErrorAction SilentlyContinue | Select-Object -First 1
$bios = Get-CimInstance Win32_BIOS -ErrorAction SilentlyContinue | Select-Object -First 1
$cs   = Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue | Select-Object -First 1
$os   = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue | Select-Object -First 1
$cpu  = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1
$gpus = Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue
$dg   = Get-CimInstance -Namespace 'root\Microsoft\Windows\DeviceGuard' -ClassName Win32_DeviceGuard -ErrorAction SilentlyContinue | Select-Object -First 1

$boardId = if ($bb -and $bb.Product) { $bb.Product.Trim() } else { 'UNKNOWN' }
$diag.system = [ordered]@{
    boardManufacturer = if ($bb) { $bb.Manufacturer } else { '' }
    boardProduct      = $boardId
    boardVersion_EC   = if ($bb) { $bb.Version } else { '' }
    biosVersion       = if ($bios) { $bios.SMBIOSBIOSVersion } else { '' }
    biosDate          = if ($bios -and $bios.ReleaseDate) { $bios.ReleaseDate.ToString('yyyy-MM-dd') } else { '' }
    systemModel       = if ($cs) { $cs.Model } else { '' }
    systemSku         = if ($cs) { $cs.SystemSKUNumber } else { '' }
    osCaption         = if ($os) { $os.Caption } else { '' }
    osBuild           = if ($os) { $os.BuildNumber } else { '' }
    cpuName           = if ($cpu) { $cpu.Name.Trim() } else { '' }
    cpuCaption        = if ($cpu) { $cpu.Caption } else { '' }
    gpus              = @($gpus | ForEach-Object { "$($_.Name) [Driver=$($_.DriverVersion), Status=$($_.Status)]" })
    vbsStatus         = if ($dg) { $dg.VirtualizationBasedSecurityStatus } else { -1 }
    hvciServices      = if ($dg -and $dg.SecurityServicesRunning) { ($dg.SecurityServicesRunning -join ',') } else { '' }
    powerScheme       = (& powercfg.exe /GETACTIVESCHEME 2>$null) -join ' '
}

Add-Report ("  主板型号 (BoardProduct): " + $boardId + "   (EC/版本: " + $diag.system.boardVersion_EC + ")") Yellow
Add-Report ("  机型/SKU: " + $diag.system.systemModel + " / " + $diag.system.systemSku)
Add-Report ("  BIOS: " + $diag.system.biosVersion + " (" + $diag.system.biosDate + ")")
Add-Report ("  OS: " + $diag.system.osCaption + " Build " + $diag.system.osBuild)
Add-Report ("  CPU: " + $diag.system.cpuName + " (" + $diag.system.cpuCaption + ")")
foreach ($g in $diag.system.gpus) { Add-Report ("  GPU: " + $g) }
Add-Report ("  VBS状态: " + $diag.system.vbsStatus + " | 已运行安全服务(2=HVCI内核隔离): [" + $diag.system.hvciServices + "]")
Add-Report ("  当前电源计划: " + $diag.system.powerScheme)

# 创建输出目录
$outDir = Join-Path $ScriptDir ("AXION-Diag-" + ($boardId -replace '[^A-Za-z0-9_-]', '_') + "-" + $ts)
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

# ─── 2. AXION 安装状态、运行进程与配置/日志 ────────────────────────────────
Add-Section "2. AXION 安装文件、运行进程与配置/日志检查"
$axProcs = Get-CimInstance Win32_Process -Filter "Name='AXION.exe' OR Name='Omen8F06Hub.exe'" -ErrorAction SilentlyContinue
$axProcList = @()
foreach ($ap in $axProcs) {
    $line = "PID=$($ap.ProcessId) Name=$($ap.Name) Path=$(Sanitize-Text $ap.ExecutablePath) Cmd=$(Sanitize-Text $ap.CommandLine)"
    $axProcList += $line
    Add-Report ("  [运行中] " + $line) Yellow
}
if ($axProcList.Count -eq 0) { Add-Report "  [未运行] 当前未检测到运行中的 AXION.exe" Gray }

$installDir = 'C:\Program Files\AXION'
$instFiles = @()
if (Test-Path $installDir) {
    Get-ChildItem -LiteralPath $installDir -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
        $rel = $_.FullName.Substring($installDir.Length).TrimStart('\')
        $ver = ''
        if ($_.Extension -eq '.exe') { try { $ver = " v$($_.VersionInfo.ProductVersion)" } catch {} }
        $instFiles += "$rel ($($_.Length) B$ver)"
    }
    Add-Report ("  安装目录 ($installDir) 文件数: " + $instFiles.Count)
    foreach ($f in $instFiles) { Add-Report ("    - " + $f) }
} else {
    Add-Report ("  [提示] 未找到标准安装目录: $installDir（可能使用便携版）") Yellow
}

$diag.axion = [ordered]@{
    runningProcesses = $axProcList
    installFiles     = $instFiles
    configs          = @()
    recentLogs       = @()
}

# 收集配置文件（脱敏）
$cfgRoots = @(
    (Join-Path $env:LOCALAPPDATA 'AXION'),
    (Join-Path $env:LOCALAPPDATA 'Omen8F06Hub')
)
foreach ($cr in $cfgRoots) {
    if (-not (Test-Path $cr)) { continue }
    Get-ChildItem -LiteralPath $cr -Filter 'config.json' -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
        $rel = Sanitize-Text $_.FullName
        Add-Report ("  发现配置: " + $rel)
        try {
            $raw = Sanitize-Text (Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8)
            $dstCfg = Join-Path $outDir ("config_" + ($_.Directory.Name -replace '[^A-Za-z0-9_-]', '_') + ".json")
            [IO.File]::WriteAllText($dstCfg, $raw, (New-Object Text.UTF8Encoding($false)))
            $j = $raw | ConvertFrom-Json -ErrorAction SilentlyContinue
            if ($j) {
                $summary = "ActivePreset=$($j.ActivePresetId), StandardPreset=$($j.StandardPresetId), Advanced=$($j.AdvancedModeEnabled)(v$($j.AcceptedWarningVersion)), ForceSim=$($j.ForceSimulationMode)"
                Add-Report ("    -> " + $summary) White
                $diag.axion.configs += [ordered]@{ path = $rel; summary = $summary }
            }
        } catch {
            Add-Report ("    -> 读取配置失败: " + $_.Exception.Message) Red
        }
    }
    Get-ChildItem -LiteralPath $cr -Filter '*.log' -Recurse -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 3 | ForEach-Object {
        $rel = Sanitize-Text $_.FullName
        Add-Report ("  导出日志: " + $rel + " (" + $_.Length + " B)")
        try {
            $lines = Get-Content -LiteralPath $_.FullName -Tail 250 -Encoding UTF8 -ErrorAction SilentlyContinue | ForEach-Object { Sanitize-Text $_ }
            $dstLog = Join-Path $outDir ("axion_log_" + $_.Name)
            [IO.File]::WriteAllLines($dstLog, [string[]]$lines, (New-Object Text.UTF8Encoding($false)))
            $diag.axion.recentLogs += [ordered]@{ path = $rel; tailLines = @($lines | Select-Object -Last 40) }
        } catch {}
    }
}

# ─── 3. 冲突软件、HP/OMEN 服务与计划任务 ──────────────────────────────────
Add-Section "3. 冲突进程、HP/OMEN 服务与计划任务检查"
$watchProcRegex = 'omen|hp|fancontrol|hwinfo|ryzen|uxtu|afterburner|aida64|ghelper|pawn|throttle|xtu'
$hitProcs = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match $watchProcRegex } | Sort-Object ProcessName
$procSummary = @()
foreach ($p in $hitProcs) {
    $memMb = [Math]::Round($p.WorkingSet64 / 1MB, 1)
    $s = "$($p.ProcessName) (PID=$($p.Id), ${memMb}MB)"
    $procSummary += $s
    $clr = if ($p.ProcessName -match 'OmenCommandCenter|OmenCap|OmenSuperHub|OmenXHub|OmenMon|FanControl') { [ConsoleColor]::Yellow } else { [ConsoleColor]::Gray }
    Add-Report ("  [进程] " + $s) $clr
}

$watchSvcRegex = 'omen|hp|pawn|winring|ryzen|fan'
$hitSvcs = Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -match $watchSvcRegex -or $_.DisplayName -match $watchSvcRegex } | Sort-Object Name
$svcSummary = @()
foreach ($sv in $hitSvcs) {
    $s = "$($sv.Name) | State=$($sv.State) | StartMode=$($sv.StartMode) | Display=$($sv.DisplayName)"
    $svcSummary += $s
    $clr = if ($sv.Name -eq 'HPOmenCap' -and $sv.State -eq 'Running') { [ConsoleColor]::Red } elseif ($sv.Name -eq 'PawnIO') { [ConsoleColor]::Cyan } else { [ConsoleColor]::Gray }
    Add-Report ("  [服务] " + $s) $clr
}

$hitTasks = @()
try {
    Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match 'omen|axion|hp' -or $_.TaskPath -match 'hp|omen' } | ForEach-Object {
        $hitTasks += (Sanitize-Text "$($_.TaskPath)$($_.TaskName) [State=$($_.State)]")
    }
} catch {}
foreach ($tk in $hitTasks) { Add-Report ("  [任务] " + $tk) }

$diag.conflicts = [ordered]@{
    processes = $procSummary
    services  = $svcSummary
    tasks     = $hitTasks
}

# ─── 4. PawnIO 驱动与 RyzenSMU 专项深度排查 ────────────────────────────────
Add-Section "4. PawnIO 驱动、服务、模块与 pawnio_open 实测"
$pawnDllCandidates = @('C:\Program Files\PawnIO\PawnIOLib.dll')
foreach ($rk in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO')) {
    if (Test-Path $rk) {
        $p = Get-ItemProperty -Path $rk -ErrorAction SilentlyContinue
        if ($p -and $p.InstallLocation) {
            $cand = Join-Path $p.InstallLocation.Trim().Trim('"') 'PawnIOLib.dll'
            if ($pawnDllCandidates -notcontains $cand) { $pawnDllCandidates += $cand }
        }
    }
}
$foundDll = $null
foreach ($c in $pawnDllCandidates) { if (Test-Path $c) { $foundDll = $c; break } }
$pawnSvc = Get-Service -Name 'PawnIO' -ErrorAction SilentlyContinue
$pawnScQc = (& sc.exe qc PawnIO 2>&1) -join ' | '
$pawnScQuery = (& sc.exe query PawnIO 2>&1) -join ' | '

$modSearchDirs = @(
    (Join-Path $installDir 'modules'),
    (Join-Path $ScriptDir 'modules'),
    'C:\Program Files\PawnIO\modules'
)
if ($foundDll) { $modSearchDirs += (Join-Path (Split-Path -Parent $foundDll) 'modules') }
$foundMods = [ordered]@{}
foreach ($mName in @('AMDFamily17.bin', 'RyzenSMU.bin', 'IntelMSR.bin')) {
    $hit = $null
    foreach ($d in $modSearchDirs) {
        $p = Join-Path $d $mName
        if (Test-Path $p) { $hit = $p; break }
    }
    $foundMods[$mName] = if ($hit) { "$hit ($((Get-Item $hit).Length) B)" } else { 'MISSING' }
}

Add-Report ("  PawnIOLib.dll: " + $(if ($foundDll) { $foundDll } else { '未找到（未安装 PawnIO 驱动！）' })) $(if ($foundDll) { [ConsoleColor]::Green } else { [ConsoleColor]::Red })
Add-Report ("  PawnIO 内核服务: " + $(if ($pawnSvc) { "$($pawnSvc.Status) (StartType=$($pawnSvc.StartType))" } else { '服务不存在' }))
Add-Report ("  sc query PawnIO: " + $pawnScQuery)
foreach ($k in $foundMods.Keys) {
    Add-Report ("  模块 $k : " + $foundMods[$k]) $(if ($foundMods[$k] -eq 'MISSING') { [ConsoleColor]::Red } else { [ConsoleColor]::Green })
}

$pawnOpenResult = 'SKIPPED (PawnIOLib.dll missing)'
if ($foundDll) {
    try {
        Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Runtime.InteropServices;
public static class PawnDiagProbe {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibrary(string path);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int pawnio_open(out IntPtr handle);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int pawnio_close(IntPtr handle);

    public static string TestOpenAndLoad(string dllPath, string modPath) {
        IntPtr lib = LoadLibrary(dllPath);
        if (lib == IntPtr.Zero) return "LoadLibrary FAILED Win32=" + Marshal.GetLastWin32Error();
        IntPtr h;
        int hr = pawnio_open(out h);
        if (hr != 0) return string.Format("pawnio_open FAILED hr=0x{0:X8} (Win32={1})", hr, Marshal.GetLastWin32Error());
        string msg = "pawnio_open OK";
        if (!string.IsNullOrEmpty(modPath) && File.Exists(modPath)) {
            byte[] blob = File.ReadAllBytes(modPath);
            int hr2 = pawnio_load(h, blob, (UIntPtr)blob.Length);
            msg += (hr2 == 0) ? (" | pawnio_load(" + Path.GetFileName(modPath) + ") OK") : string.Format(" | pawnio_load FAILED hr=0x{0:X8}", hr2);
        } else {
            msg += " | module file missing";
        }
        pawnio_close(h);
        return msg;
    }
}
"@ -ErrorAction Stop
        $smuPath = $null
        foreach ($d in $modSearchDirs) {
            $cand = Join-Path $d 'RyzenSMU.bin'
            if (Test-Path $cand) { $smuPath = $cand; break }
        }
        $pawnOpenResult = [PawnDiagProbe]::TestOpenAndLoad($foundDll, $smuPath)
    } catch {
        $pawnOpenResult = "Probe exception: " + $_.Exception.Message
    }
}
Add-Report ("  pawnio_open/load 实测: " + $pawnOpenResult) $(if ($pawnOpenResult -like '*OK*') { [ConsoleColor]::Green } else { [ConsoleColor]::Red })

$diag.pawnIo = [ordered]@{
    dllPath    = $foundDll
    service    = if ($pawnSvc) { "$($pawnSvc.Status)/$($pawnSvc.StartType)" } else { 'NOT_FOUND' }
    scQc       = $pawnScQc
    scQuery    = $pawnScQuery
    modules    = $foundMods
    openResult = $pawnOpenResult
}

# ─── 5. HP BIOS WMI (hpqBIntM) 只读全量基线 ───────────────────────────────
Add-Section "5. HP BIOS WMI (hpqBIntM) 只读寄存器基线"
$wmiOk = Init-HpWmi
Add-Report ("  hpqBIntM 实例数: " + $script:WmiInstances.Count) $(if ($wmiOk) { [ConsoleColor]::Green } else { [ConsoleColor]::Red })

if ($wmiOk) {
    $roQueries = @(
        @{ name='GM10_FanCount'; cmd=0x00020008; typ=0x10; data=$null; out=4 },
        @{ name='GM11_Fan0Rpm';  cmd=0x00020008; typ=0x11; data=[byte[]](0,0,0,0); out=4 },
        @{ name='GM11_Fan1Rpm';  cmd=0x00020008; typ=0x11; data=[byte[]](1,0,0,0); out=4 },
        @{ name='GM2D_FanLevel'; cmd=0x00020008; typ=0x2D; data=[byte[]](0,0,0,0); out=4 },
        @{ name='GM26_MaxFan';   cmd=0x00020008; typ=0x26; data=$null; out=4 },
        @{ name='GM28_SysDesign';cmd=0x00020008; typ=0x28; data=[byte[]](0,0,0,0); out=128 },
        @{ name='GM2A_PowerTemp';cmd=0x00020008; typ=0x2A; data=[byte[]](0,0,0,0); out=128 },
        @{ name='GM21_GpuPolicy';cmd=0x00020008; typ=0x21; data=[byte[]](0,0,0,0); out=4 },
        @{ name='GM23_IrTemp';   cmd=0x00020008; typ=0x23; data=[byte[]](0,0,0,0); out=4 },
        @{ name='GM2C_Features'; cmd=0x00020008; typ=0x2C; data=[byte[]](0,0,0,0); out=128 },
        @{ name='BIOS_01_52_MUX';cmd=0x00000001; typ=0x52; data=$null; out=4 },
        @{ name='BIOS_01_04';    cmd=0x00000001; typ=0x04; data=$null; out=4 },
        @{ name='BIOS_01_0B';    cmd=0x00000001; typ=0x0B; data=$null; out=4 },
        @{ name='BIOS_01_2D';    cmd=0x00000001; typ=0x2D; data=$null; out=4 }
    )
    foreach ($q in $roQueries) {
        $r = Invoke-HpWmi $q.cmd $q.typ $q.data $q.out
        $diag.wmiBaseline[$q.name] = [ordered]@{ ok=$r.ok; rc=$r.rc; hex=$r.hex; error=$r.error }
        $clr = if ($r.ok) { [ConsoleColor]::Green } else { [ConsoleColor]::DarkYellow }
        Add-Report ("  {0,-16} ok={1,-5} rc={2,-10} data={3} {4}" -f $q.name, $r.ok, $r.rc, $r.hex, $r.error) $clr
    }
    $baseSnap = Read-FanAndPowerSnapshot
    Add-Report ("  [基线摘要] " + (Format-SnapLine $baseSnap)) White

    # 解码 MUX 与 GM28 关键位
    $muxEntry = $diag.wmiBaseline['BIOS_01_52_MUX']
    if ($muxEntry.ok -and $muxEntry.hex) {
        $muxByte = ($muxEntry.hex.Split(' '))[0]
        $muxDesc = switch ($muxByte) {
            '00' { '0 = Hybrid (混合输出)' }
            '01' { '1 = Discrete (独显直连)' }
            '02' { '2 = Optimus / Advanced Optimus' }
            '03' { '3 = UMA Only (纯核显模式！)' }
            default { "未知 ($muxByte)" }
        }
        Add-Report ("  [MUX 显卡模式] " + $muxDesc) Yellow
    }
    $gm28Entry = $diag.wmiBaseline['GM28_SysDesign']
    if ($gm28Entry.ok -and $gm28Entry.hex) {
        $hb = $gm28Entry.hex.Split(' ')
        if ($hb.Count -ge 9) {
            $b4 = [Convert]::ToInt32($hb[4], 16)
            $b7 = [Convert]::ToInt32($hb[7], 16)
            $b8 = [Convert]::ToInt32($hb[8], 16)
            Add-Report ("  [GM28 解码] byte[4]=0x{0:X2} (Bit2 Unleashed={1}) | byte[7]=0x{2:X2} | byte[8](MinTPP)={3}W" -f $b4, (($b4 -band 4) -ne 0), $b7, $b8) Yellow
        }
    }
}

# ─── 6. 受控实机控扇 + 55W 功耗墙对比测试（安全且自动恢复 BIOS 自动） ───
Add-Section "6. 控扇协议与 55W 功耗墙实机矩阵测试"
$runLive = $false
if ($ReadOnlyOnly) {
    Add-Report "  已指定 -ReadOnlyOnly，跳过写入测试。" Gray
} elseif (-not $isAdmin -or -not $wmiOk) {
    Add-Report "  缺少管理员权限或 hpqBIntM 不可用，跳过写入测试。" Red
} else {
    if ($axProcList.Count -gt 0) {
        Add-Report "  [重要提示] 检测到 AXION 正在运行！建议先从托盘完全退出 AXION，避免测试期间双程序同时写风扇。" Yellow
    }
    if ($AutoYes) {
        $runLive = $true
    } else {
        Write-Host ""
        Write-Host "  即将执行约 25 秒的安全控扇/功耗定位测试（会短暂拉高风扇 4 秒验证哪种协议生效，结束后必定恢复 BIOS 自动控扇）。" -ForegroundColor Yellow
        $ans = Read-Host "  是否执行实机控扇与功耗定位测试？[Y/n]"
        $runLive = ([string]::IsNullOrWhiteSpace($ans) -or $ans.Trim().ToUpperInvariant().StartsWith('Y'))
    }
}

if ($runLive) {
    $tests = New-Object System.Collections.ArrayList
    try {
        # Test 1: 硬件原生强冷 GM27(1) (验证硬件强冷开关本身是否起作用)
        Add-Report "  [测试 1/5] 硬件原生强冷 GM27(1) + 观察 5 秒..." Cyan
        $before1 = Read-FanAndPowerSnapshot
        $rM1 = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x31, 0x00)) 0
        Start-Sleep -Milliseconds 500
        $rK1 = Invoke-HpWmi 0x00020008 0x27 ([byte[]](0x01)) 0
        Start-Sleep -Seconds 5
        $after1 = Read-FanAndPowerSnapshot
        Add-Report ("    GM1A(FF,31,00) rc=$($rM1.rc) | GM27(01) rc=$($rK1.rc)")
        Add-Report ("    前: " + (Format-SnapLine $before1))
        Add-Report ("    后: " + (Format-SnapLine $after1)) White
        [void]$tests.Add([ordered]@{ name='T1_NativeMaxFan_GM27_1'; gm1a=$rM1.rc; gm27=$rK1.rc; before=$before1; after=$after1 })

        # 先关闭 GM27(0) 冷静 2 秒
        $null = Invoke-HpWmi 0x00020008 0x27 ([byte[]](0x00)) 0
        $null = Invoke-HpWmi 0x00020008 0x2E ([byte[]](0x00, 0x00)) 0
        Start-Sleep -Seconds 2

        # Test 2: AXION 现有路径 — GM1A 3字节 L7(0x31, FAMC=0) + 500ms + GM27(0) + GM2E(45,45)
        Add-Report "  [测试 2/5] GM1A 3字节(L7=0x31,FAMC=0) -> 500ms -> GM27(0) -> GM2E(45,45) 观察 5 秒..." Cyan
        $before2 = Read-FanAndPowerSnapshot
        $rM2 = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x31, 0x00)) 0
        Start-Sleep -Milliseconds 500
        $rK2 = Invoke-HpWmi 0x00020008 0x27 ([byte[]](0x00)) 0
        $rF2 = Invoke-HpWmi 0x00020008 0x2E ([byte[]](45, 45)) 0
        Start-Sleep -Seconds 5
        $after2 = Read-FanAndPowerSnapshot
        Add-Report ("    GM1A(FF,31,00) rc=$($rM2.rc) | GM27(00) rc=$($rK2.rc) | GM2E(45,45) rc=$($rF2.rc)")
        Add-Report ("    前: " + (Format-SnapLine $before2))
        Add-Report ("    后: " + (Format-SnapLine $after2)) White
        [void]$tests.Add([ordered]@{ name='T2_GM1A_3B_L7_GM2E_45'; gm1a=$rM2.rc; gm27=$rK2.rc; gm2e=$rF2.rc; before=$before2; after=$after2 })

        # Test 3: OSH/OXH 标准 2字节 GM1A(FF, 0x31) + 500ms + GM27(0) + GM2E(45,45)
        Add-Report "  [测试 3/5] GM1A 2字节(FF,0x31) -> 500ms -> GM27(0) -> GM2E(45,45) 观察 5 秒..." Cyan
        $null = Invoke-HpWmi 0x00020008 0x2E ([byte[]](0x00, 0x00)) 0
        Start-Sleep -Seconds 2
        $before3 = Read-FanAndPowerSnapshot
        $rM3 = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x31)) 0
        Start-Sleep -Milliseconds 500
        $rK3 = Invoke-HpWmi 0x00020008 0x27 ([byte[]](0x00)) 0
        $rF3 = Invoke-HpWmi 0x00020008 0x2E ([byte[]](45, 45)) 0
        Start-Sleep -Seconds 5
        $after3 = Read-FanAndPowerSnapshot
        Add-Report ("    GM1A(FF,31) rc=$($rM3.rc) | GM27(00) rc=$($rK3.rc) | GM2E(45,45) rc=$($rF3.rc)")
        Add-Report ("    前: " + (Format-SnapLine $before3))
        Add-Report ("    后: " + (Format-SnapLine $after3)) White
        [void]$tests.Add([ordered]@{ name='T3_GM1A_2B_L7_GM2E_45'; gm1a=$rM3.rc; gm27=$rK3.rc; gm2e=$rF3.rc; before=$before3; after=$after3 })

        # Test 4: L8 大师模式 GM1A(FF, 0x04, 0x00) + 500ms + GM2E(45,45) + 4字节 GM2E 兼容测试
        Add-Report "  [测试 4/5] GM1A(FF,0x04,0x00) -> 500ms -> GM2E(45,45) 观察 5 秒..." Cyan
        $before4 = Read-FanAndPowerSnapshot
        $rM4 = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x04, 0x00)) 0
        Start-Sleep -Milliseconds 500
        $rK4 = Invoke-HpWmi 0x00020008 0x27 ([byte[]](0x00)) 0
        $rF4 = Invoke-HpWmi 0x00020008 0x2E ([byte[]](45, 45)) 0
        Start-Sleep -Seconds 5
        $after4 = Read-FanAndPowerSnapshot
        Add-Report ("    GM1A(FF,04,00) rc=$($rM4.rc) | GM27(00) rc=$($rK4.rc) | GM2E(45,45) rc=$($rF4.rc)")
        Add-Report ("    前: " + (Format-SnapLine $before4))
        Add-Report ("    后: " + (Format-SnapLine $after4)) White
        [void]$tests.Add([ordered]@{ name='T4_GM1A_3B_L8_GM2E_45'; gm1a=$rM4.rc; gm27=$rK4.rc; gm2e=$rF4.rc; before=$before4; after=$after4 })

        # Test 5: 55W 功耗墙 GM29 写入与 5 秒保持测试（看是否被 OGH/EC 立即打回 55W）
        Add-Report "  [测试 5/5] 功耗墙 GM29(PL1=85W,PL2=85W,TPP=95W) 写入与 5 秒保持检验..." Cyan
        $rM5 = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x04, 0x00)) 0
        if (-not $rM5.ok) { $rM5 = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x31)) 0 }
        Start-Sleep -Milliseconds 1000
        $pBefore = Read-FanAndPowerSnapshot
        $rP5 = Invoke-HpWmi 0x00020008 0x29 ([byte[]](85, 85, 0xFF, 95)) 0
        Start-Sleep -Milliseconds 500
        $pAfterImm = Read-FanAndPowerSnapshot
        Start-Sleep -Seconds 5
        $pAfter5s = Read-FanAndPowerSnapshot
        Add-Report ("    GM1A rc=$($rM5.rc) | GM29(85,85,FF,95) rc=$($rP5.rc)")
        Add-Report ("    写前:   " + (Format-SnapLine $pBefore))
        Add-Report ("    写后0.5s: " + (Format-SnapLine $pAfterImm)) White
        Add-Report ("    写后5.5s: " + (Format-SnapLine $pAfter5s)) White
        [void]$tests.Add([ordered]@{ name='T5_PowerLimit_GM29_Hold'; gm1a=$rM5.rc; gm29=$rP5.rc; before=$pBefore; afterImm=$pAfterImm; after5s=$pAfter5s })
    }
    finally {
        Add-Report "  [安全恢复] 正在恢复 BIOS 自动控扇 (GM27=0, GM2E=0/0, GM1A=L2/Auto)..." Green
        $null = Invoke-HpWmi 0x00020008 0x27 ([byte[]](0x00)) 0
        $null = Invoke-HpWmi 0x00020008 0x2E ([byte[]](0x00, 0x00)) 0
        $rRes = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x30, 0x01)) 0
        if (-not $rRes.ok) { $null = Invoke-HpWmi 0x00020008 0x1A ([byte[]](0xFF, 0x30)) 0 }
        $restored = Read-FanAndPowerSnapshot
        Add-Report ("  [恢复后状态] " + (Format-SnapLine $restored)) Green
    }
    $diag.liveTests = $tests.ToArray()
}

# ─── 7. 安全导出 ACPI DSDT / SSDT 表（排除 MSDM / SLIC） ──────────────────
if (-not $SkipAcpiDump) {
    Add-Section "7. 导出 ACPI 固件表 (DSDT / SSDT，已排除密钥表)"
    try {
        Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class AcpiDumpHelper {
    private const uint ACPI = 0x41435049;
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint EnumSystemFirmwareTables(uint sig, byte[] buf, uint sz);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint sig, uint id, byte[] buf, uint sz);

    public static string[] ListTableIds() {
        uint sz = EnumSystemFirmwareTables(ACPI, null, 0);
        if (sz == 0) return new string[0];
        byte[] buf = new byte[sz];
        if (EnumSystemFirmwareTables(ACPI, buf, sz) == 0) return new string[0];
        int cnt = (int)(sz / 4);
        string[] res = new string[cnt];
        for (int i = 0; i < cnt; i++) {
            res[i] = System.Text.Encoding.ASCII.GetString(buf, i * 4, 4);
        }
        return res;
    }

    public static byte[] ReadTable(string fourCC) {
        byte[] b = System.Text.Encoding.ASCII.GetBytes(fourCC);
        uint id = BitConverter.ToUInt32(b, 0);
        uint sz = GetSystemFirmwareTable(ACPI, id, null, 0);
        if (sz == 0) return null;
        byte[] buf = new byte[sz];
        if (GetSystemFirmwareTable(ACPI, id, buf, sz) == 0) return null;
        return buf;
    }
}
"@ -ErrorAction SilentlyContinue
        $acpiDir = Join-Path $outDir 'acpi'
        New-Item -ItemType Directory -Path $acpiDir -Force | Out-Null
        $ids = [AcpiDumpHelper]::ListTableIds()
        $dumped = 0
        foreach ($tbl in @('DSDT', 'SSDT')) {
            $raw = [AcpiDumpHelper]::ReadTable($tbl)
            if ($raw -and $raw.Length -gt 36) {
                [IO.File]::WriteAllBytes((Join-Path $acpiDir ($tbl + '.aml')), $raw)
                $dumped++
            }
        }
        # 同时通过注册表 Hardware\ACPI\SSDT 抓取全部多张 SSDT（EnumSystemFirmwareTables 只返回首张 SSDT）
        $ssdtRoot = 'HKLM:\HARDWARE\ACPI\SSDT'
        if (Test-Path $ssdtRoot) {
            $idx = 0
            Get-ChildItem -Path $ssdtRoot -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
                $props = Get-ItemProperty -Path $_.PSPath -ErrorAction SilentlyContinue
                if ($props) {
                    foreach ($pr in $props.PSObject.Properties) {
                        if ($pr.Value -is [byte[]] -and $pr.Value.Length -ge 36) {
                            $sig = [Text.Encoding]::ASCII.GetString($pr.Value, 0, 4)
                            if ($sig -eq 'SSDT') {
                                $oemTbl = ([Text.Encoding]::ASCII.GetString($pr.Value, 16, 8).Trim() -replace '[^A-Za-z0-9_-]', '')
                                $idx++
                                $fn = ('{0:D2}_SSDT_{1}.aml' -f $idx, $oemTbl)
                                [IO.File]::WriteAllBytes((Join-Path $acpiDir $fn), $pr.Value)
                                $dumped++
                            }
                        }
                    }
                }
            }
        }
        Add-Report ("  已安全导出 $dumped 个 ACPI 散热/WMI 表（已自动跳过 MSDM/SLIC）") Green
    } catch {
        Add-Report ("  ACPI 导出跳过: " + $_.Exception.Message) Yellow
    }
}

# ─── 保存报告并打包 ZIP ───────────────────────────────────────────────────
Add-Section "8. 生成报告与压缩包"
$txtPath = Join-Path $outDir 'diag-report.txt'
$jsonPath = Join-Path $outDir 'diag-data.json'
[IO.File]::WriteAllLines($txtPath, $LogLines.ToArray(), (New-Object Text.UTF8Encoding($false)))
$jsonStr = $diag | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($jsonPath, $jsonStr, (New-Object Text.UTF8Encoding($false)))

$zipPath = $outDir + '.zip'
try {
    if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
    Add-Report ("  诊断报告已打包: " + $zipPath) Green
    Add-Report "  请把该 .zip 文件发回给开发者即可精确定位控扇/功耗/SMU 根因！" Green
    try { Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('/select,"' + $zipPath + '"') } catch {}
} catch {
    Add-Report ("  打包 ZIP 失败，请直接发送目录: " + $outDir + " (" + $_.Exception.Message + ")") Yellow
}
