<#
.SYNOPSIS
    OMEN 8F06 Hub - 原版 OMEN Gaming Hub (OGH) 安全停用 / 彻底卸载 / 恢复交互式助手
.DESCRIPTION
    提供三选一交互菜单（绝不静默执行任何删除操作）：
      [1] 温和停用 OGH 后台、HPOmenCap 服务与计划任务（推荐先试，100% 可逆）
      [2] 彻底卸载 OGH UWP 主包并清理计划任务残留（保留 PawnIO / WmiAcpi / NVIDIA 驱动）
      [3] 恢复已停用的 HPOmenCap 服务与计划任务
#>

$ErrorActionPreference = 'Continue'

# 检查管理员权限
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host '[提示] 正在请求管理员权限以管理服务与 UWP 应用包...' -ForegroundColor Yellow
    Start-Process -FilePath 'powershell.exe' -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
    exit 0
}

function Show-Status {
    Write-Host ''
    Write-Host '======================================================================' -ForegroundColor Cyan
    Write-Host '  OMEN 8F06 Hub - 原版 OMEN Gaming Hub (OGH) 冲突处理助手' -ForegroundColor Cyan
    Write-Host '======================================================================' -ForegroundColor Cyan

    $pkg = Get-AppxPackage 'AD2F1837.OMENCommandCenter' -ErrorAction SilentlyContinue
    Write-Host ("  OGH UWP 主包 : " + $(if ($pkg) { "已安装 ($($pkg.Version))" } else { '未安装 / 已卸载' }))
    $svc = Get-Service -Name 'HPOmenCap' -ErrorAction SilentlyContinue
    Write-Host ("  HPOmenCap服务: " + $(if ($svc) { "$($svc.Status) (启动类型: $($svc.StartType))" } else { '不存在' }))
    $bg = Get-Process -Name 'OmenCommandCenterBackground' -ErrorAction SilentlyContinue
    Write-Host ("  OGH 后台进程 : " + $(if ($bg) { "运行中 (PID: $($bg.Id -join ',')) -> 会抢写风扇与灯光!" } else { '未运行' })) -ForegroundColor $(if ($bg) { 'Yellow' } else { 'Green' })
    $pawn = Get-Service -Name 'PawnIO' -ErrorAction SilentlyContinue
    Write-Host ("  PawnIO 驱动  : " + $(if ($pawn) { "$($pawn.Status) [受保护，本工具绝不删除]" } else { '未检测到' })) -ForegroundColor Green
    Write-Host '----------------------------------------------------------------------' -ForegroundColor DarkGray
}

function Stop-OghProcesses {
    $names = @('OmenCommandCenterBackground','OmenInstallMonitor','OMENKeyboardRemapLauncher','OMENKeyboardRemapper','OmenCap','OmenCommandCenter')
    foreach ($n in $names) {
        $ps = Get-Process -Name $n -ErrorAction SilentlyContinue
        if ($ps) {
            $ps | Stop-Process -Force -ErrorAction SilentlyContinue
            Write-Host "  [OK] 已终止进程: $n" -ForegroundColor Green
        }
    }
}

Show-Status
Write-Host '  [1] 温和停用 OGH 后台进程、HPOmenCap 服务与计划任务（推荐，可随时恢复）'
Write-Host '  [2] 彻底卸载 OGH UWP 主包 + 禁用服务 + 删除 OmenInstallMonitor/Overlay 计划任务'
Write-Host '  [3] 恢复已停用的 HPOmenCap 服务与计划任务'
Write-Host '  [0] 退出，不做任何更改'
Write-Host ''
$choice = Read-Host '请输入数字选项 (0/1/2/3)'

switch ($choice) {
    '1' {
        Write-Host ''
        Write-Host '正在执行【方案 A：温和停用 OGH】...' -ForegroundColor Cyan
        Stop-OghProcesses
        Stop-Service -Name 'HPOmenCap' -Force -ErrorAction SilentlyContinue
        Set-Service -Name 'HPOmenCap' -StartupType Disabled -ErrorAction SilentlyContinue
        Write-Host '  [OK] 已将 HPOmenCap 服务设为禁用' -ForegroundColor Green

        $tasks = Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' }
        foreach ($t in $tasks) {
            Disable-ScheduledTask -TaskName $t.TaskName -TaskPath $t.TaskPath -ErrorAction SilentlyContinue | Out-Null
            Write-Host "  [OK] 已禁用计划任务: $($t.TaskName)" -ForegroundColor Green
        }
        Write-Host ''
        Write-Host '完成！原版 OGH 已被温和停用，可随时通过选项 [3] 恢复。' -ForegroundColor Green
    }
    '2' {
        Write-Host ''
        Write-Host '【警告】即将卸载 AD2F1837.OMENCommandCenter (与可选 OMENLightStudio) 并清理其计划任务。' -ForegroundColor Yellow
        Write-Host '        PawnIO、WmiAcpi、NVIDIA 驱动与其他 HP 系统诊断服务将保持原样不受影响。' -ForegroundColor Yellow
        $confirm = Read-Host '请输入 YES 确认彻底卸载（输入其他内容取消）'
        if ($confirm -ne 'YES') {
            Write-Host '已取消操作。' -ForegroundColor Gray
            break
        }

        Stop-OghProcesses

        Write-Host '正在卸载 OGH UWP 包...' -ForegroundColor Cyan
        Get-AppxPackage -AllUsers 'AD2F1837.OMENCommandCenter' -ErrorAction SilentlyContinue | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
        Get-AppxPackage 'AD2F1837.OMENCommandCenter' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
        Get-AppxPackage -AllUsers 'AD2F1837.OMENLightStudio' -ErrorAction SilentlyContinue | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
        Get-AppxPackage 'AD2F1837.OMENLightStudio' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
        Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -match 'OMENCommandCenter|OMENLightStudio' } |
            Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue

        Stop-Service -Name 'HPOmenCap' -Force -ErrorAction SilentlyContinue
        Set-Service -Name 'HPOmenCap' -StartupType Disabled -ErrorAction SilentlyContinue

        $tasks = Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' }
        foreach ($t in $tasks) {
            Unregister-ScheduledTask -TaskName $t.TaskName -TaskPath $t.TaskPath -Confirm:$false -ErrorAction SilentlyContinue
            Write-Host "  [OK] 已删除计划任务: $($t.TaskName)" -ForegroundColor Green
        }

        Write-Host ''
        Write-Host '彻底卸载完成！建议同时关闭 Windows 设置 -> 个性化 -> 动态光效，随后重启电脑生效。' -ForegroundColor Green
        Write-Host '（如需重装原版 OGH，恢复 HPOmenCap 服务后可在 Microsoft Store 搜索 OMEN Gaming Hub 下载）' -ForegroundColor DarkGray
    }
    '3' {
        Write-Host ''
        Write-Host '正在恢复 HPOmenCap 服务与计划任务...' -ForegroundColor Cyan
        Set-Service -Name 'HPOmenCap' -StartupType Automatic -ErrorAction SilentlyContinue
        Start-Service -Name 'HPOmenCap' -ErrorAction SilentlyContinue
        $tasks = Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' }
        foreach ($t in $tasks) {
            Enable-ScheduledTask -TaskName $t.TaskName -TaskPath $t.TaskPath -ErrorAction SilentlyContinue | Out-Null
            Write-Host "  [OK] 已重新启用计划任务: $($t.TaskName)" -ForegroundColor Green
        }
        Write-Host '完成！' -ForegroundColor Green
    }
    default {
        Write-Host '已退出，未做任何修改。' -ForegroundColor Gray
    }
}

Write-Host ''
Read-Host '按回车键关闭窗口'
