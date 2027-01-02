# AXION 多主板硬件档案对照表

本目录记录了通过 `scripts/AXION-Hardware-Probe.ps1` 与机主实测收集的各主板真实参数。**未完成实机写入验证的主板必须保持 `status: "experimental"`，禁止盲目套用 `8F06` 的风扇/功耗/除尘写入参数。**

## `8F06` vs `8D41` vs `8D3F` vs `8E35` vs `8E9A` 核心参数对照

| 项目 | `8F06`（`verified`） | `8D41`（`experimental`） | `8D3F`（`experimental`） | `8E35`（`experimental`） | `8E9A`（`experimental`） |
| --- | --- | --- | --- | --- | --- |
| 营销机型 | HyperX OMEN 16 (`16-ap1xxx`) | OMEN MAX 16 2025 (`16-ah0xxx`) | OMEN 16 2025 / 暗影精灵 11 Intel (`16-am0xxx`) | OMEN 16 2025 / 暗影精灵 11 锐龙版 (`16-ap0xxx`) | HyperX OMEN MAX 16 2026 (`16-ah1xxx`) |
| BIOS / EC | `F.04` / `19.21` | `F.24` / `38.46` | `F.13` / `77.34` | `F.08` / `99.20` | `F.05` / `95.21` |
| CPU | AMD Ryzen 9 9955HX (`16C/32T`, 双 CCD) | Intel Core Ultra 9 275HX (`24C/24T`, `8P+16E`) | Intel Core i7-14650HX (`16C/24T`, `8P+8E`) | AMD Ryzen 9 8945HX (`16C/32T`, 双 CCD) | Intel Core Ultra 9 290HX Plus (`24C/24T`, `8P+16E`) |
| 参考显卡 | RTX 5060 Laptop (`80–115W`) | RTX 5070 Ti Laptop (`80–140W`, 12 GB) | RTX 5060 Laptop (`80–115W`, 230W 适配器) | RTX 5060 Laptop (`80–115W`, 230W 适配器) | RTX 5090 Laptop (`95–175W`, 24 GB, 460W 适配器) |
| MUX (`01/52`) | `0 / 1 / 3`（不支持 `2`） | `0 / 1 / 2 / 3`（**支持 Advanced Optimus `2`**） | `1 / 2 / 3`（`GM28[7]=0x0D`，**支持 Advanced Optimus `2`**） | `0 / 1 / 2 / 3`（`GM28[7]=0x07`，**支持 Advanced Optimus `2`**） | `1 / 2 / 3`（`GM28[7]=0x0D`，无混合模式，**支持 Advanced Optimus `2`**） |
| 官方档位 | 节能 / 平衡 / 狂暴 / 大师 | 节能 / 平衡 / 狂暴 / 大师（`Fn + P`） | 节能 / 均衡 / 狂暴 / 大师（无 L8 解锁，走 2 字节 `GM1A 0x31`） | 节能 / 平衡 / 狂暴 / 大师（无 L8 解锁，走 2 字节 `GM1A 0x31`） | 节能 / 平衡 / 狂暴 / 大师（2 字节 `GM1A 0x31`；第三方工具实测可把显卡上限从 `95 W` 提到 `175 W`） |
| PL1 / PL2 | `15–105 W` | **`15–160 W`** | **`15–150 W`**（`GM29` 写 `150/150W` 实测 `GM2A` 精确回读 `0x96/0x96`） | **`PL1 15–120 W` / `PL2 15–130 W`**（`GM29 -> GM2A` 实测逐瓦精确回读） | `15–160 W`（沿用 `8D41`，未实测；只观测到 `GM2A` 回读 `125/125W`） |
| 整机功耗预算 (TPP) | `60–102 W` | **`95–240 W`**（330W 适配器） | **`45–195 W`**（`GM28[8]=0x2D=45W`，230W 适配器，实测 `0xC3=195W` 回读） | **`45–195 W`**（`GM28[8]=0x2D=45W`，230W 适配器，实测 `0xC3=195W` 回读） | `60–240 W`（下限来自 `GM28[8]=0x3C=60W`；上限沿用 `8D41`，未实测） |
| PL4 | 固定 `110 W` | **`169–240 W`**（双字节 `GM37` `0x20`） | 狂暴默认 `200 W`（`GM28[4]=0x03`, 单字节） | 由固件/SMU 管理（`GM28[4]=0x0B`） | 由固件管理，AXION 不写入 |
| 机架温度限制 (IR) | `42–54 °C` | **`45–60 °C`**（四路传感器） | 无独立 IR 传感器（`GM28[10]=0x00`, `GM39 RC=3`） | `42–54 °C`（`GM23` 机身传感器有效，`GM39 RC=3`） | `45–60 °C`（沿用 `8D41`；`GM23` 机身传感器可读） |
| 电源模式联动 | 传统 Windows Power Plan | **Win11 Power Overlay** | **Win11 Power Overlay**（S0 现代待机） | 传统 Windows Power Plan（平衡 / 高性能双方案） | **Win11 Power Overlay**（S0 现代待机） |
| 风扇数量 / 上限 | 双扇 / `5400 RPM` | **双扇 / `6000 / 5800 RPM`**（`GM27(1)` 强冷） | **双扇 / `5300 RPM`**（`GM28[2]=0x35`，`GM27(1)` 实测 `5208 RPM`，`GM2E` 精准定速） | **双扇 / `4800 / 5100 RPM`**（`DSDT P1F1=0x30 / P1F2=0x33`，`GM27(1)` 实测 `4813 / 5133 RPM`） | **三风扇 / `6400 / 6400 RPM` + 第三扇 `8100 RPM`**（固件风扇表 `GM2F`，第三方工具实测主风扇 `6360 / 6400 RPM`；第三扇按表随主风扇启停，写入未实测） |
| 逆转除尘 (`GM2C`) | 支持 | 硬件掩码 `0x03`（待实测转速字节） | **不支持**（`GM35/GM36 RC=5`，已锁定禁用） | **不支持**（`GM35/GM36 RC=5`，已锁定禁用） | 硬件掩码 `0x07`（已锁定禁用） |
| 键盘与机身灯效 | 四区 RGB（Dojo `LM0B data[0]=0x01`） | **双路独立控制**：Darfon HID 单键 RGB + WMI D 面灯带 | **全键盘单色白光背光**（`LM01=0x06`，`0x20009/0x05` 开关与亮度，无灯带） | **四区 WMI RGB**（`LM02/LM03/LM04/LM05`，`LM0B` 为空桩，自动走 Basic `LM03` 驱动静态 + 9 种动效与亮度缩放） | **双路独立控制**：Darfon HID `0D62:30BF` 单键 RGB + WMI 灯带（第三方工具实测可用 HID LampArray 控制；AXION 使用的 `MI_03` 接口未实测） |
| CPU 传感与 PawnIO | `AMDFamily17.bin` + `RyzenSMU.bin` | `IntelMSR.bin` 遥测与功耗墙核对 + 原生无驱 RAPL 回退 | `IntelMSR.bin` 遥测与功耗墙核对 + 原生无驱 RAPL 回退 | `AMDFamily17.bin` + `RyzenSMU.bin`（SMU `0.84.105.0` 实机直连） | `IntelMSR.bin` 遥测与功耗墙核对 + 原生无驱 RAPL 回退 |
| CPU 功耗墙核对 (`0x610`) | 不适用 (AMD) | 支持（需 PawnIO），待实测 | 支持（需 PawnIO），待实测 | 不适用 (AMD) | 支持（需 PawnIO），待实测 |
| 实机验证 | ✅ 已实机验证 | ✅ 远程 SSH 实机联调通过 | ✅ 远程 SSH 实机联调通过 | ✅ 远程 SSH 实机联调通过 | ⚠️ 只读探测包 + 固件反编译，并参考同机型公开实测；AXION 自身写入未实测 |

## 档案文件
- [`Profiles/HP-8F06.json`](../Profiles/HP-8F06.json)
- [`Profiles/HP-8D41.json`](../Profiles/HP-8D41.json)
- [`Profiles/HP-8D3F.json`](../Profiles/HP-8D3F.json)
- [`Profiles/HP-8E35.json`](../Profiles/HP-8E35.json)
- [`Profiles/HP-8E9A.json`](../Profiles/HP-8E9A.json)
