# 重要声明与免责条款 (Disclaimer & Safety Notice)

在使用、编译或分发 **OMEN 8F06 Hub** 之前，请务必完整阅读以下声明：

## 1. 非官方与商标归属声明
- **本项目为独立的开源第三方工具，与 HP Inc.、HyperX、OMEN、AMD、NVIDIA 及 Microsoft 无任何官方关联、背书或授权关系。**
- 文中及界面中出现的 `HP`、`HyperX`、`OMEN`、`OMEN Gaming Hub`、`Ryzen`、`GeForce RTX`、`Windows` 等名称与商标均归各自权利人所有，仅用于指明硬件兼容性。
- 本项目在架构理念与 Windows 11 Fluent UI 设计上参考并致谢开源项目 [MasonDye/OmenXHub](https://github.com/MasonDye/OmenXHub)（及其上游 `OmenSuperHub` / `OmenMon` / `OmenCore`），底层 EC/MSR/SMU 访问依赖用户本机已安装的签名驱动 [PawnIO](https://pawnio.eu/)；**本项目不包含也不分发任何闭源 HP DLL 或第三方商业库**。

## 2. 严格限定目标机型
本程序全部 WMI 指令、EC 寄存器偏移、风扇 100-RPM 单位、功耗墙上限与 9955HX SMU 邮箱协议，均仅针对以下实机平台逆向验证与调校：
- **机型**：HP HyperX OMEN Gaming Laptop `16-ap1xxx`
- **主板 ID / 平台代号**：`8F06`（`Khalilah`，BIOS `F.04`）
- **核心配置**：AMD Ryzen 9 9955HX (Fire Range 双 CCD 16C/32T) + NVIDIA GeForce RTX 5060 Laptop GPU

> ⚠️ **严禁在未经核对 ACPI / EC 映射表的其他主板或机型上盲目以管理员实机模式运行**！不同主板的 EC 偏移与风扇单位可能不同，跨机型强行写入存在风扇失控或系统崩溃风险。非管理员模式下程序自动进入**安全模拟模式**（零硬件写入），可供界面体验与评估。

## 3. 硬件安全边界与使用风险自担
尽管本软件已在代码层内置多重硬性安全护栏，包括但不限于：
- 功耗墙强钳位（`PL1/PL2 ∈ [15, 105]W`、`TPP ∈ [60, 102]W`，禁止写入 `0xFF` 哨兵）；
- 风扇转速硬保护（`1500–5400 RPM` 钳位、拦截低速反弹与负值补码、**`CPU ≥ 95°C` 或 `GPU ≥ 87°C` 强制全速接管**、退出/崩溃/关机强制交回 BIOS 自动控扇）；
- MSR 写白名单红线（仅允许 `0xC00102B3 CPPC_REQ`，代码层物理禁止写入 Zen 5 禁区 `0xC0010064` 与 `AMD_ACPI` 持久化超频写入）；
- 9955HX SMU Curve Optimizer 默认关闭、仅写易失性邮箱（重启自动归零）、内置崩溃看门狗；
- CleanCreek 30 秒双扇逆转除尘 5 重温度/电源前置守卫与超温急停；
- RTX 5060 NVML 频率偏移严格钳位至 HP 官方区间（核心 `-200..+200 MHz` / 显存 `-200..+400 MHz`）；
- 6 大硬件通道独立防风暴熔断器（连续 3 次失败自动退避冷却）。

**然而，任何直接与 BIOS WMI、嵌入式控制器 (EC)、处理器 MSR/SMU 及显卡驱动交互的软件均存在固有风险**（包括但不限于降压过深引发低负载蓝屏重启、与官方 OGH 并存引发状态冲突、BIOS 未来更新改动 ACPI 接口等）。

本软件按 MIT 协议以 **“按现状 (AS IS)”** 方式提供，不附带任何明示或暗示的担保。**使用者须充分理解上述风险并自行承担使用本软件产生的一切直接或间接后果。**
