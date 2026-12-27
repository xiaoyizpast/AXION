# AXION 多主板硬件档案对照表

本目录记录了通过 `scripts/AXION-Hardware-Probe.ps1` 与机主实测收集的各主板真实参数。**未完成实机写入验证的主板必须保持 `status: "experimental"`，禁止盲目套用 `8F06` 的风扇/功耗/除尘写入参数。**

## `8F06` vs `8D41` 核心参数对照

| 项目 | `8F06`（`verified`） | `8D41`（`experimental`） |
| --- | --- | --- |
| 营销机型 | HyperX OMEN 16 (`16-ap1xxx`) | OMEN MAX 16 2025 (`16-ah0xxx`) |
| BIOS / EC | `F.04` / `19.21` | `F.24` / `38.46` |
| CPU | AMD Ryzen 9 9955HX (`16C/32T`, 双 CCD) | Intel Core Ultra 9 275HX (`24C/24T`, `8P+16E`) |
| 参考显卡 | RTX 5060 Laptop (`80–115W`) | RTX 5070 Ti Laptop (`80–140W`, 12 GB) |
| MUX (`01/52`) | `0 / 1 / 3`（不支持 `2`） | `0 / 1 / 2 / 3`（**支持 Advanced Optimus `2`**） |
| 官方档位 | 节能 / 平衡 / 狂暴 / 大师 | 节能 / 平衡 / 狂暴 / 大师（`Fn + P`） |
| PL1 / PL2 | `15–105 W` | **`15–160 W`**（支持下放至 `15 W` 低功耗静音档，高负载达 `160 W`） |
| 整机功耗预算 (TPP) | `60–102 W` | **`95–240 W`**（`GM28[0..1]=330W` 适配器、`GM28[8]=0x5F=95W` 最小 TPP、`SSDO NPCF OTPP=Arg0[3]*8` 对齐 OSH/OXH） |
| PL4 | 固定 `110 W` | **`169–240 W`**（`GM28[4]=0x13` Bit4=1，双字节 `GM37` `0x20`） |
| IccMax / 负载线 | — | **`200–300 A`** / **`GM28[9]=0x13` 3 档负载线**（`GM37` 子命令 15 / 13） |
| 机架温度限制 (IR) | `42–54 °C` | **`45–60 °C`**（`GM28[10]=0x0F` 四路传感器全部支持） |
| 电源模式联动 | 传统 Windows Power Plan | **Win11 Power Overlay**（仅自带「平衡」计划） |
| 风扇数量 / 上限 | 双扇 / `5400 RPM` | **双扇 / `6000 RPM`**（`GM11` 读数正常，`GM2D` 不支持） |
| 逆转除尘 (`GM2C`) | 支持 | 硬件掩码 `0x03`，OGH 有自清洁按钮（待实测转速字节） |
| 键盘与机身灯效 | 四区 RGB（Dojo `LM0B data[0]=0x01`） | **双路独立控制**：单键 RGB 键盘走 Darfon USB HID (`0D62:54BF MI_03` 65 字节协议，支持静/动效与开关)；机身 D 面灯带走 BIOS WMI `0x20009` (`LM0B data[0]=0x00 LightBar`) |
| CPU 传感与 PawnIO | `AMDFamily17.bin` + `RyzenSMU.bin` | 优先只读 `IntelMSR.bin`，缺失时自动回退 Windows 原生无驱 `Energy Meter` (RAPL W) + `% Processor Performance` (GHz) |
| 写入验证 | ✅ 已实机验证 | ⏳ 待验证（只读已全部验证） |

## 档案文件
- [`Profiles/HP-8F06.json`](../Profiles/HP-8F06.json)
- [`Profiles/HP-8D41.json`](../Profiles/HP-8D41.json)
