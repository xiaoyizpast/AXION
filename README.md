<div align="center">

# OMEN 8F06 Hub

**专为 HP HyperX OMEN 16 (`8F06` · Ryzen 9 9955HX + RTX 5060 Laptop) 打造的原生 Windows 11 第三方性能控制台**

[![Platform](https://img.shields.io/badge/Target-HP%20OMEN%2016%20Board%208F06-60CDFF?style=flat-square)](#)
[![Framework](https://img.shields.io/badge/.NET%20Framework-4.8%20Zero--Dep-34D399?style=flat-square)](#)
[![License](https://img.shields.io/badge/License-MIT-A78BFA?style=flat-square)](LICENSE)

无广告 · 无联网 · 零闭源 HP DLL · 零 NuGet 依赖 · 12 重硬件安全护栏 · 开箱即用懒人全自动

</div>

---

> ### ⚠️ 重要声明（使用前必读）
> 1. **非官方第三方软件**：本项目与 HP Inc.、HyperX、OMEN、AMD、NVIDIA 无任何官方关联或授权，依据 [MIT License](LICENSE) 按现状提供，硬件调控相关风险由使用者自行承担，完整条款见 **[DISCLAIMER.md](DISCLAIMER.md)**。
> 2. **严格针对 `8F06` 主板实机逆向定制**：所有 WMI 指令、EC 偏移、100-RPM 风扇单位、功耗墙上限与 9955HX SMU 邮箱仅在 **HP HyperX OMEN Gaming Laptop 16-ap1xxx（主板 `8F06` / 平台 `Khalilah` / BIOS `F.04` / Ryzen 9 9955HX + RTX 5060 Laptop）** 上实机验证，**请勿在其他未经核对 ACPI/EC 映射表的机型上盲目提权写入**。
> 3. **原版 OGH 冲突处理**：官方 `OmenCommandCenterBackground` 会在后台抢写功耗墙、风扇与键盘灯光，**强烈建议先停用或卸载原版 OGH**（详见下方[原版 OGH 处理与卸载方法](#原版-ogh-处理与卸载方法)及 [docs/OGH_REMOVAL_GUIDE.md](docs/OGH_REMOVAL_GUIDE.md)）。
> 4. **安全模拟模式**：非管理员启动时自动进入**安全模拟模式（零物理寄存器写入）**，可安心体验全部界面与功能。

---

## 8 大核心功能页与 3 大桌面浮层（Windows 11 Fluent Neutral Dark）

| 模块 | 核心功能 |
|---|---|
| **1. 总览 (`DashboardPage`)** | 实时 CPU/GPU 细长进度条、运存占比圆环与**一键清理内存**、本地分区储存彩色柱状图、5 档预设 + 自定义预设保存 + 4 轴雷达图、一键开黑/静音/强冷、60s 温度曲线、OGH 后台冲突检测与一键结束 |
| **2. 风扇控制 (`FanThermalPage`)** | 官方 3 档 `Khalilah` 迟滞表 + 可拖拽双扇自定义曲线编辑器 + 手动锁速 (`100 RPM` 单位 / `5400 RPM` 上限) + IR 融合控扇 + CleanCreek 30 秒双扇逆转除尘 + 局内热键速查 |
| **3. 性能控制 (`PerformancePage`)** | `GM1A→300ms→GM22+GM29` 三步联动、`PL1/PL2/TPP` 功耗墙、Windows 电源计划、Win11 **EcoQoS 后台效率模式**、9955HX AMD CPPC 精准安全限频 (`MSR 0xC00102B3`)、SMU Curve Optimizer 全核与双 CCD 16 核降压 |
| **4. 显卡与电池 (`GpuBatteryPage`)** | 原生 `nvml.dll` v12 零子进程遥测、RTX 5060 CTGP/PPAB + 核心/显存安全超频 + NVML 锁频、BIOS 图形模式 (`0x52` 严格官方枚举)、刷新率/分辨率切换、免密实时 `Battery Health Manager` (`EC 0x51.1`) |
| **5. 懒人自动化 (`AutomationPage`)** | 一键游戏开黑 / 图书馆静音 / 强冷清内存、插拔电与低电量自动联动（自动 60↔300Hz + EcoQoS）、20 款预置游戏自动加速感知（启动即满血锁 Win 键弹 HUD，退出 6 秒自动还原） |
| **6. 灯光控制 (`LightingToolsPage`)** | 真实 4 分区键帽矩阵实时预览、Dojo (`LM0B`) + Basic (`LM03/LM05`) 自动双路协议、自研 ~12.5 FPS 软渲染 9 种实时动效 + 5 主题 + 双向流动 + 随温度实时变色、OMEN 专属键与真 Win 键锁 |
| **7. 工具箱 (`ToolboxPage`)** | **9955HX 双 CCD Core Keep**（可视化 16 核阵列，游戏绑 `CCD0` 低延迟 / 后台隔离至 `CCD1`）、智能充电 80%、NumLock/CapsLock/触摸板开关、本地只读 HTTP API (`127.0.0.1:5055/api/status`) |
| **8. 设置与诊断 (`DiagnosticsPage`)** | **游戏 HUD 实时监控浮窗**（竖排 Afterburner 风格 / 顶部精简条、点击穿透、鼠标解锁点调风扇）、屏幕 OSD 横幅、5 组游戏局内全局热键、开机免 UAC 计划任务、12 项内置自检、6 通道熔断状态与审计日志 |
| **3 大随手浮层** | **托盘单击快捷卡**（`TrayPopupWindow` 含一键预设+风扇微调）、**游戏性能 HUD 浮窗**（`FloatingOverlayWindow`）、**模式/调扇毛玻璃 OSD**（`OsdBannerWindow`） |

---

## 快速安装与启动

### 方式 1：使用 Windows 图形安装程序（推荐）
1. 前往本仓库 **[Releases](../../releases)** 页面下载最新版 **`Omen8F06Hub-Setup-v1.0.0-x64.exe`**（或本地执行 `build-installer.ps1` 构建）；
2. 双击运行安装程序，阅读并勾选免责声明；
3. 自动安装至 `C:\Program Files\Omen8F06Hub\`，创建带管理员权限的桌面与开始菜单快捷方式，可选开启**免 UAC 开机静默自启**，并支持在 **Windows 设置 → 应用 / 控制面板** 中标准一键卸载。

### 方式 2：零依赖从源码秒编译（无需 Visual Studio / NuGet）
任何 Windows 10/11 64 位系统均自带 `.NET Framework 4.8` 编译器，直接运行：
```powershell
# 1. 编译主程序 Omen8F06Hub.exe (~1.5 秒)
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. 运行 12 项安全护栏与界面烟雾自检（零硬件写入）
.\Omen8F06Hub.exe --selftest

# 3. 打包单文件图形安装程序与便携 ZIP（输出至 dist\）
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```

### 运行环境要求
- Windows 10 / 11 64 位（推荐 Windows 11 22H2+ 以获得原生 Mica 材质与圆角）
- 管理员权限（用于实机硬件控制；普通权限自动进入零写入模拟模式）
- 已安装签名内核驱动 [PawnIO](https://pawnio.eu/)（用于 9955HX AMD SMN 温度 / CPPC MSR / SMU 降压；**彻底零裸 EC `0x62/0x66` 端口轮询，杜绝 `ACPI ID=13/15` 冲突**；无 PawnIO 时 WMI 功耗/风扇/灯效/NVML 显卡控制仍可独立工作）

---

## 核心特性与 `8F06` 专属修复

相比通用版参考项目，本控制台在全量反编译 `8F06` 24 张 ACPI 表并完成实机管理员探针验证后，彻底修复了 7 项固件适配缺陷并补齐全套懒人自动化体验：

### 1. 极致懒人体验与游戏后台守护
- **托盘单击快捷浮窗**：左键右下角托盘弹出迷你控制卡，直接看温度/功耗/双扇/电量，一键切换全部预设、微调风扇 (`-500 / +500 / 曲线 / 强冷`)、清理内存、切换 60↔300Hz、开关 80% 电池养护与游戏监控浮窗。
- **游戏 HUD 实时温度监控与局内免切屏热键**（主窗口最小化到托盘后台照常生效，操作时屏幕下方弹出极简毛玻璃 OSD，不抢游戏焦点）：
  | 全局热键 | 功能 |
  |---|---|
  | `Ctrl + Alt + O` | 显示 / 隐藏 **游戏实时性能监控 HUD**（支持竖排 Afterburner 风格 / 顶部精简条，温度自动绿→黄→红告警） |
  | `Ctrl + Alt + ↑` / `↓` | 实时微调双风扇转速 **`+500` / `-500 RPM`**（安全钳位 `1500..5400 RPM`） |
  | `Ctrl + Alt + F` | 一键切换 **5000 RPM 强冷 ↔ 恢复智能曲线** |
  | `Ctrl + Alt + P` | 一键循环切换性能预设 |
- **懒人自动化引擎（开箱即用）**：
  - **一键三大复合情景**：`一键游戏开黑`（GPU 优先 + 最高刷新率 + 锁 Win 键 + 清内存）、`一键图书馆静音`（超静音 + 60Hz + 关灯 + EcoQoS）、`一键强冷清内存`；
  - **游戏进程自动加速与退出还原**：内置 20 款主流游戏并支持直接从运行进程勾选，开游戏自动切甜点档/满刷/锁 Win 键/弹 HUD，关游戏 6 秒自动复原；
  - **插拔电 & 低电量自动联动**：拔电自动切超静音 + 60Hz + 开启 EcoQoS，插电恢复性能与高刷。

### 2. `8F06` 硬件底层深度调校
- **完整热策略三步联动**：补齐 `L8 大师模式 (0x04)`（剔除脏值 `0x32`），严格按实测 `GM1A` → `300ms` → `GM22` + `GM29` 联动刷新 `NPCF` 功耗策略；支持 `PL1/PL2 (15–105W)`、`TPP (60–102W)` 与 Windows 电源计划。
- **9955HX 专属黑科技**：
  - **AMD CPPC 精准安全限频**（`MSR 0xC00102B3`，线性标定 `28.65 MHz/格`，代码层物理禁止写 Zen 5 禁区 `0xC0010064`）；
  - **Fire Range SMU Curve Optimizer 降压**（突破官方 OGH 屏蔽，支持全核 `MP1 0x36 + PSMU 0x07` 与双 CCD 16 核分核，默认关闭 + 重启归零 + 蓝屏崩溃看门狗）；
  - **双 CCD Core Keep 核心保持**：可视化 16 核双 CCD 阵列（`CCD0 0-7` 低延迟游戏核 vs `CCD1 8-15` 后台分流核），自动守护进程亲和性防跨 CCD 掉帧；
  - **Win11 EcoQoS 后台进程效率模式**：自动对非前台后台软件启用节能限流。
- **散热与双风扇精确控制**：严格采用 `8F06` 实测 `FAMC=0`、`100 RPM` 单位与 `5400 RPM` 硬上限，内嵌官方 `Khalilah` 三档迟滞表、可拖拽双扇曲线编辑器、IR 机身表面过热阶梯降 `PL1` 保护、以及 **CleanCreek 30 秒双扇逆转除尘**（5 重温度/电源前置守卫 + 一键急停）。
- **RTX 5060 + 电池养护 + 显示**：原生 `nvml.dll` v12 零子进程遥测、核心/显存安全超频（`-200..+200 / -200..+400 MHz`）、NVML GPU 频率上限锁频、BIOS 图形模式 (`0x52` 严格对齐 `0=Hybrid / 1=Discrete / 3=UMAMode` 需重启)、**免密实时 `Battery Health Manager`（即时翻转 `EC 0x51.1` 无需重启）**、原生刷新率与分辨率一键切换。
- **4 区实时动态键盘灯效**：针对 `8F06` 固件不内置 4 区硬件动画状态机的特性，自研低占空比软件帧渲染引擎（`~12.5 FPS` + 主动礼让温控 WMI 锁），丝滑驱动色彩循环、彩虹波浪、呼吸、星光、雨滴、脉冲、彩纸、烈日、扫光 9 种动效与温度联动变色，并同步虚拟键盘实时预览。

---

## 原版 OGH 处理与卸载方法

> 详细图文命令与恢复方案见 **[docs/OGH_REMOVAL_GUIDE.md](docs/OGH_REMOVAL_GUIDE.md)**，安装包内亦已附带交互式清理工具 **[scripts/OGH-Cleanup-Tool.ps1](scripts/OGH-Cleanup-Tool.ps1)**。

### 快速方式（推荐）：运行附带的交互式助手
以管理员身份运行安装目录下的 `scripts\OGH-Cleanup-Tool.ps1`，按菜单选择：
- **`[1]` 温和停用（推荐首次体验）**：终止 `OmenCommandCenterBackground` 等后台进程，禁用 `HPOmenCap` 服务及 `OmenInstallMonitor / OmenOverlay` 计划任务，**100% 可随时通过 `[3]` 一键恢复**；
- **`[2]` 彻底干净卸载**：卸载 `AD2F1837.OMENCommandCenter`（及可选 `OMENLightStudio`）UWP 应用与预置镜像、禁用 `HPOmenCap`、删除全部残留计划任务；
- **`[3]` 一键恢复服务**：如需回用原版 OGH，恢复 `HPOmenCap` 后可在 Microsoft Store 重新安装 `OMEN Gaming Hub`。

### 手动 PowerShell 一键命令（管理员）
```powershell
# 彻底卸载原版 OGH 主包（保留 PawnIO / WmiAcpi / NVIDIA 驱动，切勿误删！）
Get-Process OmenCommandCenterBackground,OmenInstallMonitor,OMENKeyboardRemapLauncher,OMENKeyboardRemapper,OmenCap -ErrorAction SilentlyContinue | Stop-Process -Force
Get-AppxPackage -AllUsers 'AD2F1837.OMENCommandCenter' | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
Get-AppxPackage 'AD2F1837.OMENCommandCenter' | Remove-AppxPackage -ErrorAction SilentlyContinue
Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -match 'OMENCommandCenter|OMENLightStudio' } | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue
Stop-Service HPOmenCap -Force -ErrorAction SilentlyContinue
Set-Service HPOmenCap -StartupType Disabled -ErrorAction SilentlyContinue
Get-ScheduledTask | Where-Object { $_.TaskName -match '^Omen(InstallMonitor|Overlay)' } | Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue
```
> **提示**：卸载后请前往 **Windows 设置 → 个性化 → 动态光效** 关闭「在我的设备上使用动态光效」，以防止系统接管 4 区键盘背光。

---

## 硬件安全防护矩阵

| 防护层 | 机制说明 |
|---|---|
| **集中式参数强钳位** | `SafetyGuard.cs` 统一强校验所有功耗、转速、CPPC、NVML OC、CO 负压与枚举范围，拦截 `0xFF`/`0x32`/`Optimus(2)` 等非法字节 |
| **硬件白名单红线** | MSR 写入硬编码仅放行 `0xC00102B3`，永不触碰 Zen 5 禁区 `0xC0010064` 与 `AMD_ACPI` 持久化写入 |
| **高温强制熔断** | 无论处于何种手动低速档，只要 **CPU ≥ 95°C 或 GPU ≥ 87°C** 立即强制拉升双扇至 `5000 / 5200 RPM` 并弹红警 |
| **防风暴通道熔断** | 6 大硬件通道独立计数，连续失败 3 次自动退避冷却 (`15s → 30s → 60s`) |
| **跨进程互斥与零 EC 抢占** | 彻底禁用裸 EC 端口 (`0x62/0x66`) 轮询（CPU 温度走 AMD SMN `0x00059800` + `Global\Access_PCI` 互斥锁，其余遥测走 `ACPI.sys` 串行 WMI 且节流降频；动效逐帧纯走非阻塞 `LM03`；电源插拔内置 4 秒防抖 + 外接显示器防黑屏保护） |
| **CO 崩溃防翻车看门狗** | `co_watchdog.json` 记录易失性降压挂起态，异常蓝屏重启后自动跳过开机降压并弹出提示 |
| **优雅退场安全兜底** | 正常退出、系统关机或未捕获异常时自动停除尘、释放手动风扇锁交回 BIOS 自动温控、解除 WinLock、释放全部驱动句柄 |

---

## 致谢

- **[MasonDye/OmenXHub](https://github.com/MasonDye/OmenXHub)**（及上游 `OmenSuperHub` / `OmenMon` / `OmenCore`）：优秀的 Windows 11 Fluent 界面风格、自动化理念与社区协议研究
- **[PawnIO](https://pawnio.eu/)**：现代签名内核模块框架，使免签驱动不再成为隐患

## 许可证

本项目基于 **[MIT License](LICENSE)** 开源。
