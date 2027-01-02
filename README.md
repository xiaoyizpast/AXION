# AXION · 轴子

**HP OMEN 多主板 Windows 性能控制台** · `v1.5.5` · Windows x64 · .NET Framework 4.8 · MIT

AXION 将 CPU/GPU 实时遥测、双风扇调速、四档性能调度、功耗预算（PL1 / PL2 / TPP）、显卡 MUX 切换与键盘/灯带控制集成于单一轻量桌面窗口中。日常使用可交由 BIOS 自动控扇，高负载时一键开启强冷；手动定速、自定义风扇曲线与深度功耗调校置于高级模式并配有独立后台温控守护。

[下载最新版](https://github.com/xiaoyizpast/AXION/releases/latest) · [适配进度](#适配进度与支持机型) · [使用指南](docs/GUIDE.md) · [多主板档案](docs/BOARD_PROFILES.md) · [构建与验证](#构建与验证) · [贡献者](#贡献者) · [免责条款](DISCLAIMER.md)

![AXION 普通模式总览，显示四档调度、两条温度曲线和自动与强冷两个风扇选项。截图使用模拟数据。](docs/overview.png)

## 适配进度与支持机型

同系列暗影精灵笔记本可能搭载不同主板，首次实机使用前请先核对主板 ID 与 [使用风险与免责条款](DISCLAIMER.md)。不确定机型时，请先通过模拟模式体验界面。

### 暗影精灵各机型适配一览

截至 v1.5.5，AXION 已适配 **5 块主板**。**是否支持只看主板 ID，不看商品名**：同一型号可能用不同主板，例如 `16-ap1` 有 `8F06`（已验证）和 `8F21`（未适配）两种。

| 标记 | 含义 |
| --- | --- |
| ✅ 已验证 | 长期实机使用，风扇、功耗和灯光均已验证 |
| 🟢 实机联调通过 | 机主远程联调过，仍按实验性机型对待 |
| 🟡 已适配，待实测 | 根据只读探测和固件分析建立档案，AXION 的写入还没在真机上试过 |
| ⚪ 未适配 | 实机模式不会启动，只能用模拟模式看界面 |
| ⛔ 暂无计划 | 固件接口差异较大，暂不考虑 |

| 年份 | 机型 | 型号代号 | 主板 ID | AXION 状态 |
| --- | --- | --- | --- | --- |
| **2026** | HyperX 暗影精灵 MAX 16 酷睿版 | `16-ah1` | **`8E9A`** | 🟡 已适配，待实测 |
|  | HyperX 暗影精灵 MAX 16 锐龙版 | `16-ak1` | `8E9F` | ⚪ 未适配 |
|  | **HyperX 暗影精灵 PRO 16 锐龙版** | `16-ap1` | **`8F06`** | ✅ 已验证 |
|  |  | `16-ap1` | `8F21` | ⚪ 未适配 |
|  | HyperX 暗影精灵 PRO 16 酷睿版 | `16-am2` | `8F1C` `8F1D` | ⚪ 未适配 |
|  | HyperX 暗影精灵 PRO 15 | `15-ga0` | `8EDD` `8EDF` `8F5C` | ⚪ 未适配 |
|  | HyperX OMEN 15 † | `15-gb0` | `8EEC` `8EEF` | ⚪ 未适配 |
| **2025** | **暗影精灵 MAX 16 酷睿版** | `16-ah0` | **`8D41`** | 🟢 实机联调通过 |
|  |  | `16-ah0` | `8D42` | ⚪ 未适配 |
|  | 暗影精灵 MAX 16 锐龙版 | `16-ak0` | `8D87` `8D88` `8DD6` | ⚪ 未适配 |
|  | **暗影精灵 11 酷睿版** | `16-am0` | **`8D3F`** | 🟢 实机联调通过 |
|  |  | `16-am0` | `8D2D` `8D2F` | ⚪ 未适配 |
|  |  | `16-am1` | `8E71` | ⚪ 未适配 |
|  | **暗影精灵 11 锐龙版** | `16-ap0` | **`8E35`** | 🟢 实机联调通过 |
|  |  | `16-ap0` | `8D24` `8D26` | ⚪ 未适配 |
|  | 暗影精灵 11 Slim 14 | `14-fb1` | `8E41` | ⚪ 未适配 |
|  | 暗影精灵乐享版 | `16-ae0` | `8CC0` | ⚪ 未适配 |
|  | OMEN Slim 16 † | `16-an0` | `8D40` | ⚪ 未适配 |
|  | OMEN 17 † | `17-db1` | `8E10` | ⚪ 未适配 |
| **2024** | 暗影精灵 10 | `16-wf1` | `8C76` `8C77` `8C78` | ⚪ 未适配 |
|  | OMEN 16 锐龙版 † | `16-xd0` | `8BCD` | ⚪ 未适配 |
|  | OMEN Transcend 14 † | `14-fb0` | `8C58` | ⚪ 未适配 |
|  | OMEN Transcend 16 † | `16-u1` | `8C4D` | ⚪ 未适配 |
| **2023** | 暗影精灵 9 酷睿版 | `16-wf0` | `8BAA` `8BAB` `8BAC` | ⚪ 未适配 |
|  |  | `16-wd0` | `8BA9` | ⚪ 未适配 |
|  | 暗影精灵 9 锐龙版 | `16-xf0` | `8BCA` | ⚪ 未适配 |
|  | 暗影精灵 9 Plus | `17-ck2` | `8BAD` | ⚪ 未适配 |
|  | OMEN Transcend 16 † | `16-u0` | `8BB3` | ⚪ 未适配 |
| **2022** | 暗影精灵 8 | `16-b1` | `8A13` `8A14` | ⚪ 未适配 |
|  | 暗影精灵 8 Pro 酷睿版 | `16-k0` | `8A4C` `8A4D` | ⚪ 未适配 |
|  | 暗影精灵 8 Pro 锐龙版 | `16-n0` | `8A42` `8A43` `8A44` | ⚪ 未适配 |
|  | 暗影精灵 8 Plus | `17-ck1` | `8A17` `8A18` | ⚪ 未适配 |
| **2021** | 暗影精灵 7 酷睿版 | `16-b0` | `88F4` `8901` | ⚪ 未适配 |
|  | 暗影精灵 7 锐龙版 | `16-c0` | `8902` `8912` | ⚪ 未适配 |
|  | 暗影精灵 7 Plus | `17-ck0` | `88F7` `88FE` | ⚪ 未适配 |
| **2020 及更早** | 暗影精灵 6 及更早机型 | `15-ek` / `15-en` / `15-dh` / `15-dc` / `17-cb` 等 | `878A` `878C` `8786` `8787` `8788` `8600` `8574` `8603` 等 | ⛔ 暂无计划 |

† 国行名称未核实，这里用国际版名称。

未适配机型的主板 ID 整理自 [Linux hp-wmi 驱动](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/hp/hp-wmi.c)、[OmenCore](https://github.com/theantipopau/omencore)、[OmenMon-Reborn](https://github.com/seakyy/OmenMon-Reborn) 与 [OHMAN](https://github.com/P4R1H/ohman) 的公开资料，可能有遗漏，以本机查询结果为准。

**想适配你的机型？** 在管理员 PowerShell 中运行 [`scripts/AXION-Hardware-Probe.ps1`](scripts/AXION-Hardware-Probe.ps1)，只读采集硬件信息，再把生成的压缩包提交到 [Issues](https://github.com/xiaoyizpast/AXION/issues)。提交前请检查内容，去掉你不想公开的信息。

### 已适配机型的参数

| 主板 ID | 适配状态 | 对应机型与参考配置 | 功耗墙 (`PL1/PL2` · `TPP`) | 风扇与散热 | 灯光与显卡切换 |
| --- | --- | --- | --- | --- | --- |
| **`8F06`** | **已验证 (`verified`)** | HP OMEN 16 锐龙版 (`16-ap1xxx`, BIOS `F.04`)<br/>R9 9955HX + RTX 5060 / 5070 Laptop | `15–105 W`<br/>`60–102 W` | 双扇 `5400 RPM`<br/>支持逆转除尘 | 四区 RGB（Dojo/Basic 9 种动效）<br/>支持混合 / 独显直连 / 纯核显 |
| **`8D41`** | **实验性 · 实机联调通过** | HP OMEN MAX 16 2025 (`16-ah0xxx`, BIOS `F.24`)<br/>Core Ultra 9 275HX + RTX 5070 Ti (`80/140 W`) | `15–160 W`<br/>`95–240 W` | 双扇 `6000 / 5800 RPM`<br/>原生 `GM27(1)` 强冷 · 除尘锁定 | **双路独立控制**：Darfon HID 单键 RGB + WMI D 面灯带<br/>支持 **Advanced Optimus (`2`)** |
| **`8D3F`** | **实验性 · 实机联调通过** | HP OMEN 16 / 暗影精灵 11 酷睿版 (`16-am0xxx`, BIOS `F.13`)<br/>i7-14650HX + RTX 5060 (`80/115 W`) | `15–150 W`<br/>`45–195 W` | 双扇 `5300 RPM`<br/>原生 `GM27(1)` 强冷 · 无逆转除尘 | **全键盘单色白光背光**（开关 + 亮度）<br/>支持 **Advanced Optimus (`2`)** |
| **`8E35`** | **实验性 · 实机联调通过** | HP OMEN 16 / 暗影精灵 11 锐龙版 (`16-ap0xxx`, BIOS `F.08`)<br/>R9 8945HX + RTX 5060 (`80/115 W`) | `PL1 15–120 W`<br/>`PL2 15–130 W`<br/>`TPP 45–195 W` | 双扇 `4800 / 5100 RPM`<br/>原生 `GM27(1)` 强冷 · 无逆转除尘 | **四区 WMI RGB**（自动 Basic `LM03` 静态 + 9 种动效 + 亮度缩放）<br/>支持 **Advanced Optimus (`2`)** |
| **`8E9A`** | **实验性 · 已适配，待实测** | HP HyperX OMEN MAX 16 2026 (`16-ah1xxx`, BIOS `F.05`)<br/>Core Ultra 9 290HX Plus + RTX 5090 (`95/175 W`)<br/>另有 Ultra 7 270HX Plus + RTX 5070 Ti 版本 | `15–160 W`<br/>`60–240 W` | 三风扇 `6400 / 6400 RPM` + 第三扇 `8100 RPM`<br/>原生 `GM27(1)` 强冷 · 除尘锁定 | **双路独立控制**：Darfon HID 单键 RGB + WMI 灯带<br/>支持 **Advanced Optimus (`2`)** |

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
| **系统与权限** | Windows x64，依赖系统自带 .NET Framework 4.8。实机模式需要管理员权限；S0 现代待机机型（`8D41` / `8D3F` / `8E9A`）自动启用 Win11 Power Overlay 电源联动 |
| **防冲突与一键暂止** | 自动检测 OGH 后台进程与 `HPOmenCap` 系统服务，首页提供一键暂止入口，避免多软件同时抢控风扇与功耗；冷启动自动同步当前预设功耗 |
| **CPU 遥测与 PawnIO** | 随包内置官方签名 [PawnIO](https://pawnio.eu/) 模块（`modules\AMDFamily17.bin` / `RyzenSMU.bin` / `IntelMSR.bin`，Intel 仅核对并压低封装功耗墙 `0x610`，其余寄存器只读），不含驱动本体；安装官方驱动后支持在「设置与诊断」免重启热重连，未安装时自动回退 Windows 原生无驱 `% Processor Performance` + `Energy Meter (RAPL)` 遥测 |
| **Intel 功耗墙核对**（1.5.4 新增） | 适用于 `8D41` / `8D3F` / `8E9A`，需安装 PawnIO。主板接口返回成功不代表 CPU 已执行限制，因此每秒核对 CPU 自身的功耗墙，偏高时压低并读回确认，结果显示在首页「系统资源」。没有 PawnIO 时只能请求固件限制。**此功能待实机验证** |
| **GPU 遥测** | 通过 NVIDIA 驱动自带 NVML 动态读取型号、温度、功耗、核心频率与默认/最大 TGP |
| **分机型软件内更新** | 「设置 → 检查更新」按当前主板 ID 与通道（`verified` / `experimental`）自动筛选 GitHub Release 并强制校验 SHA-256，已验证机型默认不误收实验版 |
| **配置完全隔离** | 实机配置、模拟配置与日志按主板独立保存于 `%LOCALAPPDATA%\AXION\Profiles\HP-<BoardId>`（如 `HP-8F06`、`HP-8D41`、`HP-8D3F`、`HP-8E35`、`HP-8E9A`），绝不跨机型混用 |

## 第一次运行

| 目的 | 操作 |
| --- | --- |
| **安全预览界面** | 解压便携包后双击 `Run-AXION-Sim.bat`（或指定机型模拟：`Run-AXION-Sim-8D41.bat` / `Run-AXION-Sim-8D3F.bat` / `Run-AXION-Sim-8E35.bat` / `Run-AXION-Sim-8E9A.bat`），确认标题栏显示「模拟模式」 |
| **实机使用** | 确认主板在支持列表内，退出或暂止其他控扇软件，再运行 `AXION.exe`（从强制模拟切回实机请用 `Run-AXION-Admin.bat`） |
| **安装到系统** | 运行 `AXION-Setup-v1.5.5-x64.exe`，默认安装到 `Program Files\AXION` 并自带 `modules\` 模块目录 |
| **安全退出** | 先切回「自动」控扇，确认转速与温度正常后再从托盘菜单退出（直接点右上角关闭默认最小化至托盘） |

> 当前发行版未进行商业代码签名，请仅从本仓库 [Releases](https://github.com/xiaoyizpast/AXION/releases) 下载并核对 `SHA256SUMS.txt`，切勿为此关闭 Windows 安全防护。

## 普通模式与高级模式

- **普通模式**：提供系统总览、四档切换（节能 / 平衡 / 狂暴 / 大师）、大师模式基础功耗滑条、自动/强冷风扇控制、对应机型的键盘/灯带控制与软件更新。
- **强冷**：按当前主板硬件上限触发全速散热（`8F06` 5400 RPM、`8D41` 原生 `GM27(1)` 6000/5800 RPM、`8D3F` 原生 `GM27(1)` 5300 RPM、`8E35` 原生 `GM27(1)` 4800/5100 RPM、`8E9A` 原生 `GM27(1)` 6400 RPM）；再次点击或切换「自动」即交还 BIOS 控扇。
- **高级模式**：1.5.4 修订了使用条款，已开启的用户升级后会先回到普通模式，在设置中重新同意即可恢复，原有配置会保留。在设置中阅读免责条款与风险提示并双确认重启后开启，解锁手动精准定速、自定义温控曲线、自定义性能预设增删、功耗墙与频率/显卡高级调节。Win 键锁每次启动默认关闭。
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

打包安装程序、便携压缩包并运行全套本地验收（比对版本号、SHA-256、嵌入式主板档案、双守护退出码、46 组自动化自检与 WPF 渲染烟雾测试，不会写入实体硬件）：

```powershell
.\build-installer.ps1
.\verify-release.ps1
```

## 验证范围与问题反馈

当前版本包含 **46 组自动化自检**（覆盖五主板 `8F06`/`8D41`/`8D3F`/`8E35`/`8E9A` 边界与隔离护栏、固件回退锁存与除尘故障中止、Darfon `0D62:54BF` 单键 HID 构帧、单色白光背光与无 Dojo 四区 Basic 路由、Intel MSR 解码与功耗墙核对、条款修订后的重新同意、无驱 CPU 遥测、自定义预设增删与分机型更新路由）与 WPF 全页面渲染烟雾测试。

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
