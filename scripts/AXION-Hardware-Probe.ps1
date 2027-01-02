<#
.SYNOPSIS
    AXION 暗影精灵全系通用硬件全量只读采集工具 v2.1 (All-OMEN Universal Read-Only Hardware Probe)
    目标机型：暗影精灵全代际 (暗影精灵 4/5/6/7/8/9/10/11、OMEN 15/16/16 Pro/17/MAX/Transcend/Slim)、
              光影精灵 (Victus 15/16)、HyperX OMEN（涵盖 Intel 酷睿 / Core Ultra 与 AMD 锐龙全平台，
              以及 NVIDIA GeForce / AMD Radeon RX 全 A 平台 / Intel Arc 独显与核显机型）。

.DESCRIPTION
    100% 纯只读、零联网上传、自动隐私脱敏！
    启动时明确展示【收集范围与隐私排除清单】、【用户知情同意与免责许可协议】与【输出文件目录】，
    经用户确认同意后一次性采集 10 大类适配所需完整数据并自动生成报告文件夹与 .zip 压缩包。

.PARAMETER OutputDir
    指定输出根目录（默认：<脚本目录>\AXION-Probe-Output；若不可写则回退至桌面\AXION-Probe-Output）。

.PARAMETER PawnModulesDir
    可选，指定 PawnIO 模块目录（包含 IntelMSR.bin / AMDFamily17.bin / RyzenSMU.bin）。

.PARAMETER AcceptAgreement
    命令行非交互同意用户许可协议（交互运行时默认展示完整协议并要求输入 Y 确认）。

.PARAMETER SkipEventTest
    跳过可选的 15 秒快捷键 / OMEN 键 WMI 事件捕获。

.PARAMETER SkipAcpiDump
    跳过导出 DSDT / SSDT 固件表二进制文件（即使不跳过，也永远排除含系统激活密钥的 MSDM / SLIC 表）。

.PARAMETER OpenOutputFolder
    采集完成后在资源管理器中打开输出目录。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\AXION-Hardware-Probe.ps1
#>
param(
    [string]$OutputDir = "",
    [string]$PawnModulesDir = "",
    [switch]$AcceptAgreement,
    [switch]$SkipEventTest,
    [switch]$SkipAcpiDump,
    [switch]$OpenOutputFolder
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ProbeVersion = "2.1.1"

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Safe-Run([scriptblock]$Block, $Fallback = $null) {
    try { return & $Block } catch { return $Fallback }
}

function Convert-BytesToHex([byte[]]$Bytes, [int]$MaxLen = 128) {
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { return "" }
    $n = [Math]::Min($Bytes.Length, $MaxLen)
    return (($Bytes[0..($n - 1)] | ForEach-Object { "{0:X2}" -f $_ }) -join " ")
}

function Scrub-UserText([string]$Text) {
    if ([string]::IsNullOrEmpty($Text)) { return "" }
    $s = $Text
    if ($env:USERNAME) { $s = $s -ireplace [Regex]::Escape($env:USERNAME), "<USER>" }
    if ($env:COMPUTERNAME) { $s = $s -ireplace [Regex]::Escape($env:COMPUTERNAME), "<PC>" }
    if ($env:USERPROFILE) { $s = $s -ireplace [Regex]::Escape($env:USERPROFILE), "<USERPROFILE>" }
    return $s
}

function Scrub-PnpDeviceId([string]$PnpId) {
    if ([string]::IsNullOrWhiteSpace($PnpId)) { return "" }
    # 仅保留总线与 VEN/DEV/SUBSYS/REV 段，剥离末尾可能包含唯一序列号的实例后缀
    $parts = $PnpId.Trim() -split '\\'
    if ($parts.Count -ge 2) {
        return "$($parts[0])\$($parts[1])\<INSTANCE_REDACTED>"
    }
    return "<REDACTED>"
}

function Test-SensitiveSettingName([string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Name)) { return $true }
    return ($Name -match '(?i)(serial|uuid|guid|mac\b|mac address|asset|ct number|tracking|owner|password|passphrase|key|token|account|service tag|unique|warranty|imei|meid|iccid|certificate|credential|fingerprint|tpm)')
}

# ─── 预先读取非敏感主板号以命名输出目录 ────────────────────────
$isAdmin = Test-IsAdmin
$preBoard = Safe-Run {
    $b = Get-CimInstance Win32_BaseBoard | Select-Object -First 1
    if ($b -and $b.Product) { "$($b.Product)".Trim() } else { "UNKNOWN" }
} "UNKNOWN"
$boardSafe = ($preBoard -replace '[^A-Za-z0-9_-]', '_')
if ([string]::IsNullOrWhiteSpace($boardSafe)) { $boardSafe = "UNKNOWN" }
$ts = (Get-Date).ToString("yyyyMMdd_HHmmss")

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($scriptRoot)) { $scriptRoot = (Get-Location).Path }

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $defaultRoot = Join-Path $scriptRoot "AXION-Probe-Output"
} else {
    $defaultRoot = $OutputDir
}

# ─── 定义采集范围与用户许可协议全文 ────────────────────────────
$ScopeItems = @(
    "1. 系统与固件基础信息：主板厂商/型号(Board ID)、BIOS 版本与日期、EC 固件版本、机型名称与 SKU、内存总容量、OS 版本号与电源计划列表",
    "2. CPU 规格与混合架构拓扑：CPU 型号、核心/线程数、基准频率、大小核分级(Intel P/E/LPE 核 EfficiencyClass 或 AMD 多 CCD)、L1/L2/L3 缓存簇掩码及当前频率快照",
    "3. 显卡与显示面板拓扑：全部显卡(NVIDIA/AMD RX/Intel Arc)型号、驱动与注册表 VBIOS/显存容量、PCI VEN/DEV/SUBSYS 硬件号、NVIDIA NVML 全量只读参数(默认-最大-当前 TGP/温控阈值/频率偏移可读性)、显示器输出接口类型(eDP/HDMI/DP)、面板型号码及支持的全部刷新率列表",
    "4. ACPI 温区与电池供电状态：ACPI 温区当前读数、电池设计容量/满充容量/循环次数/当前充放电功率与交流电在线状态",
    "5. 厂商固件 WMI 接口与 BIOS 设置清单：root\wmi 下厂商/ACPI WMI 类名与方法签名；HP InstrumentedBIOS 只读设置项名称、当前值与可选枚举值（敏感标识项自动脱敏剔除）",
    "6. 暗影精灵全代际 hpqBIntM 只读命令矩阵：兼容旧代(v0/v1)与新代(v2)只读查询——系统设计数据(GM28)、风扇数量(GM10)、风扇转速(GM11 原始 RPM + GM2D 100-RPM/Victus S)、GPU 功耗策略(GM21)、机身 IR 温度(GM23)、强冷状态(GM26)、功耗墙与温区(GM2A)、特性/除尘掩码(GM2C)、硬件与热策略只读位(01/04、01/0B、01/2D)、MUX 模式(01/52)、键盘背光能力/色表/亮度(LM01/02/04) 及可选 15 秒快捷键事件监听",
    "7. PawnIO 只读 CPU 寄存器快照（仅在已安装 PawnIO 时执行 ioctl_read_msr）：Intel TjMax/封装温度/RAPL 功耗墙与锁定状态/HWP 性能范围；AMD RAPL/CPPC 能力范围与 RyzenSMU 只读温度/版本号",
    "8. 安全 ACPI 固件定义表导出：固件表头目录及 DSDT / SSDT*.aml 散热与 WMI 定义表（永久跳过含 Windows 激活密钥的 MSDM / SLIC 表）",
    "9. 本地官方 OMEN Gaming Hub / Light Studio 机型档案提取：检索已安装 OGH / Light Studio / HP SDK 包内的纯硬件参数 JSON（风扇迟滞曲线/功耗表/灯效设备描述，不含任何用户配置或账号文件）",
    "10. 全系灯效控制器 (四区/逐键 RGB/灯带 VID_103C/03F0/0951/048D) 与环境诊断：键盘/灯带 HID/USB VID/PID、HPOmenCap/SDK 组件版本、潜在冲突进程与服务清单、Windows 动态光效开关、VBS/内核隔离(HVCI)状态"
)

$ExcludedItems = @(
    "× 不采集任何唯一序列号（主板序列号、整机序列号、BIOS 序列号、硬盘序列号、电池序列号、显示器序列号均已剔除）",
    "× 不采集 Windows 产品激活密钥（严格跳过 ACPI MSDM 与 SLIC 表）",
    "× 不采集机器 UUID/GUID、网卡 MAC 地址、IP 地址、Wi-Fi 名称、地理位置或浏览器/个人文档数据",
    "× 不保留当前 Windows 用户名、计算机名或用户主目录名（统一自动替换为 <USER> / <PC> / <USERPROFILE>）",
    "× 绝不联网上传任何数据——所有生成文件 100% 仅保存在您下方确认的本地输出目录中"
)

$LicenseText = @"
【AXION 硬件信息采集工具 · 用户知情同意与免责许可协议 (v2.0)】

1. 纯只读安全承诺：
   本脚本仅执行硬件、固件与系统状态的【只读查询】操作，绝不向风扇、功耗墙、电压、显卡模式、键盘背光、
   CPU MSR 写入通道或裸 EC 端口 (0x62/0x66) 写入任何控制指令，亦不会终止任何进程或更改系统配置。

2. 本地存储与隐私自主权：
   本脚本无任何网络上传功能。采集生成的报告与压缩包仅保存在您指定的本地输出目录中。
   脚本已自动剔除序列号、UUID、MAC 地址、激活密钥及用户名等敏感信息；您在将报告发送给开发者或上传至
   GitHub Issue 前，可随时打开输出目录审阅、删改或彻底删除全部文件。

3. 权限与驱动说明：
   基础硬件信息无需管理员权限即可读取；但厂商 BIOS WMI、ACPI 表导出与 PawnIO 只读寄存器查询在 Windows
   安全模型下需要管理员权限。部分安全软件可能会对 WMI 或固件表只读查询发出提示，属正常现象。

4. 免责条款 (AS-IS)：
   本脚本按“现状 (AS-IS)”依据 MIT 许可证开源提供，不附带任何明示或默示担保。尽管脚本严格限制为只读调用，
   极少数存在固件缺陷的设备在响应标准 ACPI/WMI 查询时仍可能出现短暂延迟。继续运行即表示您已知悉上述收集
   范围与条款，并自愿在本机执行只读硬件信息采集。
"@

Safe-Run { Clear-Host }
Write-Host "==========================================================================" -ForegroundColor Cyan
Write-Host "  AXION 通用跨机型硬件全量只读采集工具 v$ProbeVersion" -ForegroundColor Cyan
Write-Host "  当前权限: $(if ($isAdmin) { '管理员 (完整采集模式)' } else { '普通用户 (受限模式：部分 BIOS WMI / ACPI / MSR 将被跳过)' })" -ForegroundColor $(if ($isAdmin) { "Green" } else { "Yellow" })
Write-Host "==========================================================================" -ForegroundColor Cyan

Write-Host "`n【一、本次采集的数据范围（共 10 类只读数据）】" -ForegroundColor White
foreach ($item in $ScopeItems) { Write-Host "  $item" -ForegroundColor Gray }

Write-Host "`n【二、隐私保护与明确排除范围】" -ForegroundColor Green
foreach ($ex in $ExcludedItems) { Write-Host "  $ex" -ForegroundColor DarkGreen }

Write-Host "`n【三、用户许可协议】" -ForegroundColor Yellow
Write-Host $LicenseText -ForegroundColor Gray

$consentMode = "CLI -AcceptAgreement"
if (-not $AcceptAgreement) {
    Write-Host "--------------------------------------------------------------------------" -ForegroundColor DarkGray
    Write-Host "是否已阅读并同意上述收集范围与用户许可协议？请输入 [Y] 同意并继续，其他任意键取消退出: " -NoNewline -ForegroundColor Yellow
    $agreeInput = Read-Host
    if ($agreeInput -notmatch '^(?i)(y|yes|agree)$') {
        Write-Host "`n已取消运行，未采集或写入任何文件。" -ForegroundColor Cyan
        exit 0
    }
    $consentMode = "Interactive User Input ($agreeInput)"
}

# ─── 交互确认输出文件目录与暗影精灵代际备注 ────────────────────
$userModelNote = ""
if (-not $AcceptAgreement -and [string]::IsNullOrWhiteSpace($OutputDir)) {
    Write-Host "`n【四、输出文件目录确认】" -ForegroundColor Cyan
    Write-Host "  默认输出根目录: $defaultRoot" -ForegroundColor White
    Write-Host "  直接按 [Enter] 使用默认目录，或输入自定义文件夹路径: " -NoNewline -ForegroundColor Yellow
    $customDir = Read-Host
    if (-not [string]::IsNullOrWhiteSpace($customDir)) {
        $defaultRoot = $customDir.Trim().Trim('"')
    }
}
if (-not $AcceptAgreement) {
    Write-Host "`n【五、机型代际备注（选填，便于建立暗影精灵全系适配库）】" -ForegroundColor Cyan
    Write-Host "  请输入机型俗称（例如：暗影精灵10 / 暗影精灵11 / 16 Pro 酷睿版 / 暗影9 Plus / 光影10，直接回车可跳过）: " -NoNewline -ForegroundColor Yellow
    $noteIn = Read-Host
    if (-not [string]::IsNullOrWhiteSpace($noteIn)) {
        $userModelNote = (Scrub-UserText $noteIn.Trim())
    }
}

try {
    New-Item -ItemType Directory -Path $defaultRoot -Force | Out-Null
} catch {
    $defaultRoot = Join-Path ([Environment]::GetFolderPath("Desktop")) "AXION-Probe-Output"
    New-Item -ItemType Directory -Path $defaultRoot -Force | Out-Null
}
$resolvedRoot = (Resolve-Path -LiteralPath $defaultRoot).Path
$bundleName = "AXION-Probe-$boardSafe-$ts"
$bundleDir  = Join-Path $resolvedRoot $bundleName
$zipPath    = Join-Path $resolvedRoot "$bundleName.zip"
New-Item -ItemType Directory -Path $bundleDir -Force | Out-Null

Write-Host "`n--------------------------------------------------------------------------" -ForegroundColor DarkGray
Write-Host "  输出根目录  : $resolvedRoot" -ForegroundColor Cyan
Write-Host "  本次报告目录: $bundleDir" -ForegroundColor Cyan
Write-Host "  打包压缩文件: $zipPath" -ForegroundColor Cyan
Write-Host "--------------------------------------------------------------------------" -ForegroundColor DarkGray

$consentUtc = (Get-Date).ToUniversalTime().ToString("o")

$report = [ordered]@{
    probeVersion    = $ProbeVersion
    timestampUtc    = $consentUtc
    isAdmin         = $isAdmin
    readOnly        = $true
    userModelNote   = $userModelNote
    outputDirectory = (Scrub-UserText $bundleDir)
    collectionScope = [ordered]@{
        includedModules = $ScopeItems
        excludedPrivacy = $ExcludedItems
    }
    userAgreement   = [ordered]@{
        accepted      = $true
        acceptedAtUtc = $consentUtc
        consentMethod = $consentMode
        license       = "MIT / Read-Only Hardware Probe Consent v2.0"
    }
    system          = [ordered]@{}
    cpu             = [ordered]@{}
    graphics        = [ordered]@{}
    thermalAndPower = [ordered]@{}
    wmiDiscovery    = [ordered]@{}
    hpWmiReadOnly   = [ordered]@{}
    hotkeyEvents    = [ordered]@{}
    pawnIoRegisters = [ordered]@{}
    acpiTables      = [ordered]@{}
    oemProfiles     = [ordered]@{}
    environment     = [ordered]@{}
}

# ─── [1/10] 系统、主板、BIOS、EC 与电源方案 ────────────────────
Write-Host "`n[1/10] 采集主板 / BIOS / EC 固件 / 机型 SKU / 电源计划..." -ForegroundColor Cyan
$bb   = Safe-Run { Get-CimInstance Win32_BaseBoard | Select-Object -First 1 }
$bios = Safe-Run { Get-CimInstance Win32_BIOS | Select-Object -First 1 }
$cs   = Safe-Run { Get-CimInstance Win32_ComputerSystem | Select-Object -First 1 }
$csp  = Safe-Run { Get-CimInstance Win32_ComputerSystemProduct | Select-Object -First 1 }
$enc  = Safe-Run { Get-CimInstance Win32_SystemEnclosure | Select-Object -First 1 }
$os   = Safe-Run { Get-CimInstance Win32_OperatingSystem | Select-Object -First 1 }

$boardProduct = if ($bb -and $bb.Product) { "$($bb.Product)".Trim() } else { "UNKNOWN" }
$ecVer = if ($bios -and $null -ne $bios.EmbeddedControllerMajorVersion -and $bios.EmbeddedControllerMajorVersion -ne 255) {
    "$($bios.EmbeddedControllerMajorVersion).$($bios.EmbeddedControllerMinorVersion)"
} else { "N/A" }

$powerPlans = Safe-Run { Scrub-UserText ((powercfg /list) -join "`n") } ""
$activePlan = Safe-Run { Scrub-UserText ((powercfg /getactivescheme) -join "") } ""
$powerOverlay = Safe-Run {
    (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes" -Name "ActiveOverlayAcPowerScheme" -ErrorAction SilentlyContinue).ActiveOverlayAcPowerScheme
} ""
$powerOverlayDc = Safe-Run {
    (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes" -Name "ActiveOverlayDcPowerScheme" -ErrorAction SilentlyContinue).ActiveOverlayDcPowerScheme
} ""

$report.system = [ordered]@{
    boardManufacturer     = if ($bb) { "$($bb.Manufacturer)".Trim() } else { "" }
    boardProduct          = $boardProduct
    boardVersion          = if ($bb) { "$($bb.Version)".Trim() } else { "" }
    biosManufacturer      = if ($bios) { "$($bios.Manufacturer)".Trim() } else { "" }
    biosVersion           = if ($bios) { "$($bios.SMBIOSBIOSVersion)".Trim() } else { "" }
    systemBiosMajorMinor  = if ($bios) { "$($bios.SystemBiosMajorVersion).$($bios.SystemBiosMinorVersion)" } else { "" }
    ecFirmwareVersion     = $ecVer
    biosReleaseDate       = if ($bios -and $bios.ReleaseDate) { $bios.ReleaseDate.ToString("yyyy-MM-dd") } else { "" }
    systemManufacturer    = if ($cs) { "$($cs.Manufacturer)".Trim() } else { "" }
    systemModel           = if ($cs) { "$($cs.Model)".Trim() } else { "" }
    systemFamily          = if ($cs) { "$($cs.SystemFamily)".Trim() } else { "" }
    systemSkuNumber       = if ($cs -and $cs.SystemSKUNumber) { "$($cs.SystemSKUNumber)".Trim() } elseif ($csp -and $csp.SKUNumber) { "$($csp.SKUNumber)".Trim() } else { "" }
    chassisTypes          = if ($enc -and $enc.ChassisTypes) { @($enc.ChassisTypes) } else { @() }
    totalMemoryGb         = if ($cs) { [Math]::Round($cs.TotalPhysicalMemory / 1GB, 1) } else { 0 }
    osCaption             = if ($os) { "$($os.Caption)".Trim() } else { "" }
    osVersion             = if ($os) { "$($os.Version)".Trim() } else { "" }
    osBuild               = if ($os) { "$($os.BuildNumber)".Trim() } else { "" }
    osArchitecture        = if ($os) { "$($os.OSArchitecture)".Trim() } else { "" }
    activePowerPlan       = $activePlan
    activePowerOverlayAc  = "$powerOverlay"
    activePowerOverlayDc  = "$powerOverlayDc"
    powerPlans            = $powerPlans
}
Write-Host "  机型: $($report.system.systemModel) (SKU: $($report.system.systemSkuNumber))"
Write-Host "  主板: $($report.system.boardManufacturer) $boardProduct (Ver: $($report.system.boardVersion)) | BIOS: $($report.system.biosVersion) | EC: $ecVer"

# ─── [2/10] CPU 完整规格、混合架构大小核与缓存拓扑 ──────────────
Write-Host "`n[2/10] 采集 CPU 规格、大小核/CCD 拓扑与性能计数器..." -ForegroundColor Cyan
$cpuObj = Safe-Run { Get-CimInstance Win32_Processor | Select-Object -First 1 }

$nativeHelpersCode = @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class AxionUniversalNative {
    // 1. CPU Topology
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int rel, IntPtr buf, ref uint len);

    public static List<Dictionary<string, object>> GetCoreTopology() {
        var list = new List<Dictionary<string, object>>();
        uint len = 0;
        GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);
        if (len == 0) return list;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try {
            if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return list;
            int offset = 0, idx = 0;
            while (offset < len) {
                IntPtr p = new IntPtr(buf.ToInt64() + offset);
                int rel = Marshal.ReadInt32(p, 0);
                int size = Marshal.ReadInt32(p, 4);
                if (rel == 0 && size >= 24) {
                    byte flags = Marshal.ReadByte(p, 8);
                    byte eff = Marshal.ReadByte(p, 9);
                    ushort grp = (ushort)Marshal.ReadInt16(p, 32);
                    ulong mask = (ulong)Marshal.ReadInt64(p, 24);
                    var d = new Dictionary<string, object>();
                    d["coreIndex"] = idx++;
                    d["efficiencyClass"] = (int)eff;
                    d["smtFlag"] = (int)flags;
                    d["group"] = (int)grp;
                    d["maskHex"] = "0x" + mask.ToString("X");
                    list.Add(d);
                }
                if (size <= 0) break;
                offset += size;
            }
        } finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    public static List<Dictionary<string, object>> GetCacheTopology() {
        var list = new List<Dictionary<string, object>>();
        uint len = 0;
        GetLogicalProcessorInformationEx(2, IntPtr.Zero, ref len);
        if (len == 0) return list;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try {
            if (!GetLogicalProcessorInformationEx(2, buf, ref len)) return list;
            int offset = 0;
            while (offset < len) {
                IntPtr p = new IntPtr(buf.ToInt64() + offset);
                int rel = Marshal.ReadInt32(p, 0);
                int size = Marshal.ReadInt32(p, 4);
                if (rel == 2 && size >= 40) {
                    byte level = Marshal.ReadByte(p, 8);
                    byte assoc = Marshal.ReadByte(p, 9);
                    ushort lineSz = (ushort)Marshal.ReadInt16(p, 10);
                    uint cacheSz = (uint)Marshal.ReadInt32(p, 12);
                    int cType = Marshal.ReadInt32(p, 16);
                    ushort grp = (ushort)Marshal.ReadInt16(p, 40);
                    ulong mask = (ulong)Marshal.ReadInt64(p, 32);
                    if (level >= 2) {
                        var d = new Dictionary<string, object>();
                        d["level"] = "L" + level;
                        d["sizeKb"] = (int)(cacheSz / 1024);
                        d["associativity"] = (int)assoc;
                        d["lineSize"] = (int)lineSz;
                        d["cacheType"] = cType;
                        d["group"] = (int)grp;
                        d["maskHex"] = "0x" + mask.ToString("X");
                        list.Add(d);
                    }
                }
                if (size <= 0) break;
                offset += size;
            }
        } finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    // 2. Display Refresh Rates Enumeration
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

    public static List<Dictionary<string, object>> GetDisplays() {
        var result = new List<Dictionary<string, object>>();
        for (uint i = 0; i < 16; i++) {
            var dd = new DISPLAY_DEVICE();
            dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
            if ((dd.StateFlags & 1) == 0) continue; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP

            var mon = new DISPLAY_DEVICE();
            mon.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            EnumDisplayDevices(dd.DeviceName, 0, ref mon, 0);

            var cur = new DEVMODE();
            cur.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            int curW = 0, curH = 0, curHz = 0;
            if (EnumDisplaySettingsEx(dd.DeviceName, -1, ref cur, 0)) {
                curW = cur.dmPelsWidth; curH = cur.dmPelsHeight; curHz = cur.dmDisplayFrequency;
            }

            var hzSet = new SortedSet<int>();
            var resSet = new SortedSet<string>();
            for (int m = 0; m < 4096; m++) {
                var dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (!EnumDisplaySettingsEx(dd.DeviceName, m, ref dm, 0)) break;
                if (dm.dmPelsWidth == curW && dm.dmPelsHeight == curH && dm.dmDisplayFrequency >= 30)
                    hzSet.Add(dm.dmDisplayFrequency);
                if (dm.dmPelsWidth >= 800)
                    resSet.Add(dm.dmPelsWidth + "x" + dm.dmPelsHeight);
            }

            // 仅保留面板硬件前缀 (例如 MONITOR\BOE0C54)，剔除后续实例号
            string panelId = "";
            if (!string.IsNullOrEmpty(mon.DeviceID)) {
                string[] sp = mon.DeviceID.Split('\\');
                panelId = sp.Length >= 2 ? (sp[0] + "\\" + sp[1]) : sp[0];
            }

            var d = new Dictionary<string, object>();
            d["displayName"] = dd.DeviceName;
            d["adapterName"] = dd.DeviceString;
            d["panelHardwareId"] = panelId;
            d["currentResolution"] = curW + "x" + curH;
            d["currentRefreshHz"] = curHz;
            d["supportedRefreshRatesAtCurrentRes"] = new List<int>(hzSet);
            d["supportedResolutionsCount"] = resSet.Count;
            result.Add(d);
        }
        return result;
    }

    // 3. Direct NVML Read-Only Probe
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlPciInfo {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string busIdLegacy;
        public uint domain;
        public uint bus;
        public uint device;
        public uint pciDeviceId;
        public uint pciSubSystemId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string busId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlClockOffset {
        public uint version;
        public int type;
        public int pstate;
        public int clockOffsetMHz;
        public int minClockOffsetMHz;
        public int maxClockOffsetMHz;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlShutdown();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlSystemGetDriverVersion(StringBuilder ver, uint len);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetCount_v2(out uint cnt);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint idx, out IntPtr dev);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetVbiosVersion(IntPtr dev, StringBuilder ver, uint len);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetPciInfo_v3(IntPtr dev, out NvmlPciInfo pci);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint temp);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetTemperatureThreshold(IntPtr dev, int threshType, out uint temp);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr dev, out uint mw);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr dev, out uint mw);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr dev, out uint minMw, out uint maxMw);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetClockInfo(IntPtr dev, int type, out uint mhz);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetMaxClockInfo(IntPtr dev, int type, out uint mhz);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetPerformanceState(IntPtr dev, out uint pstate);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetClockOffsets(IntPtr dev, ref NvmlClockOffset info);

    public static List<Dictionary<string, object>> ProbeNvml() {
        var list = new List<Dictionary<string, object>>();
        try {
            if (nvmlInit_v2() != 0) return list;
            try {
                var drv = new StringBuilder(64);
                nvmlSystemGetDriverVersion(drv, 64);
                uint cnt = 0;
                if (nvmlDeviceGetCount_v2(out cnt) != 0) return list;
                uint verV1 = (uint)(Marshal.SizeOf(typeof(NvmlClockOffset)) | (1 << 24));
                for (uint i = 0; i < cnt; i++) {
                    IntPtr dev;
                    if (nvmlDeviceGetHandleByIndex_v2(i, out dev) != 0 || dev == IntPtr.Zero) continue;
                    var d = new Dictionary<string, object>();
                    d["index"] = (int)i;
                    d["driverVersion"] = drv.ToString();
                    var nm = new StringBuilder(128);
                    if (nvmlDeviceGetName(dev, nm, 128) == 0) d["name"] = nm.ToString();
                    var vb = new StringBuilder(64);
                    if (nvmlDeviceGetVbiosVersion(dev, vb, 64) == 0) d["vbiosVersion"] = vb.ToString();
                    NvmlPciInfo pci;
                    if (nvmlDeviceGetPciInfo_v3(dev, out pci) == 0) {
                        d["pciDeviceIdHex"] = "0x" + pci.pciDeviceId.ToString("X8");
                        d["pciSubSystemIdHex"] = "0x" + pci.pciSubSystemId.ToString("X8");
                    }
                    uint v, v2;
                    if (nvmlDeviceGetTemperature(dev, 0, out v) == 0) d["tempC"] = (int)v;
                    if (nvmlDeviceGetTemperatureThreshold(dev, 0, out v) == 0) d["shutdownTempC"] = (int)v;
                    if (nvmlDeviceGetTemperatureThreshold(dev, 1, out v) == 0) d["slowdownTempC"] = (int)v;
                    if (nvmlDeviceGetTemperatureThreshold(dev, 3, out v) == 0) d["gpuMaxTempC"] = (int)v;
                    if (nvmlDeviceGetPowerUsage(dev, out v) == 0) d["powerDrawW"] = Math.Round(v / 1000.0, 1);
                    if (nvmlDeviceGetDefaultLimitSafe(dev, out v)) d["defaultPowerLimitW"] = Math.Round(v / 1000.0, 1);
                    if (nvmlDeviceGetEnforcedPowerLimit(dev, out v) == 0) d["enforcedPowerLimitW"] = Math.Round(v / 1000.0, 1);
                    if (nvmlDeviceGetPowerManagementLimitConstraints(dev, out v, out v2) == 0) {
                        d["minPowerLimitW"] = Math.Round(v / 1000.0, 1);
                        d["maxPowerLimitW"] = Math.Round(v2 / 1000.0, 1);
                    }
                    if (nvmlDeviceGetClockInfo(dev, 0, out v) == 0) d["coreClockMhz"] = (int)v;
                    if (nvmlDeviceGetClockInfo(dev, 2, out v) == 0) d["memClockMhz"] = (int)v;
                    if (nvmlDeviceGetMaxClockInfo(dev, 0, out v) == 0) d["maxCoreClockMhz"] = (int)v;
                    if (nvmlDeviceGetMaxClockInfo(dev, 2, out v) == 0) d["maxMemClockMhz"] = (int)v;
                    if (nvmlDeviceGetPerformanceState(dev, out v) == 0) d["pState"] = "P" + v;

                    var co = new NvmlClockOffset { version = verV1, type = 0, pstate = 0 };
                    int rcCore = nvmlDeviceGetClockOffsets(dev, ref co);
                    d["clockOffsetCoreReadRc"] = rcCore;
                    if (rcCore == 0) {
                        d["coreOffsetMhz"] = co.clockOffsetMHz;
                        d["coreOffsetMinMhz"] = co.minClockOffsetMHz;
                        d["coreOffsetMaxMhz"] = co.maxClockOffsetMHz;
                    }
                    var mo = new NvmlClockOffset { version = verV1, type = 2, pstate = 0 };
                    int rcMem = nvmlDeviceGetClockOffsets(dev, ref mo);
                    d["clockOffsetMemReadRc"] = rcMem;
                    if (rcMem == 0) {
                        d["memOffsetMhz"] = mo.clockOffsetMHz;
                        d["memOffsetMinMhz"] = mo.minClockOffsetMHz;
                        d["memOffsetMaxMhz"] = mo.maxClockOffsetMHz;
                    }
                    list.Add(d);
                }
            } finally { nvmlShutdown(); }
        } catch { }
        return list;
    }

    private static bool nvmlDeviceGetDefaultLimitSafe(IntPtr dev, out uint mw) {
        mw = 0;
        try { return nvmlDeviceGetPowerManagementDefaultLimit(dev, out mw) == 0; } catch { return false; }
    }

    // 4. Standard Win32 User-Mode ACPI Table Enumeration & Safe Export (Excludes MSDM/SLIC license tables!)
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint EnumSystemFirmwareTables(uint provider, IntPtr buf, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, byte[] buf, uint size);

    private const uint ProviderACPI = 0x41435049; // 'ACPI'

    public static List<Dictionary<string, object>> ProbeAcpiTables(string exportDir, bool allowExport) {
        var list = new List<Dictionary<string, object>>();
        uint needed = EnumSystemFirmwareTables(ProviderACPI, IntPtr.Zero, 0);
        var rawIds = new List<uint>();
        if (needed > 0 && needed % 4 == 0) {
            IntPtr buf = Marshal.AllocHGlobal((int)needed);
            try {
                uint got = EnumSystemFirmwareTables(ProviderACPI, buf, needed);
                int count = (int)(got / 4);
                for (int i = 0; i < count; i++) rawIds.Add((uint)Marshal.ReadInt32(buf, i * 4));
            } finally { Marshal.FreeHGlobal(buf); }
        }
        // DSDT 由 FADT 引用，通常不在 XSDT 顶层枚举列表中，但 GetSystemFirmwareTable('ACPI', 'DSDT') 可直接读取！
        uint dsdtId = BitConverter.ToUInt32(Encoding.ASCII.GetBytes("DSDT"), 0);
        if (!rawIds.Contains(dsdtId)) rawIds.Insert(0, dsdtId);

        var sigCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (uint id in rawIds) {
            string s = Encoding.ASCII.GetString(BitConverter.GetBytes(id)).Trim('\0');
            sigCounts[s] = sigCounts.ContainsKey(s) ? (sigCounts[s] + 1) : 1;
        }

        var seenIds = new HashSet<uint>();
        foreach (uint tid in rawIds) {
            if (!seenIds.Add(tid)) continue;
            byte[] sigBytes = BitConverter.GetBytes(tid);
            string sig = Encoding.ASCII.GetString(sigBytes).Trim('\0');

            // 严格跳过包含 Windows OEM 激活密钥的敏感表！
            bool isLicenseTable = string.Equals(sig, "MSDM", StringComparison.OrdinalIgnoreCase)
                               || string.Equals(sig, "SLIC", StringComparison.OrdinalIgnoreCase);
            if (isLicenseTable) {
                var skipped = new Dictionary<string, object>();
                skipped["signature"] = sig;
                skipped["instancesInXsdt"] = sigCounts[sig];
                skipped["redactedReason"] = "Skipped to protect Windows OEM license key";
                list.Add(skipped);
                continue;
            }

            uint tSize = GetSystemFirmwareTable(ProviderACPI, tid, null, 0);
            if (tSize == 0 || tSize > 16 * 1024 * 1024) continue;
            byte[] data = new byte[tSize];
            if (GetSystemFirmwareTable(ProviderACPI, tid, data, tSize) != tSize) continue;

            string oemId = tSize >= 16 ? Encoding.ASCII.GetString(data, 10, 6).Trim('\0', ' ') : "";
            string oemTableId = tSize >= 24 ? Encoding.ASCII.GetString(data, 16, 8).Trim('\0', ' ') : "";
            uint oemRev = tSize >= 28 ? BitConverter.ToUInt32(data, 24) : 0;
            string creatorId = tSize >= 32 ? Encoding.ASCII.GetString(data, 28, 4).Trim('\0', ' ') : "";

            var entry = new Dictionary<string, object>();
            entry["signature"] = sig;
            entry["instancesInXsdt"] = sigCounts[sig];
            entry["lengthBytes"] = (int)tSize;
            entry["oemId"] = oemId;
            entry["oemTableId"] = oemTableId;
            entry["oemRevision"] = "0x" + oemRev.ToString("X8");
            entry["creatorId"] = creatorId;

            bool shouldSave = allowExport && !string.IsNullOrEmpty(exportDir) &&
                (string.Equals(sig, "DSDT", StringComparison.OrdinalIgnoreCase)
              || string.Equals(sig, "ECDT", StringComparison.OrdinalIgnoreCase));
            if (shouldSave) {
                string safeTag = sig.ToUpperInvariant() + "_win32";
                string outPath = Path.Combine(exportDir, safeTag + ".aml");
                if (!File.Exists(outPath)) File.WriteAllBytes(outPath, data);
                entry["exportedFile"] = Path.GetFileName(outPath);
            }
            list.Add(entry);
        }
        return list;
    }
}
"@

Add-Type -TypeDefinition $nativeHelpersCode -Language CSharp -ErrorAction Stop

$coresList = [AxionUniversalNative]::GetCoreTopology()
$cacheList = [AxionUniversalNative]::GetCacheTopology()
$effSummary = [ordered]@{}
foreach ($c in $coresList) {
    $k = "efficiencyClass_" + $c["efficiencyClass"]
    if (-not $effSummary.Contains($k)) { $effSummary[$k] = 0 }
    $effSummary[$k]++
}
$perfSnap = Safe-Run {
    $samples = (Get-Counter -Counter "\Processor Information(_Total)\Processor Frequency","\Processor Information(_Total)\% Processor Performance","\Processor Information(_Total)\% Processor Utility" -ErrorAction Stop).CounterSamples
    $o = [ordered]@{}
    foreach ($s in $samples) {
        $leaf = ($s.Path -split '\\')[-1]
        $o[$leaf] = [Math]::Round($s.CookedValue, 2)
    }
    $o
} ([ordered]@{})

$report.cpu = [ordered]@{
    name                 = if ($cpuObj) { "$($cpuObj.Name)".Trim() } else { "" }
    manufacturer         = if ($cpuObj) { "$($cpuObj.Manufacturer)".Trim() } else { "" }
    caption              = if ($cpuObj) { "$($cpuObj.Caption)".Trim() } else { "" }
    cpuidSignature       = if ($cpuObj) { "$($cpuObj.ProcessorId)".Trim() } else { "" }
    physicalCores        = if ($cpuObj) { [int]$cpuObj.NumberOfCores } else { 0 }
    logicalProcessors    = if ($cpuObj) { [int]$cpuObj.NumberOfLogicalProcessors } else { 0 }
    baseClockMhz         = if ($cpuObj) { [int]$cpuObj.MaxClockSpeed } else { 0 }
    currentClockMhz      = if ($cpuObj) { [int]$cpuObj.CurrentClockSpeed } else { 0 }
    l2CacheKb            = if ($cpuObj) { [int]$cpuObj.L2CacheSize } else { 0 }
    l3CacheKb            = if ($cpuObj) { [int]$cpuObj.L3CacheSize } else { 0 }
    isHybridArchitecture = ($effSummary.Keys.Count -gt 1)
    coresByEffClass      = $effSummary
    performanceCounters  = $perfSnap
    cacheClusters        = $cacheList
    coreMasks            = $coresList
}
Write-Host "  CPU : $($report.cpu.name) ($($report.cpu.physicalCores)C/$($report.cpu.logicalProcessors)T, Base=$($report.cpu.baseClockMhz) MHz, Hybrid=$($report.cpu.isHybridArchitecture))"
Write-Host "  分级: $(($effSummary.Keys | ForEach-Object { "$_=$($effSummary[$_])" }) -join ', ') | L2/L3 簇记录: $($cacheList.Count)"

# ─── [3/10] 显卡、NVML 全量遥测与多屏刷新率枚举 ────────────────
Write-Host "`n[3/10] 采集显卡、NVML VBIOS/TGP/偏移区间与多屏刷新率..." -ForegroundColor Cyan
$videoCtrls = @(Safe-Run {
    Get-CimInstance Win32_VideoController | ForEach-Object {
        [ordered]@{
            name                 = "$($_.Name)".Trim()
            vendor               = "$($_.AdapterCompatibility)".Trim()
            driverVersion        = "$($_.DriverVersion)".Trim()
            driverDate           = if ($_.DriverDate) { $_.DriverDate.ToString("yyyy-MM-dd") } else { "" }
            pnpHardwareId        = (Scrub-PnpDeviceId $_.PNPDeviceID)
            currentRefreshRateHz = $_.CurrentRefreshRate
            minRefreshRateHz     = $_.MinRefreshRate
            maxRefreshRateHz     = $_.MaxRefreshRate
            videoMode            = "$($_.VideoModeDescription)".Trim()
        }
    }
} @())

$nvmlDevices = [AxionUniversalNative]::ProbeNvml()
$displays    = [AxionUniversalNative]::GetDisplays()

$monitorConns = @(Safe-Run {
    Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorConnectionParams -ErrorAction SilentlyContinue | ForEach-Object {
        [ordered]@{
            active                = [bool]$_.Active
            videoOutputTechnology = [int64]$_.VideoOutputTechnology
        }
    }
} @())

$monitorIds = @(Safe-Run {
    Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorID -ErrorAction SilentlyContinue | ForEach-Object {
        $mfg  = if ($_.ManufacturerName) { ([char[]]($_.ManufacturerName | Where-Object { $_ -gt 0 })) -join "" } else { "" }
        $prod = if ($_.ProductCodeID) { ([char[]]($_.ProductCodeID | Where-Object { $_ -gt 0 })) -join "" } else { "" }
        $name = if ($_.UserFriendlyName) { ([char[]]($_.UserFriendlyName | Where-Object { $_ -gt 0 })) -join "" } else { "" }
        [ordered]@{
            manufacturer  = $mfg
            productCodeId = $prod
            friendlyName  = $name
            yearOfMfg     = $_.YearOfManufacture
        }
    }
} @())

$regGpuAdapters = @(Safe-Run {
    $clsPath = "HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"
    Get-ChildItem -Path $clsPath -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\d{4}$' } | ForEach-Object {
        $p = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
        if ($p -and $p.DriverDesc) {
            $vramBytes = $p."HardwareInformation.qwMemorySize"
            $biosStr = $p."HardwareInformation.BiosString"
            if ($biosStr -is [byte[]]) { $biosStr = ([System.Text.Encoding]::ASCII.GetString($biosStr)).Trim([char]0) }
            [ordered]@{
                slot              = $_.PSChildName
                driverDesc        = "$($p.DriverDesc)".Trim()
                matchingDeviceId  = "$($p.MatchingDeviceId)".Trim()
                driverVersion     = "$($p.DriverVersion)".Trim()
                vramMb            = if ($vramBytes) { [Math]::Round([uint64]$vramBytes / 1MB, 0) } else { $null }
                vbiosString       = "$biosStr".Trim()
                hasAmdPowerPlay   = ($null -ne $p.PP_PhmSoftPowerPlayTable)
            }
        }
    }
} @())

$report.graphics = [ordered]@{
    videoControllers   = $videoCtrls
    registryAdapters   = $regGpuAdapters
    nvmlGpus           = $nvmlDevices
    displays           = $displays
    monitorOutputs     = $monitorConns
    monitorPanelModels = $monitorIds
}
foreach ($nv in $nvmlDevices) {
    Write-Host "  NVML: $($nv['name']) | VBIOS=$($nv['vbiosVersion']) | Subsys=$($nv['pciSubSystemIdHex']) | TGP Default=$($nv['defaultPowerLimitW'])W / Max=$($nv['maxPowerLimitW'])W / Cur=$($nv['enforcedPowerLimitW'])W | OC_RC=$($nv['clockOffsetCoreReadRc'])"
}
foreach ($dp in $displays) {
    Write-Host "  屏幕: $($dp['panelHardwareId']) | $($dp['currentResolution'])@$($dp['currentRefreshHz'])Hz | 支持刷新率: $(($dp['supportedRefreshRatesAtCurrentRes']) -join '/') Hz"
}

# ─── [4/10] ACPI 温区与电池健康度 / 供电状态 ───────────────────
Write-Host "`n[4/10] 采集 ACPI 温区与电池容量/供电状态..." -ForegroundColor Cyan
$tzList = @(Safe-Run {
    Get-CimInstance -Namespace root\wmi -ClassName MSAcpi_ThermalZoneTemperature -ErrorAction Stop | ForEach-Object {
        $c = [Math]::Round(($_.CurrentTemperature / 10.0) - 273.15, 1)
        [ordered]@{
            zoneName = (Scrub-PnpDeviceId $_.InstanceName)
            tempC    = $c
        }
    }
} @())

$batStatic = Safe-Run { Get-CimInstance -Namespace root\wmi -ClassName BatteryStaticData -ErrorAction Stop | Select-Object -First 1 }
$batFull   = Safe-Run { Get-CimInstance -Namespace root\wmi -ClassName BatteryFullChargedCapacity -ErrorAction Stop | Select-Object -First 1 }
$batStat   = Safe-Run { Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus -ErrorAction Stop | Select-Object -First 1 }
$batCycle  = Safe-Run { Get-CimInstance -Namespace root\wmi -ClassName BatteryCycleCount -ErrorAction Stop | Select-Object -First 1 }

$report.thermalAndPower = [ordered]@{
    acpiThermalZones = $tzList
    battery          = [ordered]@{
        designedCapacityMwh    = if ($batStatic) { $batStatic.DesignedCapacity } else { $null }
        fullChargedCapacityMwh = if ($batFull) { $batFull.FullChargedCapacity } else { $null }
        cycleCount             = if ($batCycle) { $batCycle.CycleCount } else { $null }
        powerOnline            = if ($batStat) { [bool]$batStat.PowerOnline } else { $null }
        charging               = if ($batStat) { [bool]$batStat.Charging } else { $null }
        discharging            = if ($batStat) { [bool]$batStat.Discharging } else { $null }
        remainingCapacityMwh   = if ($batStat) { $batStat.RemainingCapacity } else { $null }
        voltageMv              = if ($batStat) { $batStat.Voltage } else { $null }
        chargeRateMw           = if ($batStat) { $batStat.ChargeRate } else { $null }
        dischargeRateMw        = if ($batStat) { $batStat.DischargeRate } else { $null }
    }
}
Write-Host "  ACPI 温区数: $($tzList.Count) | 电池满充/设计: $($report.thermalAndPower.battery.fullChargedCapacityMwh) / $($report.thermalAndPower.battery.designedCapacityMwh) mWh | AC在线: $($report.thermalAndPower.battery.powerOnline)"

# ─── [5/10] 厂商 WMI 类全景扫描与 HP InstrumentedBIOS 设置枚举 ──
Write-Host "`n[5/10] 扫描厂商 WMI 接口与 BIOS 只读设置项..." -ForegroundColor Cyan
$oemClasses = @(Safe-Run {
    Get-CimClass -Namespace root\wmi -ErrorAction Stop | Where-Object {
        $_.CimClassName -match '^(?i)(hpq|HP_|Omen|Victus|LENOVO|ASUS|MSI|MicroStar|Acer|Predator|Dell|AWCC|Alienware|Thunderobot|Mechrevo|Xiaomi|Huawei)'
    } | Sort-Object CimClassName | ForEach-Object {
        [ordered]@{
            className  = $_.CimClassName
            methods    = @($_.CimClassMethods | ForEach-Object { $_.Name })
            properties = @($_.CimClassProperties | Where-Object { $_.Name -notmatch '^(SECURITY_DESCRIPTOR|TIME_CREATED)$' } | ForEach-Object { "$($_.Name):$($_.CimType)" })
        }
    }
} @())

$hpBiosSettings = @()
$hpBiosError = ""
try {
    $hpBiosItems = Get-CimInstance -Namespace "root\HP\InstrumentedBIOS" -ClassName "HP_BIOSSetting" -ErrorAction Stop
    foreach ($it in $hpBiosItems) {
        $nm = "$($it.Name)".Trim()
        if ([string]::IsNullOrWhiteSpace($nm)) { continue }
        if (Test-SensitiveSettingName $nm) {
            $hpBiosSettings += [ordered]@{ name = $nm; currentValue = "<REDACTED_SENSITIVE>"; possibleValues = @() }
            continue
        }
        $curVal = if ($null -ne $it.CurrentValue -and "$($it.CurrentValue)" -ne "") { "$($it.CurrentValue)" } else { "$($it.Value)" }
        $poss = @()
        if ($it.PSObject.Properties["SupportedValues"] -and $it.SupportedValues) { $poss = @($it.SupportedValues) }
        elseif ($it.PSObject.Properties["PossibleValues"] -and $it.PossibleValues) { $poss = @($it.PossibleValues) }
        $hpBiosSettings += [ordered]@{
            name           = $nm
            currentValue   = (Scrub-UserText $curVal)
            isReadOnly     = if ($null -ne $it.IsReadOnly) { [bool]$it.IsReadOnly } else { $null }
            requiresPass   = if ($null -ne $it.RequiresPhysicalPresence) { [bool]$it.RequiresPhysicalPresence } else { $null }
            possibleValues = $poss
        }
    }
} catch {
    $hpBiosError = $_.Exception.Message
}

$report.wmiDiscovery = [ordered]@{
    rootWmiVendorClasses = $oemClasses
    hpInstrumentedBios   = [ordered]@{
        count    = $hpBiosSettings.Count
        error    = $hpBiosError
        settings = $hpBiosSettings
    }
}
Write-Host "  root\wmi 厂商类数量: $($oemClasses.Count) | HP_BIOSSetting 读取项: $($hpBiosSettings.Count)"

# ─── [6/10] HP hpqBIntM 全套只读命令矩阵 + 可选快捷键事件 ───────
Write-Host "`n[6/10] 探测 HP hpqBIntM 只读命令矩阵..." -ForegroundColor Cyan
function Invoke-HpWmiRead([object]$Inst, [object]$Scope, [uint32]$Cmd, [uint32]$CmdType, [byte[]]$Data, [int]$OutSize) {
    $res = [ordered]@{
        cmd     = ("0x{0:X8}" -f $Cmd)
        cmdType = ("0x{0:X2}" -f $CmdType)
        outSize = $OutSize
        ok      = $false
        rc      = $null
        hex     = ""
        bytes   = @()
        error   = ""
    }
    try {
        $inClass = New-Object System.Management.ManagementClass($Scope, (New-Object System.Management.ManagementPath("hpqBDataIn")), $null)
        $inData = $inClass.CreateInstance()
        $inData["Sign"] = [byte[]]@(0x53, 0x45, 0x43, 0x55)
        $inData["Command"] = $Cmd
        $inData["CommandType"] = $CmdType
        if ($null -ne $Data -and $Data.Length -gt 0) {
            $inData["hpqBData"] = $Data
            $inData["Size"] = [uint32]$Data.Length
        } else {
            $inData["Size"] = [uint32]0
        }
        $methodName = "hpqBIOSInt$OutSize"
        $inParams = $Inst.GetMethodParameters($methodName)
        $inParams["InData"] = $inData
        $outParams = $Inst.InvokeMethod($methodName, $inParams, $null)
        $outData = $outParams["OutData"]
        $rc = [uint32]$outData["rwReturnCode"]
        $res.rc = ("0x{0:X}" -f $rc)
        if ($rc -eq 0) {
            $res.ok = $true
            if ($OutSize -gt 0 -and $null -ne $outData["Data"]) {
                [byte[]]$b = $outData["Data"]
                $res.bytes = @($b)
                $res.hex = Convert-BytesToHex $b 64
            }
        }
    } catch {
        $res.error = $_.Exception.Message
    }
    return $res
}

if (-not $isAdmin) {
    $report.hpWmiReadOnly = [ordered]@{ skipped = $true; reason = "需要管理员权限" }
    $report.hotkeyEvents  = [ordered]@{ skipped = $true; reason = "需要管理员权限" }
} else {
    $wmiScope = $null
    try {
        $wmiScope = New-Object System.Management.ManagementScope("root\wmi")
        $wmiScope.Connect()
        $searcher = New-Object System.Management.ManagementObjectSearcher($wmiScope, (New-Object System.Management.ObjectQuery("SELECT * FROM hpqBIntM")))
        $inst = $null
        foreach ($mo in $searcher.Get()) { $inst = $mo; break }
        if ($null -eq $inst) {
            $report.hpWmiReadOnly = [ordered]@{ available = $false; reason = "未找到 hpqBIntM 实例（可能非 HP 机型）" }
        } else {
            $rd04 = Invoke-HpWmiRead $inst $wmiScope 0x00000001 0x04 (New-Object byte[] 4) 4
            $rd0B = Invoke-HpWmiRead $inst $wmiScope 0x00000001 0x0B (New-Object byte[] 4) 4
            $rd2D = Invoke-HpWmiRead $inst $wmiScope 0x00000001 0x2D (New-Object byte[] 4) 4
            $muxR = Invoke-HpWmiRead $inst $wmiScope 0x00000001 0x52 ([byte[]]@()) 4
            $gm10 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x10 (New-Object byte[] 4) 4
            $fan0 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x11 ([byte[]]@(0, 0, 0, 0)) 4
            $fan1 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x11 ([byte[]]@(1, 0, 0, 0)) 4
            $fan2 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x11 ([byte[]]@(2, 0, 0, 0)) 4
            $gm12 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x12 (New-Object byte[] 4) 4
            $gm2D = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x2D (New-Object byte[] 4) 4
            $gm21 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x21 (New-Object byte[] 4) 4
            $gm23 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x23 (New-Object byte[] 4) 4
            $gm26 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x26 ([byte[]]@()) 4
            $gm28 = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x28 (New-Object byte[] 4) 128
            $gm2A = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x2A (New-Object byte[] 4) 128
            $gm2C = Invoke-HpWmiRead $inst $wmiScope 0x00020008 0x2C (New-Object byte[] 4) 128
            $lm01 = Invoke-HpWmiRead $inst $wmiScope 0x00020009 0x01 (New-Object byte[] 4) 4
            $lm02 = Invoke-HpWmiRead $inst $wmiScope 0x00020009 0x02 ([byte[]]@(0)) 128
            $lm04 = Invoke-HpWmiRead $inst $wmiScope 0x00020009 0x04 (New-Object byte[] 4) 4

            $parsed = [ordered]@{}
            if ($rd04.ok -and $rd04.bytes.Count -ge 1) { $parsed.read04_hwFlagsHex = $rd04.hex }
            if ($rd0B.ok -and $rd0B.bytes.Count -ge 1) { $parsed.read0B_legacyThermalPolicy = [int]$rd0B.bytes[0] }
            if ($rd2D.ok -and $rd2D.bytes.Count -ge 1) { $parsed.read2D_thermalProfileByte = ("0x{0:X2}" -f $rd2D.bytes[0]) }
            if ($gm10.ok -and $gm10.bytes.Count -ge 1) { $parsed.gm10_fanCount = [int]$gm10.bytes[0] }
            if ($fan0.ok -and $fan0.bytes.Count -ge 4) { $parsed.fan0Rpm = (([int]$fan0.bytes[2] -shl 8) -bor [int]$fan0.bytes[3]) }
            if ($fan1.ok -and $fan1.bytes.Count -ge 4) { $parsed.fan1Rpm = (([int]$fan1.bytes[2] -shl 8) -bor [int]$fan1.bytes[3]) }
            if ($fan2.ok -and $fan2.bytes.Count -ge 4) { $parsed.fan2Rpm = (([int]$fan2.bytes[2] -shl 8) -bor [int]$fan2.bytes[3]) }
            if ($gm12.ok -and $gm12.bytes.Count -ge 1) { $parsed.gm12_fanModeByte = ("0x{0:X2}" -f $gm12.bytes[0]) }
            if ($gm2D.ok -and $gm2D.bytes.Count -ge 2) {
                $parsed.gm2D_fan0Level100Rpm = [int]$gm2D.bytes[0]
                $parsed.gm2D_fan1Level100Rpm = [int]$gm2D.bytes[1]
            }
            if ($gm21.ok -and $gm21.bytes.Count -ge 4) {
                $parsed.gm21_ctgp   = ($gm21.bytes[0] -ne 0)
                $parsed.gm21_ppab   = ($gm21.bytes[1] -ne 0)
                $parsed.gm21_dstate = [int]$gm21.bytes[2]
                $parsed.gm21_gpst   = [int]$gm21.bytes[3]
            }
            if ($gm23.ok -and $gm23.bytes.Count -ge 1) { $parsed.gm23_irTempC = [int]$gm23.bytes[0] }
            if ($gm26.ok -and $gm26.bytes.Count -ge 1) { $parsed.gm26_maxFan = ($gm26.bytes[0] -ne 0) }
            if ($gm28.ok -and $gm28.bytes.Count -ge 4) {
                $parsed.gm28_thermalPolicyVer = [int]$gm28.bytes[0]
                $parsed.gm28_designHexHead    = Convert-BytesToHex $gm28.bytes 16
            }
            if ($gm2A.ok -and $gm2A.bytes.Count -ge 8) {
                $parsed.gm2A_rtmpC    = [int]$gm2A.bytes[0]
                $parsed.gm2A_ofptW    = [int]$gm2A.bytes[2]
                $parsed.gm2A_osptPl2W = [int]$gm2A.bytes[3]
                $parsed.gm2A_osplPl1W = [int]$gm2A.bytes[4]
                $parsed.gm2A_atppW    = [int]$gm2A.bytes[7]
            }
            if ($gm2C.ok -and $gm2C.bytes.Count -ge 9) { $parsed.gm2C_cleanCreekMask = ("0x{0:X2}" -f $gm2C.bytes[8]) }
            if ($muxR.ok -and $muxR.bytes.Count -ge 1) { $parsed.graphicsModeByte = [int]$muxR.bytes[0] }
            if ($lm01.ok -and $lm01.bytes.Count -ge 1) { $parsed.lm01_lightingTypeByte = ("0x{0:X2}" -f $lm01.bytes[0]) }
            if ($lm04.ok -and $lm04.bytes.Count -ge 1) { $parsed.lm04_brightnessByte = ("0x{0:X2}" -f $lm04.bytes[0]) }

            foreach ($x in @($rd04, $rd0B, $rd2D, $muxR, $gm10, $fan0, $fan1, $fan2, $gm12, $gm2D, $gm21, $gm23, $gm26, $gm28, $gm2A, $gm2C, $lm01, $lm02, $lm04)) {
                $x.Remove("bytes")
            }

            $report.hpWmiReadOnly = [ordered]@{
                available = $true
                parsed    = $parsed
                raw       = [ordered]@{
                    hwFlags_01_04     = $rd04
                    thermPol_01_0B    = $rd0B
                    thermProf_01_2D   = $rd2D
                    muxRead_01_52     = $muxR
                    fanCount_GM10     = $gm10
                    fan0_GM11         = $fan0
                    fan1_GM11         = $fan1
                    fan2_GM11         = $fan2
                    fanMode_GM12      = $gm12
                    fanLevel_GM2D     = $gm2D
                    gpuPolicy_GM21    = $gm21
                    irTemp_GM23       = $gm23
                    maxFan_GM26       = $gm26
                    sysDesign_GM28    = $gm28
                    power_GM2A        = $gm2A
                    feature_GM2C      = $gm2C
                    lightType_LM01    = $lm01
                    lightTable_LM02   = $lm02
                    lightState_LM04   = $lm04
                }
            }
            Write-Host "  风扇: Count=$($parsed.gm10_fanCount) | Fan0=$($parsed.fan0Rpm) RPM | Fan1=$($parsed.fan1Rpm) RPM | Level=$($parsed.gm2D_fan0Level100Rpm)/$($parsed.gm2D_fan1Level100Rpm)"
            Write-Host "  功耗: RTMP=$($parsed.gm2A_rtmpC)°C | PL1=$($parsed.gm2A_osplPl1W)W | PL2=$($parsed.gm2A_osptPl2W)W | ATPP=$($parsed.gm2A_atppW)W | IR=$($parsed.gm23_irTempC)°C"
            Write-Host "  灯效: LM01=$($parsed.lm01_lightingTypeByte) | LM04=$($parsed.lm04_brightnessByte) | LM02_OK=$($lm02.ok)"
        }
    } catch {
        $report.hpWmiReadOnly = [ordered]@{ available = $false; error = $_.Exception.Message }
    }

    if (-not $SkipEventTest -and $null -ne $wmiScope) {
        Write-Host "`n  [可选交互] 是否监听 15 秒专属快捷键事件 (如 OMEN 键 / 性能切换键)？输入 Y 开始，直接回车跳过: " -NoNewline -ForegroundColor Yellow
        $ans = Read-Host
        if ($ans -match '^[Yy]$') {
            Write-Host "  请在 15 秒内按 1-2 次 OMEN 专属键或性能切换快捷键..." -ForegroundColor Cyan
            $events = @()
            try {
                $q = New-Object System.Management.WqlEventQuery("SELECT * FROM hpqBEvnt")
                $w = New-Object System.Management.ManagementEventWatcher($wmiScope, $q)
                $w.Options.Timeout = [TimeSpan]::FromSeconds(15)
                $sw = [System.Diagnostics.Stopwatch]::StartNew()
                while ($sw.Elapsed.TotalSeconds -lt 15 -and $events.Count -lt 6) {
                    try {
                        $ev = $w.WaitForNextEvent()
                        $events += [ordered]@{ eventId = $ev["eventId"]; eventData = $ev["eventData"] }
                        Write-Host "    捕获事件: eventId=$($ev['eventId']), eventData=$($ev['eventData'])" -ForegroundColor Green
                    } catch { break }
                }
                $w.Dispose()
            } catch { }
            $report.hotkeyEvents = [ordered]@{ captured = $events }
        } else {
            $report.hotkeyEvents = [ordered]@{ skipped = $true }
        }
    } else {
        $report.hotkeyEvents = [ordered]@{ skipped = $true }
    }
}

# ─── [7/10] PawnIO 只读 CPU 寄存器快照（Intel & AMD） ───────────
Write-Host "`n[7/10] 探测 PawnIO 驱动与只读 MSR / SMN..." -ForegroundColor Cyan
$pawnDll = "C:\Program Files\PawnIO\PawnIOLib.dll"
$searchDirs = @()
if ($PawnModulesDir) { $searchDirs += $PawnModulesDir }
$searchDirs += @(
    "C:\Program Files\PawnIO\modules",
    (Join-Path $scriptRoot "modules"),
    $scriptRoot,
    "D:\macosefi\_acpi\pawnio\modules"
)
$isIntel = ($report.cpu.manufacturer -match "GenuineIntel" -or $report.cpu.name -match "Intel")
$msrModName = if ($isIntel) { "IntelMSR.bin" } else { "AMDFamily17.bin" }
$foundMsrMod = ""
$foundSmuMod = ""
foreach ($d in $searchDirs) {
    if ($d -and -not $foundMsrMod -and (Test-Path (Join-Path $d $msrModName))) { $foundMsrMod = Join-Path $d $msrModName }
    if ($d -and -not $foundSmuMod -and (Test-Path (Join-Path $d "RyzenSMU.bin"))) { $foundSmuMod = Join-Path $d "RyzenSMU.bin" }
}

if (-not $isAdmin) {
    $report.pawnIoRegisters = [ordered]@{ skipped = $true; reason = "需要管理员权限" }
} elseif (-not (Test-Path $pawnDll)) {
    $report.pawnIoRegisters = [ordered]@{ installed = $false; reason = "未安装 PawnIO ($pawnDll)" }
    Write-Host "  本机未安装 PawnIO，已跳过寄存器只读采样。"
} elseif (-not $foundMsrMod) {
    $report.pawnIoRegisters = [ordered]@{ installed = $true; moduleFound = $false; expectedModule = $msrModName }
    Write-Host "  已安装 PawnIO，但未找到模块 $msrModName（可通过 -PawnModulesDir 指定路径）。"
} else {
    $pawnCode = @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

public static class AxionUniversalPawn {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int pawnio_open(out IntPtr handle);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private static extern int pawnio_execute(IntPtr handle, string name, ulong[] input, UIntPtr inSize, ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
    [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int pawnio_close(IntPtr handle);

    public static Dictionary<string, string> ReadMsrBatch(string dllPath, string modPath, uint[] msrs, uint energyMsr, out double deltaSec, out ulong e1, out ulong e2) {
        deltaSec = 0; e1 = 0; e2 = 0;
        var map = new Dictionary<string, string>();
        if (LoadLibrary(dllPath) == IntPtr.Zero) { map["error"] = "LoadLibraryFailed"; return map; }
        IntPtr h;
        int hr = pawnio_open(out h);
        if (hr != 0) { map["error"] = "open:0x" + hr.ToString("X8"); return map; }
        try {
            byte[] blob = File.ReadAllBytes(modPath);
            hr = pawnio_load(h, blob, (UIntPtr)blob.Length);
            if (hr != 0) { map["error"] = "load:0x" + hr.ToString("X8"); return map; }
            foreach (uint msr in msrs) {
                ulong[] inp = new ulong[] { msr };
                ulong[] outp = new ulong[1];
                UIntPtr got;
                // 严格只读：仅调用 ioctl_read_msr
                int er = pawnio_execute(h, "ioctl_read_msr", inp, (UIntPtr)1, outp, (UIntPtr)1, out got);
                string key = "0x" + msr.ToString("X");
                map[key] = (er == 0 && got.ToUInt64() >= 1) ? ("0x" + outp[0].ToString("X16")) : ("ERR:0x" + er.ToString("X8"));
            }
            if (energyMsr != 0) {
                ulong[] inp = new ulong[] { energyMsr };
                ulong[] out1 = new ulong[1], out2 = new ulong[1];
                UIntPtr g1, g2;
                DateTime t0 = DateTime.UtcNow;
                int r1 = pawnio_execute(h, "ioctl_read_msr", inp, (UIntPtr)1, out1, (UIntPtr)1, out g1);
                Thread.Sleep(260);
                int r2 = pawnio_execute(h, "ioctl_read_msr", inp, (UIntPtr)1, out2, (UIntPtr)1, out g2);
                DateTime t1 = DateTime.UtcNow;
                if (r1 == 0 && r2 == 0) { e1 = out1[0]; e2 = out2[0]; deltaSec = (t1 - t0).TotalSeconds; }
            }
            return map;
        } finally { pawnio_close(h); }
    }

    public static string ReadAmdSmnTempRaw(string dllPath, string smuModPath) {
        if (string.IsNullOrEmpty(smuModPath) || !File.Exists(smuModPath)) return "";
        if (LoadLibrary(dllPath) == IntPtr.Zero) return "";
        using (Mutex mtx = new Mutex(false, @"Global\Access_PCI")) {
            bool locked = false;
            try {
                try { locked = mtx.WaitOne(1000); } catch (AbandonedMutexException) { locked = true; }
                if (!locked) return "ERR:MutexTimeout";
                IntPtr h;
                if (pawnio_open(out h) != 0) return "";
                try {
                    byte[] blob = File.ReadAllBytes(smuModPath);
                    if (pawnio_load(h, blob, (UIntPtr)blob.Length) != 0) return "";
                    ulong[] inp = new ulong[] { 0x00059800UL };
                    ulong[] outp = new ulong[1];
                    UIntPtr got;
                    int er = pawnio_execute(h, "ioctl_read_smu_register", inp, (UIntPtr)1, outp, (UIntPtr)1, out got);
                    return (er == 0 && got.ToUInt64() >= 1) ? ("0x" + (outp[0] & 0xFFFFFFFFUL).ToString("X8")) : ("ERR:0x" + er.ToString("X8"));
                } finally { pawnio_close(h); }
            } finally { if (locked) { try { mtx.ReleaseMutex(); } catch { } } }
        }
    }
}
"@
    try {
        Add-Type -TypeDefinition $pawnCode -Language CSharp -ErrorAction Stop
        [uint32[]]$msrList = if ($isIntel) {
            @(0x35, 0xCE, 0xE7, 0xE8, 0x194, 0x198, 0x19C, 0x1A2, 0x1AD, 0x1B1, 0x606, 0x610, 0x611, 0x64D, 0x770, 0x771, 0x774)
        } else {
            @(0xC00000E7, 0xC00000E8, 0xC0010064, 0xC0010299, 0xC001029A, 0xC001029B, 0xC00102B0, 0xC00102B1, 0xC00102B3)
        }
        [uint32]$engMsr = if ($isIntel) { 0x611 } else { 0xC001029B }
        [double]$dt = 0; [uint64]$e1 = 0; [uint64]$e2 = 0
        $rawMap = [AxionUniversalPawn]::ReadMsrBatch($pawnDll, $foundMsrMod, $msrList, $engMsr, [ref]$dt, [ref]$e1, [ref]$e2)
        $orderedRaw = [ordered]@{}
        foreach ($k in $rawMap.Keys) { $orderedRaw[$k] = $rawMap[$k] }

        $decoded = [ordered]@{}
        if ($isIntel) {
            if ($orderedRaw["0x1A2"] -match '^0x' -and $orderedRaw["0x1B1"] -match '^0x') {
                $tTarget = [Convert]::ToUInt64($orderedRaw["0x1A2"], 16)
                $pTherm  = [Convert]::ToUInt64($orderedRaw["0x1B1"], 16)
                $tjMax   = [int](($tTarget -shr 16) -band 0xFF)
                $dro     = [int](($pTherm -shr 16) -band 0x7F)
                $decoded.tjMaxC = $tjMax
                $decoded.packageTempC = ($tjMax - $dro)
            }
            if ($orderedRaw["0x606"] -match '^0x') {
                $ru = [Convert]::ToUInt64($orderedRaw["0x606"], 16)
                $ruL = [BitConverter]::ToInt64([BitConverter]::GetBytes($ru), 0)
                $pu = [Math]::Pow(0.5, [int]($ruL -band 0xF))
                $eu = [Math]::Pow(0.5, [int](($ruL -shr 8) -band 0x1F))
                if ($dt -gt 0.05) {
                    $low2 = [BitConverter]::ToUInt32([BitConverter]::GetBytes($e2), 0)
                    $low1 = [BitConverter]::ToUInt32([BitConverter]::GetBytes($e1), 0)
                    $dE = (([int64]$low2 - [int64]$low1) + 0x100000000L) -band 0xFFFFFFFFL
                    $decoded.livePackageWatts = [Math]::Round(($dE * $eu) / $dt, 1)
                }
                if ($orderedRaw["0x610"] -match '^0x') {
                    $plBytes = [BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0x610"], 16))
                    $plLo = [BitConverter]::ToUInt32($plBytes, 0)
                    $plHi = [BitConverter]::ToUInt32($plBytes, 4)
                    $decoded.pl1Watts    = [Math]::Round(($plLo -band 0x7FFF) * $pu, 1)
                    $decoded.pl1Enabled  = (($plLo -band 0x8000) -ne 0)
                    $decoded.pl2Watts    = [Math]::Round(($plHi -band 0x7FFF) * $pu, 1)
                    $decoded.pl2Enabled  = (($plHi -band 0x8000) -ne 0)
                    $decoded.plMsrLocked = (($plHi -band 0x80000000) -ne 0)
                }
            }
            if ($orderedRaw["0x194"] -match '^0x') {
                $flexLo = [BitConverter]::ToUInt32([BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0x194"], 16)), 0)
                $decoded.ocLockBit20 = (($flexLo -band (1 -shl 20)) -ne 0)
            }
            if ($orderedRaw["0x771"] -match '^0x') {
                $capB = [BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0x771"], 16))
                $decoded.hwpCapHighest    = [int]$capB[0]
                $decoded.hwpCapGuaranteed = [int]$capB[1]
                $decoded.hwpCapEfficient  = [int]$capB[2]
                $decoded.hwpCapLowest     = [int]$capB[3]
            }
            if ($orderedRaw["0x774"] -match '^0x') {
                $reqB = [BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0x774"], 16))
                $decoded.hwpReqMin = [int]$reqB[0]
                $decoded.hwpReqMax = [int]$reqB[1]
                $decoded.hwpReqEpp = [int]$reqB[3]
            }
        } else {
            if ($orderedRaw["0xC0010299"] -match '^0x' -and $dt -gt 0.05) {
                $ruB = [BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0xC0010299"], 16))
                $eu = [Math]::Pow(0.5, [int]($ruB[1] -band 0x1F))
                $low2 = [BitConverter]::ToUInt32([BitConverter]::GetBytes($e2), 0)
                $low1 = [BitConverter]::ToUInt32([BitConverter]::GetBytes($e1), 0)
                $dE = (([int64]$low2 - [int64]$low1) + 0x100000000L) -band 0xFFFFFFFFL
                $decoded.livePackageWatts = [Math]::Round(($dE * $eu) / $dt, 1)
            }
            if ($orderedRaw["0xC00102B0"] -match '^0x') {
                $capB = [BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0xC00102B0"], 16))
                $decoded.cppcLowest          = [int]$capB[0]
                $decoded.cppcLowestNonlinear = [int]$capB[1]
                $decoded.cppcNominal         = [int]$capB[2]
                $decoded.cppcHighest         = [int]$capB[3]
            }
            if ($orderedRaw["0xC00102B3"] -match '^0x') {
                $reqB = [BitConverter]::GetBytes([Convert]::ToUInt64($orderedRaw["0xC00102B3"], 16))
                $decoded.cppcReqMax = [int]$reqB[0]
                $decoded.cppcReqMin = [int]$reqB[1]
                $decoded.cppcReqEpp = [int]$reqB[3]
            }
            if ($foundSmuMod) {
                $smnHex = [AxionUniversalPawn]::ReadAmdSmnTempRaw($pawnDll, $foundSmuMod)
                $decoded.smnThmRaw = $smnHex
                if ($smnHex -match '^0x([0-9A-Fa-f]{8})$') {
                    $rawU = [Convert]::ToUInt32($Matches[1], 16)
                    $tctl = (($rawU -shr 21) -band 0x7FF) * 0.125
                    if (($rawU -band (1 -shl 19)) -ne 0) { $tctl -= 49.0 }
                    $decoded.smnTctlC = [Math]::Round($tctl, 1)
                }
            }
        }
        $report.pawnIoRegisters = [ordered]@{
            installed = $true
            vendor    = if ($isIntel) { "Intel" } else { "AMD" }
            module    = (Split-Path -Leaf $foundMsrMod)
            decoded   = $decoded
            raw       = $orderedRaw
        }
        Write-Host "  PawnIO 只读采样完成 ($msrModName): $($orderedRaw.Count) 个寄存器。"
    } catch {
        $report.pawnIoRegisters = [ordered]@{ installed = $true; error = $_.Exception.Message }
    }
}

# ─── [8/10] ACPI 固件表头清单与全量 DSDT + 全部独立 SSDT 导出 ──
Write-Host "`n[8/10] 枚举 ACPI 固件表并导出完整 DSDT + 全部独立 SSDT (严格跳过 MSDM/SLIC)..." -ForegroundColor Cyan
$acpiDir = Join-Path $bundleDir "acpi_tables"
if (-not $SkipAcpiDump) { New-Item -ItemType Directory -Path $acpiDir -Force | Out-Null }
$acpiList = [AxionUniversalNative]::ProbeAcpiTables($acpiDir, (-not $SkipAcpiDump))

# 从 HKLM:\HARDWARE\ACPI 补充导出全部独立 SSDT 子表 (SSD1..SSDZ / SSDT / DSDT)，彻底解决同名 SSDT 仅导出第一张表的问题
$regAcpiExported = @()
if (-not $SkipAcpiDump -and (Test-Path "HKLM:\HARDWARE\ACPI")) {
    Safe-Run {
        $idx = 0
        Get-ChildItem "HKLM:\HARDWARE\ACPI" -Recurse -ErrorAction SilentlyContinue | Where-Object {
            $_.Property -contains "00000000"
        } | ForEach-Object {
            $relKey = ($_.PSPath -replace '^.*HARDWARE\\ACPI\\', '')
            $topSig = ($relKey -split '\\')[0]
            # 仅导出 DSDT / SSD* / ECDT，永久排除 MSDM / SLIC 激活密钥表
            if ($topSig -match '^(?i)(DSDT|SSD[A-Z0-9]|ECDT)$' -and $topSig -notmatch '^(?i)(MSDM|SLIC)$') {
                [byte[]]$amlBytes = (Get-ItemProperty -LiteralPath $_.PSPath -Name "00000000" -ErrorAction SilentlyContinue)."00000000"
                if ($amlBytes -and $amlBytes.Length -gt 32 -and $amlBytes.Length -le 16MB) {
                    $idx++
                    if ($topSig -ieq "DSDT") {
                        $win32Dup = Join-Path $acpiDir "DSDT_win32.aml"
                        if (Test-Path -LiteralPath $win32Dup) { Remove-Item -LiteralPath $win32Dup -Force -ErrorAction SilentlyContinue }
                    }
                    $safeName = ("{0:D2}_{1}.aml" -f $idx, ($relKey -replace '[\\/:*?"<>|\s]+', '_'))
                    [System.IO.File]::WriteAllBytes((Join-Path $acpiDir $safeName), $amlBytes)
                    $regAcpiExported += [ordered]@{
                        registryKey = $relKey
                        fileName    = $safeName
                        sizeBytes   = $amlBytes.Length
                    }
                }
            }
        }
    }
}

$exportedAcpiCount = @(Get-ChildItem -LiteralPath $acpiDir -Filter "*.aml" -File -ErrorAction SilentlyContinue).Count
$report.acpiTables = [ordered]@{
    firmwareTableHeadersCount = $acpiList.Count
    registryExportedCount     = $regAcpiExported.Count
    totalExportedAmlFiles     = $exportedAcpiCount
    exportSubfolder           = if (-not $SkipAcpiDump) { "acpi_tables" } else { "" }
    firmwareHeaders           = $acpiList
    registryAmlFiles          = $regAcpiExported
}
Write-Host "  ACPI 顶层表头: $($acpiList.Count) 个 | 已导出完整 DSDT/全部独立 SSDT: $exportedAcpiCount 个 .aml 文件 (已跳过 MSDM/SLIC)"

# ─── [9/10] 本地官方控制中心纯机型硬件配置表提取 ───────────────
Write-Host "`n[9/10] 检索本地官方控制中心 (如 OGH) 纯机型硬件参数档案..." -ForegroundColor Cyan
$oemRefDir = Join-Path $bundleDir "oem_reference_profiles"
$copiedProfiles = @()
$indexedFiles = @()
Safe-Run {
    $searchRoots = @()
    if (Test-Path "C:\Program Files\WindowsApps") {
        $searchRoots += @(Get-ChildItem -Path "C:\Program Files\WindowsApps" -Directory -Filter "AD2F1837.OMEN*" -ErrorAction SilentlyContinue)
    }
    foreach ($extraDir in @("C:\Program Files\HP\OMEN", "C:\ProgramData\HP\OMEN")) {
        if (Test-Path $extraDir) { $searchRoots += (Get-Item -LiteralPath $extraDir) }
    }
    foreach ($od in $searchRoots) {
        $jsonFiles = @(Get-ChildItem -Path $od.FullName -Recurse -Include "*.json","*.xml" -File -ErrorAction SilentlyContinue | Where-Object {
            $_.Length -gt 20 -and $_.Length -le 524288 -and
            $_.Name -notmatch '(?i)(user|account|token|auth|login|telemetry|analytics|lang|locale|string|i18n|translation|deps|runtimeconfig|log|cache|cookie|session)' -and
            ($_.Name -match "(?i)($([Regex]::Escape($boardProduct))|DeviceList|Thermal|Fan|Power|GPU|Profile|Model|Platform|Lighting|LightStudio|FourZone|PerKey)")
        })
        foreach ($jf in $jsonFiles) {
            $rel = $jf.FullName.Substring($od.FullName.Length).TrimStart('\')
            $indexedFiles += [ordered]@{ source = $od.Name; relativePath = $rel; sizeBytes = $jf.Length }
            if ($copiedProfiles.Count -lt 30) {
                New-Item -ItemType Directory -Path $oemRefDir -Force | Out-Null
                $destLeaf = (($od.Name + "_" + $rel) -replace '[\\/:*?"<>|]', '_')
                if ($destLeaf.Length -gt 140) { $destLeaf = $destLeaf.Substring($destLeaf.Length - 140) }
                Copy-Item -LiteralPath $jf.FullName -Destination (Join-Path $oemRefDir $destLeaf) -Force -ErrorAction SilentlyContinue
                $copiedProfiles += $destLeaf
            }
        }
    }
}
$report.oemProfiles = [ordered]@{
    indexedCount   = $indexedFiles.Count
    copiedCount    = $copiedProfiles.Count
    subfolder      = if ($copiedProfiles.Count -gt 0) { "oem_reference_profiles" } else { "" }
    copiedFiles    = $copiedProfiles
    indexedEntries = $indexedFiles
}
Write-Host "  匹配机型参考 JSON: 索引 $($indexedFiles.Count) 个，已提取 $($copiedProfiles.Count) 个"

# ─── [10/10] 键盘/灯光 HID/USB 特征与系统冲突/安全隔离环境 ──────
Write-Host "`n[10/10] 采集键盘灯光外设 VID/PID 与冲突服务/安全隔离状态..." -ForegroundColor Cyan
$hidKeyboards = @(Safe-Run {
    Get-CimInstance Win32_PnPEntity -ErrorAction Stop | Where-Object {
        $_.PNPClass -in @("Keyboard", "HIDClass", "USB") -and (
            $_.Name -match '(?i)(keyboard|键盘|omen|victus|hyperx|backlight|lighting|light bar|rgb|ite|fourzone)' -or
            $_.PNPDeviceID -match '(?i)(VID_103C|VID_03F0|VID_0951|VID_048D|VID_04F2|VID_0D62|ACPI\\PNP03|ACPI\\HPIC)'
        )
    } | ForEach-Object {
        [ordered]@{
            name       = "$($_.Name)".Trim()
            pnpClass   = "$($_.PNPClass)".Trim()
            hardwareId = (Scrub-PnpDeviceId $_.PNPDeviceID)
        }
    }
} @())

$procs = @(Safe-Run {
    Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.ProcessName -match '(?i)(omen|hp|axion|fan|hwinfo|aida|xtu|throttlestop|afterburner|rivatuner|nbfc|ghelper|armoury|legion)'
    } | Select-Object -ExpandProperty ProcessName -Unique | Sort-Object
} @())

$svcs = @(Safe-Run {
    Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object {
        $_.Name -match '(?i)(omen|hp|pawn|xtu|fan)' -or $_.DisplayName -match '(?i)(OMEN|HP |Intel\(R\) Extreme Tuning)'
    } | Sort-Object Name | ForEach-Object {
        $binVer = ""
        if ($_.PathName) {
            $exeMatch = [Regex]::Match($_.PathName, '^"?([^"]+\.exe)"?', 'IgnoreCase')
            if ($exeMatch.Success -and (Test-Path -LiteralPath $exeMatch.Groups[1].Value)) {
                $binVer = "$((Get-Item -LiteralPath $exeMatch.Groups[1].Value).VersionInfo.FileVersion)".Trim()
            }
        }
        [ordered]@{
            name        = $_.Name
            displayName = $_.DisplayName
            status      = "$($_.State)"
            startMode   = "$($_.StartMode)"
            fileVersion = $binVer
        }
    }
} @())

$wdl = Safe-Run {
    $v = (Get-ItemProperty "HKCU:\Software\Microsoft\Lighting" -Name "AmbientLightingEnabled" -ErrorAction SilentlyContinue).AmbientLightingEnabled
    if ($null -ne $v) { [int]$v } else { -1 }
} -1

$hvci = Safe-Run {
    $dg = Get-CimInstance -Namespace root\Microsoft\Windows\DeviceGuard -ClassName Win32_DeviceGuard -ErrorAction SilentlyContinue
    if ($dg) {
        [ordered]@{
            vbsStatus               = $dg.VirtualizationBasedSecurityStatus
            securityServicesRunning = @($dg.SecurityServicesRunning)
        }
    } else { $null }
}

$oghPkgs = @(Safe-Run {
    Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '(?i)(OMEN|HPSystemEvent|myHP|HPJumpStart|HPCaps)' } | ForEach-Object {
        "$($_.Name) ($($_.Version))"
    }
} @())

$report.environment = [ordered]@{
    keyboardAndLightingDevices = $hidKeyboards
    relatedProcesses           = $procs
    relatedServices            = $svcs
    windowsDynamicLighting     = $wdl
    deviceGuardHvci            = $hvci
    installedHpAppxPackages    = $oghPkgs
}

# ─── 写入完整报告文件（JSON + 摘要 MD + 协议说明 MD）并打包 ZIP ─
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$jsonPath   = Join-Path $bundleDir "probe-data.json"
$sumMdPath  = Join-Path $bundleDir "probe-summary.md"
$readmePath = Join-Path $bundleDir "README-采集说明与协议.md"

$jsonText = Scrub-UserText ($report | ConvertTo-Json -Depth 8)
[System.IO.File]::WriteAllText($jsonPath, $jsonText, $utf8NoBom)

# 生成 README-采集说明与协议.md
$rd = New-Object System.Text.StringBuilder
[void]$rd.AppendLine("# AXION 暗影精灵全系硬件只读采集包说明与用户许可协议")
[void]$rd.AppendLine("")
[void]$rd.AppendLine("- 工具版本: ``v$ProbeVersion``")
[void]$rd.AppendLine("- 采集时间 (UTC): ``$consentUtc``")
[void]$rd.AppendLine("- 用户授权方式: ``$consentMode``")
[void]$rd.AppendLine("- 输出目录: ``$(Scrub-UserText $bundleDir)``")
[void]$rd.AppendLine("- 只读模式: ``true``（未对硬件写入任何控制指令）")
[void]$rd.AppendLine("")
[void]$rd.AppendLine("## 一、本目录文件清单")
[void]$rd.AppendLine('- `probe-summary.md`：人类可读的硬件、固件、显卡、WMI 与寄存器摘要')
[void]$rd.AppendLine('- `probe-data.json`：供开发者建档使用的完整结构化脱敏 JSON 数据')
[void]$rd.AppendLine('- `acpi_tables\`（如有）：安全导出的 `DSDT` / `SSDT` 散热与 WMI 定义表（已跳过 `MSDM` / `SLIC` 激活密钥表）')
[void]$rd.AppendLine('- `oem_reference_profiles\`（如有）：从本机官方控制中心提取的纯硬件曲线/功耗参考 JSON')
[void]$rd.AppendLine("")
[void]$rd.AppendLine("## 二、采集范围")
foreach ($item in $ScopeItems) { [void]$rd.AppendLine("- $item") }
[void]$rd.AppendLine("")
[void]$rd.AppendLine("## 三、隐私脱敏与明确排除项")
foreach ($ex in $ExcludedItems) { [void]$rd.AppendLine("- $ex") }
[void]$rd.AppendLine("")
[void]$rd.AppendLine("## 四、用户知情同意与免责许可协议")
[void]$rd.AppendLine('```text')
[void]$rd.AppendLine($LicenseText.Trim())
[void]$rd.AppendLine('```')
[System.IO.File]::WriteAllText($readmePath, $rd.ToString(), $utf8NoBom)

# 生成 probe-summary.md
$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine("# AXION 暗影精灵全系硬件只读探测摘要 ($boardProduct)")
[void]$md.AppendLine("")
[void]$md.AppendLine("- 工具版本: ``v$ProbeVersion`` | 管理员权限: ``$isAdmin`` | 采集时间(UTC): ``$consentUtc``")
if ($userModelNote) { [void]$md.AppendLine("- 机主标注代际/俗称: ``$userModelNote``") }
[void]$md.AppendLine("- 机型: ``$($report.system.systemManufacturer) $($report.system.systemModel)`` (SKU: ``$($report.system.systemSkuNumber)``)")
[void]$md.AppendLine("- 主板: ``$($report.system.boardManufacturer) $boardProduct`` (Ver: ``$($report.system.boardVersion)``)")
[void]$md.AppendLine("- BIOS: ``$($report.system.biosVersion)`` ($($report.system.biosReleaseDate)) | EC 固件: ``$ecVer``")
[void]$md.AppendLine("- 系统: $($report.system.osCaption) (``$($report.system.osVersion)`` / Build ``$($report.system.osBuild)``) | 内存: ``$($report.system.totalMemoryGb) GB``")
[void]$md.AppendLine("")
[void]$md.AppendLine("## CPU 与混合架构拓扑")
[void]$md.AppendLine("- 型号: ``$($report.cpu.name)`` (``$($report.cpu.physicalCores)C / $($report.cpu.logicalProcessors)T``, Base ``$($report.cpu.baseClockMhz) MHz``, CPUID ``$($report.cpu.cpuidSignature)``)")
[void]$md.AppendLine("- 混合大小核架构: ``$($report.cpu.isHybridArchitecture)`` | 核心分级: ``$(($effSummary.Keys | ForEach-Object { "$_=$($effSummary[$_])" }) -join ', ')``")
[void]$md.AppendLine("- 缓存簇记录数: ``$($cacheList.Count)`` (L2 ``$($report.cpu.l2CacheKb) KB`` / L3 ``$($report.cpu.l3CacheKb) KB``)")
[void]$md.AppendLine("")
[void]$md.AppendLine("## 显卡与屏幕刷新率")
foreach ($vc in $videoCtrls) {
    [void]$md.AppendLine("- 适配器: ``$($vc.name)`` | 驱动 ``$($vc.driverVersion)`` ($($vc.driverDate)) | ``$($vc.pnpHardwareId)``")
}
foreach ($rg in $regGpuAdapters) {
    [void]$md.AppendLine("- 注册表显卡项[$($rg.slot)]: ``$($rg.driverDesc)`` | VRAM ``$($rg.vramMb) MB`` | VBIOS ``$($rg.vbiosString)`` | AMD_PP=``$($rg.hasAmdPowerPlay)``")
}
foreach ($nv in $nvmlDevices) {
    [void]$md.AppendLine("- NVML 详情: ``$($nv['name'])`` | VBIOS ``$($nv['vbiosVersion'])`` | Subsys ``$($nv['pciSubSystemIdHex'])`` | TGP 默认 ``$($nv['defaultPowerLimitW'])W`` / 最大 ``$($nv['maxPowerLimitW'])W`` / 当前 ``$($nv['enforcedPowerLimitW'])W`` | 减速/关断温度 ``$($nv['slowdownTempC'])/$($nv['shutdownTempC'])°C`` | 偏移读取状态 ``rc=$($nv['clockOffsetCoreReadRc'])``")
}
foreach ($dp in $displays) {
    [void]$md.AppendLine("- 显示面板: ``$($dp['panelHardwareId'])`` | 当前 ``$($dp['currentResolution'])@$($dp['currentRefreshHz'])Hz`` | 支持刷新率: ``$(($dp['supportedRefreshRatesAtCurrentRes']) -join ', ') Hz``")
}
[void]$md.AppendLine("")
[void]$md.AppendLine("## HP BIOS WMI (hpqBIntM) 全代际只读探测")
if ($report.hpWmiReadOnly.available) {
    $p = $report.hpWmiReadOnly.parsed
    [void]$md.AppendLine("- 系统设计/策略版本: GM28_Ver=``$($p.gm28_thermalPolicyVer)`` (``$($p.gm28_designHexHead)``) | 01/0B=``$($p.read0B_legacyThermalPolicy)`` | 01/2D=``$($p.read2D_thermalProfileByte)``")
    [void]$md.AppendLine("- 风扇: 数量=``$($p.gm10_fanCount)`` | Fan0=``$($p.fan0Rpm) RPM``, Fan1=``$($p.fan1Rpm) RPM``, Fan2=``$($p.fan2Rpm) RPM`` | GM12=``$($p.gm12_fanModeByte)`` | GM2D(100RPM/VictusS)=``$($p.gm2D_fan0Level100Rpm)/$($p.gm2D_fan1Level100Rpm)``")
    [void]$md.AppendLine("- 功耗与温区 (GM2A): RTMP=``$($p.gm2A_rtmpC)°C``, OFPT=``$($p.gm2A_ofptW)W``, PL2(OSPT)=``$($p.gm2A_osptPl2W)W``, PL1(OSPL)=``$($p.gm2A_osplPl1W)W``, ATPP=``$($p.gm2A_atppW)W``")
    [void]$md.AppendLine("- GPU 策略 (GM21): CTGP=``$($p.gm21_ctgp)``, PPAB=``$($p.gm21_ppab)``, dState=``$($p.gm21_dstate)``, GPST=``$($p.gm21_gpst)``")
    [void]$md.AppendLine("- IR 温度 (GM23): ``$($p.gm23_irTempC)°C`` | MaxFan (GM26): ``$($p.gm26_maxFan)`` | MUX (01/52): ``$($p.graphicsModeByte)`` | CleanCreek(GM2C): ``$($p.gm2C_cleanCreekMask)``")
    [void]$md.AppendLine("- 键盘灯效: LM01 类型=``$($p.lm01_lightingTypeByte)`` | LM04 状态=``$($p.lm04_brightnessByte)`` | LM02 色表可读=``$($report.hpWmiReadOnly.raw.lightTable_LM02.ok)``")
} else {
    [void]$md.AppendLine('- 状态: 未执行或不可用（详见 `probe-data.json`）。')
}
[void]$md.AppendLine("")
[void]$md.AppendLine("## PawnIO 只读寄存器 / BIOS 设置 / ACPI 表 / OGH 档案 / 灯效外设")
[void]$md.AppendLine("- HP InstrumentedBIOS 设置数: ``$($hpBiosSettings.Count)`` | ``root\wmi`` 厂商类数: ``$($oemClasses.Count)``")
[void]$md.AppendLine("- ACPI 表总数: ``$($acpiList.Count)``（已导出安全 DSDT/SSDT: ``$exportedAcpiCount`` 个）")
[void]$md.AppendLine("- 本地官方 OGH/LightStudio 参考档案: 索引 ``$($indexedFiles.Count)`` 个，提取 ``$($copiedProfiles.Count)`` 个")
[void]$md.AppendLine("- 识别到的键盘/灯效控制器数: ``$($hidKeyboards.Count)``")
if ($report.pawnIoRegisters.installed -and $report.pawnIoRegisters.decoded) {
    [void]$md.AppendLine("- PawnIO 解码快照: ``$($report.pawnIoRegisters.decoded | ConvertTo-Json -Compress)``")
}
[void]$md.AppendLine("")
[void]$md.AppendLine("## 建议机主随附补充的实机观察（选填）")
[void]$md.AppendLine("1. 机型俗称（如：暗影精灵8 / 9 / 10 / 11 / 16 Pro / MAX / 光影精灵10）")
[void]$md.AppendLine("2. 打开 HWiNFO64 记录：待机 + 单烤 FPU 时的 CPU 封装功耗、温度、核心频率与各风扇最大转速")
[void]$md.AppendLine("3. 官方 OGH 中显示哪几个性能档位（安静/平衡/狂暴/极速/大师）以及背光类型（无光/单色/四区/逐键 RGB/尾部灯带）")
[System.IO.File]::WriteAllText($sumMdPath, (Scrub-UserText $md.ToString()), $utf8NoBom)

# 打包为单个 ZIP 文件方便用户直接发送（使用 ZipFile 以兼容含方括号/空格/中文的路径）
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($bundleDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# ─── 清晰打印输出目录与全部生成文件清单 ────────────────────────
$allFiles = @(Get-ChildItem -LiteralPath $bundleDir -Recurse -File)
Write-Host "`n==========================================================================" -ForegroundColor Green
Write-Host "  采集全部完成！(100% 本地保存 · 未上传任何网络数据)" -ForegroundColor Green
Write-Host "==========================================================================" -ForegroundColor Green
Write-Host "【输出文件目录】" -ForegroundColor Cyan
Write-Host "  报告文件夹: $bundleDir" -ForegroundColor White
Write-Host "  打包压缩包: $zipPath ($([Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1KB, 1)) KB)  <-- 直接发送此 ZIP 即可！" -ForegroundColor Yellow
Write-Host "`n【生成文件明细（共 $($allFiles.Count) 个文件）】" -ForegroundColor Cyan
foreach ($f in $allFiles) {
    $relName = $f.FullName.Substring($bundleDir.Length).TrimStart('\')
    Write-Host ("  - {0,-44} ({1,7:N1} KB)" -f $relName, ($f.Length / 1KB)) -ForegroundColor Gray
}
Write-Host "==========================================================================" -ForegroundColor Green

if ($OpenOutputFolder) {
    Safe-Run { Start-Process "explorer.exe" -ArgumentList "/select,`"$zipPath`"" }
}
