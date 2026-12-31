# AXION · 轴子

**HP OMEN 多主板 Windows 性能控制台** · `v1.5.0` · Windows x64 · .NET Framework 4.8 · MIT

AXION 将 CPU/GPU 实时遥测、双风扇调速、四档性能调度、功耗预算（PL1 / PL2 / TPP）、显卡 MUX 切换与键盘/灯带控制集成于单一轻量桌面窗口中。日常使用可交由 BIOS 自动控扇，高负载时一键开启强冷；手动定速、自定义风扇曲线与深度功耗调校置于高级模式并配有独立后台温控守护。

[下载最新版](https://github.com/xiaoyizpast/AXION/releases/latest) · [适配进度](#适配进度与支持机型) · [使用指南](docs/GUIDE.md) · [多主板档案](docs/BOARD_PROFILES.md) · [构建与验证](#构建与验证) · [贡献者](#贡献者) · [免责条款](DISCLAIMER.md)

![AXION 普通模式总览，显示四档调度、两条温度曲线和自动与强冷两个风扇选项。截图使用模拟数据。](docs/overview.png)

## 适配进度与支持机型

同系列暗影精灵笔记本可能搭载不同主板，首次实机使用前请先核对主板 ID 与 [使用风险与免责条款](DISCLAIMER.md)。不确定机型时，请先通过模拟模式体验界面。

| 主板 ID | 适配状态 | 对应机型与参考配置 | 功耗墙 (`PL1/PL2` · `TPP`) | 风扇与散热 | 灯光与显卡切换 |
| --- | --- | --- | --- | --- | --- |
| **`8F06`** | **已验证 (`verified`)** | HP OMEN 16 锐龙版 (`16-ap1xxx`, BIOS `F.04`)<br/>R9 9955HX + RTX 5060 / 5070 Laptop | `15–105 W`<br/>`60–102 W` | 双扇 `5400 RPM`<br/>支持逆转除尘 | 四区 RGB（Dojo/Basic 9 种动效）<br/>支持混合 / 独显直连 / 纯核显 |
| **`8D41`** | **实验性 · 实机联调通过** | HP OMEN MAX 16 2025 (`16-ah0xxx`, BIOS `F.24`)<br/>Core Ultra 9 275HX + RTX 5070 Ti (`80/140 W`) | `15–160 W`<br/>`95–240 W` | 双扇 `6000 / 5800 RPM`<br/>原生 `GM27(1)` 强冷 · 除尘锁定 | **双路独立控制**：Darfon HID 单键 RGB + WMI D 面灯带<br/>支持 **Advanced Optimus (`2`)** |
| **`8D3F`** | **实验性 · 实机联调通过** | HP OMEN 16 / 暗影精灵 11 酷睿版 (`16-am0xxx`, BIOS `F.13`)<br/>i7-14650HX + RTX 5060 (`80/115 W`) | `15–150 W`<br/>`45–195 W` | 双扇 `5300 RPM`<br/>原生 `GM27(1)` 强冷 · 无逆转除尘 | **全键盘单色白光背光**（开关 + 亮度）<br/>支持 **Advanced Optimus (`2`)** |
| **`8E35`** | **实验性 · 实机联调通过** | HP OMEN 16 / 暗影精灵 11 锐龙版 (`16-ap0xxx`, BIOS `F.08`)<br/>R9 8945HX + RTX 5060 (`80/115 W`) | `PL1 15–120 W`<br/>`PL2 15–130 W`<br/>`TPP 45–195 W` | 双扇 `4800 / 5100 RPM`<br/>原生 `GM27(1)` 强冷 · 无逆转除尘 | **四区 WMI RGB**（自动 Basic `LM03` 静态 + 9 种动效 + 亮度缩放）<br/>支持 **Advanced Optimus (`2`)** |

> 详细硬件字节对照与协议说明见 [多主板硬件档案对比](docs/BOARD_PROFILES.md)。

### 查看本机主板与 BIOS 版本

在 PowerShell 中运行以下只读命令（无需管理员权限；反馈问题时请勿附上设备序列号）：

```powershell
Get-CimInstance Win32_BaseBoard | Select-Object Manufacturer, Product
Get-CimInstance Win32_BIOS | Select-Object SMBIOSBIOSVersion
```

- **申请适配新机型**：其他 HP OMEN / Victus 主板可运行 `scripts/Run-AXION-Hardware-Probe.bat` 生成 100% 只读硬件采集包提交 Issue，协助扩充主板档案。

## 核心能力与运行机制

| 模块 | 说明 |
| --- | --- |
| **系统与权限** | Windows x64，依赖系统自带 .NET Framework 4.8。实机模式需要管理员权限；S0 现代待机机型（`8D41` / `8D3F`）自动启用 Win11 Power Overlay 电源联动 |
| **防冲突与一键暂止** | 自动检测 OGH 后台进程与 `HPOmenCap` 系统服务，首页提供一键暂止入口，避免多软件同时抢控风扇与功耗；冷启动自动同步当前预设功耗 |
| **CPU 遥测与 PawnIO** | 随包内置官方签名 [PawnIO](https://pawnio.eu/) 模块（`modules\AMDFamily17.bin` / `RyzenSMU.bin` / `IntelMSR.bin`，Intel 严格只读），不含驱动本体；安装官方驱动后支持在「设置与诊断」免重启热重连，未安装时自动回退 Windows 原生无驱 `% Processor Performance` + `Energy Meter (RAPL)` 遥测 |
| **GPU 遥测** | 通过 NVIDIA 驱动自带 NVML 动态读取型号、温度、功耗、核心频率与默认/最大 TGP |
| **分机型软件内更新** | 「设置 → 检查更新」按当前主板 ID 与通道（`verified` / `experimental`）自动筛选 GitHub Release 并强制校验 SHA-256，已验证机型默认不误收实验版 |
| **配置完全隔离** | 实机配置、模拟配置与日志按主板独立保存于 `%LOCALAPPDATA%\AXION\Profiles\HP-<BoardId>`（如 `HP-8F06`、`HP-8D41`、`HP-8D3F`、`HP-8E35`），绝不跨机型混用 |

## 第一次运行

| 目的 | 操作 |
| --- | --- |
| **安全预览界面** | 解压便携包后双击 `Run-AXION-Sim.bat`（或指定机型模拟：`Run-AXION-Sim-8D41.bat` / `Run-AXION-Sim-8D3F.bat` / `Run-AXION-Sim-8E35.bat`），确认标题栏显示「模拟模式」 |
| **实机使用** | 确认主板在支持列表内，退出或暂止其他控扇软件，再运行 `AXION.exe`（从强制模拟切回实机请用 `Run-AXION-Admin.bat`） |
| **安装到系统** | 运行 `AXION-Setup-v1.5.0-x64.exe`，默认安装到 `Program Files\AXION` 并自带 `modules\` 模块目录 |
| **安全退出** | 先切回「自动」控扇，确认转速与温度正常后再从托盘菜单退出（直接点右上角关闭默认最小化至托盘） |

> 当前发行版未进行商业代码签名，请仅从本仓库 [Releases](https://github.com/xiaoyizpast/AXION/releases) 下载并核对 `SHA256SUMS.txt`，切勿为此关闭 Windows 安全防护。

## 普通模式与高级模式

- **普通模式**：提供系统总览、四档切换（节能 / 平衡 / 狂暴 / 大师）、大师模式基础功耗滑条、自动/强冷风扇控制、对应机型的键盘/灯带控制与软件更新。
- **强冷**：按当前主板硬件上限触发全速散热（`8F06` 5400 RPM、`8D41` 原生 `GM27(1)` 6000/5800 RPM、`8D3F` 原生 `GM27(1)` 5300 RPM、`8E35` 原生 `GM27(1)` 4800/5100 RPM）；再次点击或切换「自动」即交还 BIOS 控扇。
- **高级模式**：在设置中阅读免责条款与风险提示并双确认重启后开启，解锁手动精准定速、自定义温控曲线、自定义性能预设增删、功耗墙与频率/显卡高级调节。Win 键锁每次启动默认关闭。
- **双进程后台守护**：实机会话自动伴随独立守护进程运行（任务管理器中可见两个 `AXION.exe` 属正常现象），主进程异常退出时自动尝试恢复 BIOS 自动控扇。

完整档位映射、温控保护与故障排查请见 [使用指南](docs/GUIDE.md)。

## 从旧版 OMEN 8F06 Hub 升级

1. 若旧版曾开启登录自启，请先在旧版设置中关闭并从托盘彻底退出，确认风扇控制已交还。
2. 建议备份 `%LOCALAPPDATA%\Omen8F06Hub`。`8F06` 机型首次启动会在新配置缺失时自动迁移旧版灯效与预设（不继承高级模式与启动负压），其他主板不读取旧版目录。

## 构建与验证

环境要求：Windows x64 + .NET Framework 4.8（调用系统自带 64 位 `csc.exe`，零 NuGet 依赖）。

```powershell
# 编译主程序并打开模拟界面
.\build.ps1
.\AXION.exe --sim
```

打包安装程序、便携压缩包并运行全套本地验收（比对版本号、SHA-256、嵌入式主板档案、双守护退出码、30 组自动化自检与 WPF 渲染烟雾测试，不会写入实体硬件）：

```powershell
.\build-installer.ps1
.\verify-release.ps1
```

## 验证范围与问题反馈

当前版本包含 **30 组自动化自检**（覆盖四主板 `8F06`/`8D41`/`8D3F`/`8E35` 边界与隔离护栏、固件回退锁存与除尘故障中止、Darfon `0D62:54BF` 单键 HID 构帧、单色白光背光与无 Dojo 四区 Basic 路由、Intel 只读 MSR 解码、无驱 CPU 遥测、自定义预设增删与分机型更新路由）与 WPF 全页面渲染烟雾测试。

反馈问题时请附上：AXION 版本号、主板 ID、BIOS 版本、供电状态、当前档位、复现步骤以及目标与实测 RPM，并隐去设备序列号和个人路径。若遇风扇持续无响应或温度异常，请第一时间停止高负载并切回「自动」。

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

AXION 为独立第三方开源项目，与 HP、HyperX、OMEN、AMD、Intel、NVIDIA 或 Microsoft 无官方隶属关系。本项目采用 [MIT 许可证](LICENSE)。感谢 [@Gehuredg](https://github.com/Gehuredg) 提交 P0 安全与温控边界修复 PR，以及 [OmenXHub](https://github.com/MasonDye/OmenXHub)、OmenSuperHub、OmenMon、OmenCore 与 [PawnIO](https://pawnio.eu/) 社区的开源工作。
