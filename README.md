# AXION · 轴子

**Windows 笔记本性能控制台** · `1.4.0` 正式版 · Windows x64 · .NET Framework 4.8 · MIT

AXION 把 CPU 与 GPU 温度、双风扇转速、性能档位和键盘灯光放在一个窗口里。日常使用可以让 BIOS 自动控扇，需要快速散热时再开启强冷。手动调速、风扇曲线和功耗调节放在高级模式中。

**当前支持多主板档案：HP OMEN 16 (`8F06`，已验证)、HP OMEN MAX 16 2025 (`8D41`，实验性) 与 HP OMEN 16 2025 / 暗影精灵 11 Intel (`8D3F`，实验性)。** 详见 [多主板硬件档案对比](docs/BOARD_PROFILES.md)。同系列笔记本可能使用不同主板。首次使用请先阅读 [使用风险与免责条款](DISCLAIMER.md)，不确定机型时使用模拟模式。

[使用指南](docs/GUIDE.md) · [多主板档案](docs/BOARD_PROFILES.md) · [构建与验证](#构建与验证) · [贡献者](#贡献者) · [许可证](LICENSE)

![AXION 普通模式总览，显示四档调度、两条温度曲线和自动与强冷两个风扇选项。截图使用模拟数据。](docs/overview.png)

## 先确认机型

在 PowerShell 中运行以下只读命令，无需管理员权限。只需查看主板型号和 BIOS 版本，反馈问题时请勿附上设备序列号。

```powershell
Get-CimInstance Win32_BaseBoard | Select-Object Manufacturer, Product
Get-CimInstance Win32_BIOS | Select-Object SMBIOSBIOSVersion
```

| 检查项 | 当前支持范围 |
| --- | --- |
| 主板与固件 | **`8F06`（已验证）**：HP OMEN 16 (`16-ap1xxx`，实测 BIOS `F.04`)；**`8D41`（实验性）**：HP OMEN MAX 16 2025 (`16-ah0xxx`，BIOS `F.24`)；**`8D3F`（实验性）**：HP OMEN 16 2025 / 暗影精灵 11 Intel (`16-am0xxx`，实测 BIOS `F.13`) |
| 参考硬件 | `8F06`：AMD Ryzen 9 9955HX + RTX 5060/5070 Laptop；`8D41`：Intel Core Ultra 9 275HX + RTX 5070 Ti Laptop (`80/140W`，6000 RPM)；`8D3F`：Intel Core i7-14650HX + RTX 5060 Laptop (`80/115W`，5300 RPM)，Intel MSR 严格只读，支持 Advanced Optimus (`2`) |
| 机型适配采集 | 其他 OMEN 主板可运行 `scripts/Run-AXION-Hardware-Probe.bat` 进行 100% 只读硬件采集提交档案 |
| 分机型更新 | 「设置 → 软件更新」按当前主板 ID 与通道（`verified` / `experimental`）自动筛选 Release，已验证机型默认不接收其他机型或实验性预发布 |
| 系统 | Windows x64，需 .NET Framework 4.8。实机模式需要管理员权限；Modern Standby 机型自动兼容 Win11 Power Overlay 电源模式 |
| 风扇和灯光 | 使用 HP BIOS WMI。`8F06` 支持四区 Dojo/Basic 灯效与逆转除尘；`8D41` 支持 Darfon USB HID (`0D62:54BF MI_03`) 单键 RGB 键盘与 BIOS WMI D 面灯带双路独立控制；`8D3F` 支持全键盘单色白光背光开关与亮度调节（无分区、无灯带、无逆转除尘） |
| CPU 传感器 | 优先使用 [PawnIO](https://pawnio.eu/)（AMD 用 `AMDFamily17.bin` + `RyzenSMU.bin`；Intel 用只读 `IntelMSR.bin`），缺失时自动回退 Windows 原生无驱 `% Processor Performance` + `Energy Meter (RAPL)` 与 ACPI 温区 |
| GPU 传感器 | 通过 NVIDIA 驱动提供的 NVML 读取。独显直连时要求有有效的 GPU 温度 |

安装包不附带 PawnIO 或自研内核驱动。CPU 直读失败时，程序会尝试读取固件温区。该温区与 CPU 核心温度的对应关系尚未充分验证。请勿仅凭备用读数设置低转速曲线。

## 第一次运行

| 目的 | 操作 |
| --- | --- |
| 先看界面 | 完整解压便携包，运行 `Run-AXION-Sim.bat`，或执行 `.\AXION.exe --sim`。确认标题栏显示「模拟模式」 |
| 实机使用 | 核对主板，退出其他控扇程序，再运行 `AXION.exe`。匹配机型上可能弹出管理员授权。需要从强制模拟切回实机时使用 `Run-AXION-Admin.bat` |
| 安装到系统 | 使用安装版，默认安装到 `Program Files\AXION`。如果只想预览界面，请使用便携版模拟入口 |
| 停止控制 | 先选「自动」，确认转速与温度正常，再从托盘菜单退出。默认点击窗口关闭按钮会保留后台监控 |

从 GitHub 下载的源码压缩包需要先[本地构建](#构建与验证)。当前版本的应用和安装器尚未签名。只运行来源可信的文件，不要为安装或运行 AXION 关闭 Windows 安全功能。

## 普通模式与高级模式

- **普通模式**提供系统总览、键盘灯光和设置。节能使用平衡固件模式搭配 Windows 节能计划，平衡、狂暴、大师对应 L2、L7、L8。Windows 缺少相应电源计划时，切换可能只完成一部分。
- **强冷**临时请求双扇约 5000 RPM。再次点击会恢复原策略，选择「自动」会请求 BIOS 接管。请查看两把风扇的实测转速。
- **高级模式**在设置中开启。阅读免责条款和硬件风险警告，分别确认后重启。此模式提供手动转速、自定义曲线、功耗与频率调校等功能。Win 键锁每次启动默认关闭。
- **后台守护**随实机会话启动。任务管理器里出现两个 `AXION.exe` 属正常现象。主进程负责采样与调速，守护进程在检测到主进程异常时尝试恢复自动控扇。驱动或固件无响应时，恢复可能失败。

完整的档位映射、温控保护、灯效通道与故障处理见[使用指南](docs/GUIDE.md)。

## 从 OMEN 8F06 Hub 升级

1. 如果旧版曾启用登录自启，先在旧版设置中关闭。通过托盘菜单退出旧版，等待其交还风扇控制。
2. 备份 `%LOCALAPPDATA%\Omen8F06Hub`。AXION 在新配置缺失时会读取对应的旧版灯效和预设，原文件保留。新旧版本不能同时控扇。
3. 首次迁移后，高级模式、启动负压、游戏自动锁键和本地 HTTP 接口均关闭。重新确认高级模式前，请先核对原有调校与自动化设置。

实机配置、模拟配置和日志按主板独立保存在 `%LOCALAPPDATA%\AXION\Profiles\HP-<BoardId>`（如 `HP-8F06`、`HP-8D41`、`HP-8D3F`）下的 `config.json`、`simulation.json` 和 `logs\`，绝不跨机型混用。卸载会保留这些文件。

## 构建与验证

在 Windows x64 上安装 .NET Framework 4.8，使用 Windows PowerShell 进入源码根目录。构建脚本调用系统的 64 位 C# 编译器，无需还原 NuGet 包。

```powershell
# 仅编译控制台并打开模拟界面
.\build.ps1
.\AXION.exe --sim
```

退出模拟程序后，运行以下命令生成并检查安装器、便携包和校验文件。

```powershell
.\build-installer.ps1
.\verify-release.ps1
```

产物位于 `dist\`。验收脚本比对文件版本、SHA-256、安装器资源和便携包内容，运行隔离自检并生成 `selftest_report.txt`。此流程不会安装驱动或接管实体风扇。

## 验证范围与问题反馈

当前版本包含 28 组自动化自检（含三主板 `8F06`/`8D41`/`8D3F` 护栏、Darfon `0D62:54BF` 单键键盘 HID 构帧、单色白光背光模式、无驱 CPU 遥测、自定义预设增删与分机型更新路由）和 WPF 页面渲染检查。`1.4.0` 新增 `8D3F`（HP OMEN 16 2025 / 暗影精灵 11 Intel，`i7-14650HX` + `RTX 5060`）完整实机联调支持（`15–150 W` PL1/PL2、`45–195 W` TPP、`5300 RPM` 强冷与手动定速、Advanced Optimus、单色白光键盘背光与独立配置隔离），并保留内置官方签名 PawnIO 模块与 `8D41` 控扇/功耗修复。单轮实测无法排除偶发故障，手动曲线、过热保护和异常恢复仍需更多实机验证。

如需反馈，请附上版本号、主板型号、BIOS 版本、供电状态、当前档位、复现步骤以及目标和实测 RPM。日志请仅截取相关片段，并隐去用户名、路径、序列号及其他个人信息。若风扇持续无响应或温度异常，优先停止高负载，不要为复现问题反复施加负载。

## 贡献者

感谢以下机主为 AXION 多机型适配提供实机硬件采集、现场联调与测试反馈：

<table>
  <tr>
    <td align="center" width="140">
      <img src="docs/contributors/max-phoenix.png" width="68" height="68" alt="Phoenix °"/><br/>
      <b>Phoenix °</b><br/>
      <sub>暗影精灵 MAX</sub>
    </td>
    <td align="center" width="140">
      <img src="docs/contributors/max-yang.png" width="68" height="68" alt="洋"/><br/>
      <b>洋</b><br/>
      <sub>暗影精灵 MAX</sub>
    </td>
    <td align="center" width="140">
      <img src="docs/contributors/omen11-weic.png" width="68" height="68" alt="维C（备战四级）"/><br/>
      <b>维C（备战四级）</b><br/>
      <sub>暗影精灵 11</sub>
    </td>
    <td align="center" width="140">
      <img src="docs/contributors/omen11-mcfeijijun.png" width="68" height="68" alt="MC飞机君"/><br/>
      <b>MC飞机君</b><br/>
      <sub>暗影精灵 11</sub>
    </td>
    <td align="center" width="140">
      <img src="docs/contributors/omen11-buzhidao.png" width="68" height="68" alt="不知道"/><br/>
      <b>不知道</b><br/>
      <sub>暗影精灵 11</sub>
    </td>
  </tr>
</table>

## 许可与致谢

AXION 为独立第三方项目，与 HP 等厂商无官方隶属关系。项目采用 [MIT 许可证](LICENSE)。感谢 [OmenXHub](https://github.com/MasonDye/OmenXHub)、OmenSuperHub、OmenMon、OmenCore 与 [PawnIO](https://pawnio.eu/) 社区的工作。
