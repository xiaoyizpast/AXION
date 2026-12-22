# 原版 OMEN Gaming Hub (OGH) 停用、卸载与恢复指南

> **为什么必须处理原版 OGH？**
> 官方 `OmenCommandCenterBackground.exe` 会在后台周期性覆写 EC 功耗墙、风扇档位与键盘 4 区背光，并且常驻占用 80–200 MB 内存。若同时运行原版 OGH 与 **OMEN 8F06 Hub**，两者会互相抢写硬件寄存器，导致风扇转速跳变、功耗墙被重置或键盘灯效恢复原状。

本项目附带开源交互式工具 [scripts/OGH-Cleanup-Tool.ps1](../scripts/OGH-Cleanup-Tool.ps1)（支持菜单三选一：**温和停用 / 彻底卸载 / 一键恢复**），以下亦提供完整手动命令供随时查阅。

---

## ⛔ 严禁误删的底层组件（必读！）

清理原版 OGH 时，**请务必保留以下底层驱动与系统服务，切勿删除**：
1. **`PawnIO` 驱动**：OMEN 8F06 Hub 读取 9955HX SMN 温度、写入 AMD CPPC (`MSR 0xC00102B3`) 与 SMU Curve Optimizer 降压所必需的签名内核驱动。
2. **`WmiAcpi` / HP BIOS WMI ACPI 设备**：系统自带的 ACPI WMI 桥接驱动（`hpqBIntM` / `hpqBEvnt` 通道底层基础，不依赖 OGH 应用本身）。
3. **NVIDIA 显卡驱动 (`nvml.dll`)**：RTX 5060 实时遥测、频率偏移与锁频必需。
4. **`HPAppHelperCap` / `HPSysInfoCap` / `HPDiagsCap`**：HP 系统诊断与硬件支持服务，保留即可，不会与本控制台冲突。

---

## 方案 A：温和停用（推荐首次切换时使用，100% 可逆）

不卸载微软商店安装包，仅停止抢写进程、禁用自启服务与 OGH 计划任务；日后想用回官方 OGH 只需一条命令恢复。

以**管理员身份**打开 PowerShell 执行：

```powershell
# 1. 结束官方 OGH 后台与键盘重映射常驻进程
$procs = @('OmenCommandCenterBackground','OmenInstallMonitor','OMENKeyboardRemapLauncher','OMENKeyboardRemapper','OmenCap','OmenCommandCenter')
foreach ($n in $procs) {
    Get-Process -Name $n -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# 2. 停止并禁用 HPOmenCap 服务（不影响 BIOS WMI 硬件通信）
Stop-Service -Name 'HPOmenCap' -Force -ErrorAction SilentlyContinue
Set-Service  -Name 'HPOmenCap' -StartupType Disabled -ErrorAction SilentlyContinue

# 3. 禁用 OGH 相关的开机/浮窗计划任务（防止后台静默复活）
Get-ScheduledTask -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' } |
    Disable-ScheduledTask -ErrorAction SilentlyContinue
```

---

## 方案 B：彻底干净卸载原版 OGH（推荐长期主力使用本控制台）

在确认 OMEN 8F06 Hub 各功能均满足日常需求后，可执行完整清理（实机已核验 `8F06` 当前精确包名为 `AD2F1837.OMENCommandCenter`）：

### 第 1 步：卸载 UWP 应用主体（商店版）
以**管理员身份**打开 PowerShell 执行：

```powershell
# 1. 卸载 OMEN Gaming Hub 主包（当前用户与所有用户）
Get-AppxPackage -AllUsers 'AD2F1837.OMENCommandCenter' | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
Get-AppxPackage 'AD2F1837.OMENCommandCenter' | Remove-AppxPackage -ErrorAction SilentlyContinue

# 2. 如曾安装 OMEN Light Studio（可选卸载）
Get-AppxPackage -AllUsers 'AD2F1837.OMENLightStudio' | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
Get-AppxPackage 'AD2F1837.OMENLightStudio' | Remove-AppxPackage -ErrorAction SilentlyContinue

# 3. 移除预置镜像包，防止新建账户或系统更新后自动回装
Get-AppxProvisionedPackage -Online |
    Where-Object { $_.DisplayName -match 'OMENCommandCenter|OMENLightStudio' } |
    Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue
```

### 第 2 步：清理后台进程、服务与计划任务残留
```powershell
# 1. 终止全部 OGH 残留进程
$procs = @('OmenCommandCenterBackground','OmenInstallMonitor','OMENKeyboardRemapLauncher','OMENKeyboardRemapper','OmenCap')
foreach ($n in $procs) {
    Get-Process -Name $n -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# 2. 禁用 HPOmenCap HSA 服务（防 Windows Update 反复拉起）
Stop-Service -Name 'HPOmenCap' -Force -ErrorAction SilentlyContinue
Set-Service  -Name 'HPOmenCap' -StartupType Disabled -ErrorAction SilentlyContinue

# 3. 删除 OmenInstallMonitor / OmenOverlay 计划任务残留
Get-ScheduledTask -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' } |
    Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue
```

### 第 3 步（可选）：清理 OGH 本地缓存目录
```powershell
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue "$env:LOCALAPPDATA\Packages\AD2F1837.OMENCommandCenter_v10z8vjag6ke6"
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue "C:\ProgramData\Hewlett-Packard\OMEN"
```

### 第 4 步：防止 Windows 动态光效 (WDL) 抢占键盘灯光
打开 **Windows 设置 → 个性化 → 动态光效**，关闭 **「在我的设备上使用动态光效」**，即可让 OMEN 8F06 Hub 独占控制 4 区静态与 9 种实时动效。

---

## 方案 C：随时恢复或重装原版 OGH

如需切回官方 OMEN Gaming Hub：
1. 若之前采用的是**方案 A（温和停用）**，管理员运行 PowerShell 恢复服务与任务：
   ```powershell
   Set-Service -Name 'HPOmenCap' -StartupType Automatic
   Start-Service -Name 'HPOmenCap'
   Get-ScheduledTask | Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' } | Enable-ScheduledTask
   ```
2. 若已执行**方案 B（彻底卸载）**，先恢复 `HPOmenCap` 为自动启动，再直接前往 Microsoft Store 搜索安装 **OMEN Gaming Hub**（或浏览器打开 `ms-windows-store://pdp/?productid=9NQDW009T0T5`）即可完整复原。

---

## 一键交互式清理脚本（内置于安装包中）

安装 OMEN 8F06 Hub 后，在安装目录的 `scripts\OGH-Cleanup-Tool.ps1` 中已附带图形化确认/菜单式清理脚本，右键「使用 PowerShell 运行」（需管理员权限）即可按提示安全执行方案 A / B / C。
