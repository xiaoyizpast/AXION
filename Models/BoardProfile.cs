using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace AXION.Models
{
    /// <summary>
    /// 多机型硬件档案模型：将功耗上限、风扇转速边界、MUX 支持、Intel/AMD 差异与实验性写入护栏按主板 ID 解耦。
    /// </summary>
    public sealed class BoardProfile
    {
        public string BoardId { get; set; }
        public string Status { get; set; }               // "verified" | "experimental"
        public string DeviceLabel { get; set; }
        public string DisplayName { get; set; }
        public string PlatformCodename { get; set; }
        public string CpuVendor { get; set; }            // "AMD" | "Intel"
        public string CpuModelHint { get; set; }
        public string GpuModelHint { get; set; }
        public int GpuDefaultTgpW { get; set; }
        public int GpuMaxTgpW { get; set; }

        public int Pl1MinW { get; set; }
        public int Pl1MaxW { get; set; }
        public int Pl2MinW { get; set; }
        public int Pl2MaxW { get; set; }
        public int TppMinW { get; set; }
        public int TppMaxW { get; set; }

        public int FanMinNonZero100Rpm { get; set; }
        public int FanMaxSafe100Rpm { get; set; }
        public int FanMaxGpu100Rpm { get; set; }
        public int FanBoostTarget100Rpm { get; set; }
        public int FanEmergencyCpu100Rpm { get; set; }
        public int FanEmergencyGpu100Rpm { get; set; }

        /// <summary>第三风扇运行转速（0 = 该机型只有双扇）。固件表只有停转与这一档。</summary>
        public int ThirdFanRun100Rpm { get; set; }
        public int ThirdFanStartCpu100Rpm { get; set; }
        public int ThirdFanStartGpu100Rpm { get; set; }

        public int IrThrottleMinC { get; set; }
        public int IrThrottleMaxC { get; set; }
        public int IrDefaultThresholdC { get; set; }

        public bool SupportsAdvancedOptimus { get; set; }
        /// <summary>固件不提供 Hybrid(0)，写入会被拒绝（GM28[7]=0x0D 且机主确认）。</summary>
        public bool LacksHybridMux { get; set; }
        public bool CleanCreekWriteAllowed { get; set; }
        public bool SupportsAmdCppc { get; set; }
        public bool SupportsAmdCurveOptimizer { get; set; }
        public bool UsePowerOverlay { get; set; }
        public bool HasPerKeyRgb { get; set; }
        public bool HasChassisLightBar { get; set; }
        public bool WmiControlsChassisLightBarOnly { get; set; }
        public bool IsSingleColorBacklightOnly { get; set; }
        public bool SupportsDojoLighting { get; set; }
        public byte UnleashedModeByte { get; set; }
        public bool UseTwoByteThermalMode { get; set; }
        public bool UseNativeMaxFanForBoost { get; set; }
        public bool RequiresUnleashedModeForManualFan { get; set; }
        public int PostModeSwitchDelayMs { get; set; }
        public bool SplitPowerLimitAndTppWrites { get; set; }

        public bool IsIntel { get { return string.Equals(CpuVendor, "Intel", StringComparison.OrdinalIgnoreCase); } }
        public bool IsAmd { get { return !IsIntel; } }
        public bool IsVerified { get { return string.Equals(Status, "verified", StringComparison.OrdinalIgnoreCase); } }
        public bool IsExperimental { get { return !IsVerified; } }
        public string StatusLabel { get { return IsVerified ? "已验证" : "实验性"; } }
        public string SidebarBadge { get { return IsVerified ? BoardId : (BoardId + " · 实验性"); } }
        public string LightingNavTitle { get { return WmiControlsChassisLightBarOnly ? "灯光控制" : "键盘灯光"; } }

        public bool HasThirdFan { get { return ThirdFanRun100Rpm > 0; } }

        /// <summary>按固件风扇表换算第三风扇目标；两把主风扇都交还 BIOS 时一并归零。</summary>
        public int ResolveThirdFan100Rpm(int cpu100, int gpu100)
        {
            if (!HasThirdFan) return 0;
            return cpu100 >= ThirdFanStartCpu100Rpm || gpu100 >= ThirdFanStartGpu100Rpm ? ThirdFanRun100Rpm : 0;
        }

        public static BoardProfile CreateDefault8F06()
        {
            return new BoardProfile
            {
                BoardId = "8F06",
                Status = "verified",
                DeviceLabel = "OMEN 16",
                DisplayName = "HP OMEN 16 (8F06)",
                PlatformCodename = "Khalilah_FR_N22RX4X6",
                CpuVendor = "AMD",
                CpuModelHint = "AMD Ryzen 9 9955HX",
                GpuModelHint = "NVIDIA GeForce Laptop GPU",
                GpuDefaultTgpW = 80,
                GpuMaxTgpW = 115,
                Pl1MinW = 15,
                Pl1MaxW = 105,
                Pl2MinW = 15,
                Pl2MaxW = 105,
                TppMinW = 60,
                TppMaxW = 102,
                FanMinNonZero100Rpm = 15,
                FanMaxSafe100Rpm = 54,
                FanMaxGpu100Rpm = 54,
                FanBoostTarget100Rpm = 50,
                FanEmergencyCpu100Rpm = 50,
                FanEmergencyGpu100Rpm = 52,
                IrThrottleMinC = 42,
                IrThrottleMaxC = 54,
                IrDefaultThresholdC = 52,
                SupportsAdvancedOptimus = false,
                CleanCreekWriteAllowed = true,
                SupportsAmdCppc = true,
                SupportsAmdCurveOptimizer = true,
                UsePowerOverlay = false,
                HasPerKeyRgb = false,
                HasChassisLightBar = false,
                WmiControlsChassisLightBarOnly = false,
                IsSingleColorBacklightOnly = false,
                SupportsDojoLighting = true,
                UnleashedModeByte = (byte)ThermalMode.Unleashed_L8,
                UseTwoByteThermalMode = false,
                UseNativeMaxFanForBoost = false,
                RequiresUnleashedModeForManualFan = false,
                PostModeSwitchDelayMs = 300,
                SplitPowerLimitAndTppWrites = false
            };
        }

        public static BoardProfile CreateDefault8D41()
        {
            return new BoardProfile
            {
                BoardId = "8D41",
                Status = "experimental",
                DeviceLabel = "OMEN MAX 16",
                DisplayName = "HP OMEN MAX 16 2025 (8D41)",
                PlatformCodename = "OMEN_MAX_16_ah0xxx",
                CpuVendor = "Intel",
                CpuModelHint = "Intel Core Ultra 9 275HX",
                GpuModelHint = "NVIDIA GeForce RTX 5070 Ti Laptop GPU",
                GpuDefaultTgpW = 80,
                GpuMaxTgpW = 140,
                Pl1MinW = 15,
                Pl1MaxW = 160,
                Pl2MinW = 15,
                Pl2MaxW = 160,
                TppMinW = 95,
                TppMaxW = 240,
                FanMinNonZero100Rpm = 19,
                FanMaxSafe100Rpm = 60,
                FanMaxGpu100Rpm = 58,
                FanBoostTarget100Rpm = 60,
                FanEmergencyCpu100Rpm = 56,
                FanEmergencyGpu100Rpm = 58,
                IrThrottleMinC = 45,
                IrThrottleMaxC = 60,
                IrDefaultThresholdC = 55,
                SupportsAdvancedOptimus = true,
                CleanCreekWriteAllowed = false,
                SupportsAmdCppc = false,
                SupportsAmdCurveOptimizer = false,
                UsePowerOverlay = true,
                HasPerKeyRgb = true,
                HasChassisLightBar = true,
                WmiControlsChassisLightBarOnly = true,
                IsSingleColorBacklightOnly = false,
                SupportsDojoLighting = true,
                // 8D41 远程 SSH 实机实锤 (BIOS F.24 / EC 38.46 + OmenSuperHub 对照)：
                // 1. GM1A 必须仅发 2 字节 {0xFF, mode}（发第 3 字节 0x01 会将 EC 控扇状态机锁死 ~120s！）；
                // 2. 强冷走原生 GM27(1)，手动/曲线走 GM27(0)+GM2E（CPU<=60, GPU<=58 对齐 ACPI CPUF/GPUF）；
                // 3. 性能/大师模式走 L7 (0x31) + 1000ms 延迟 + 分离写 PL1/PL2 与 TPP + 定时 GM10 保活。
                UnleashedModeByte = (byte)ThermalMode.Performance_L7,
                UseTwoByteThermalMode = true,
                UseNativeMaxFanForBoost = true,
                RequiresUnleashedModeForManualFan = false,
                PostModeSwitchDelayMs = 1000,
                SplitPowerLimitAndTppWrites = true
            };
        }

        public static BoardProfile CreateDefault8D3F()
        {
            return new BoardProfile
            {
                BoardId = "8D3F",
                Status = "experimental",
                DeviceLabel = "OMEN 16 (暗影精灵11)",
                DisplayName = "HP OMEN 16 2025 (8D3F)",
                PlatformCodename = "OMEN_16_am0xxx",
                CpuVendor = "Intel",
                CpuModelHint = "Intel Core i7-14650HX",
                GpuModelHint = "NVIDIA GeForce RTX 5060 Laptop GPU",
                GpuDefaultTgpW = 80,
                GpuMaxTgpW = 115,
                Pl1MinW = 15,
                Pl1MaxW = 150,
                Pl2MinW = 15,
                Pl2MaxW = 150,
                TppMinW = 45,
                TppMaxW = 195,
                FanMinNonZero100Rpm = 19,
                FanMaxSafe100Rpm = 53,
                FanMaxGpu100Rpm = 53,
                FanBoostTarget100Rpm = 53,
                FanEmergencyCpu100Rpm = 53,
                FanEmergencyGpu100Rpm = 53,
                IrThrottleMinC = 45,
                IrThrottleMaxC = 58,
                IrDefaultThresholdC = 52,
                SupportsAdvancedOptimus = true,
                LacksHybridMux = true,
                CleanCreekWriteAllowed = false,
                SupportsAmdCppc = false,
                SupportsAmdCurveOptimizer = false,
                UsePowerOverlay = true,
                HasPerKeyRgb = false,
                HasChassisLightBar = false,
                WmiControlsChassisLightBarOnly = false,
                IsSingleColorBacklightOnly = true,
                SupportsDojoLighting = true,
                // 8D3F 远程 SSH 实机实锤 (BIOS F.13 / EC 77.34 + GM28=E6 00 35 01 03 C8 01 0D 2D 13):
                // 1. 230W 适配器，GM28[4]=0x03 (无 L8 解锁) -> 狂暴/大师使用纯 2 字节 GM1A(0xFF, 0x31)；
                // 2. 强冷走原生 GM27(1) (~5208/5300 RPM，对齐 GM28[2]=0x35)，手动/曲线走 GM27(0)+GM2E；
                // 3. 切档后 1200ms 再拆分写 GM29(PL1/PL2) 与 TPP(45..195W)，避免 EC 异步回写回 55W；
                // 4. 全键盘单色白光不分区 (LM01=0x06)，走 0x20009/0x05 亮度开关，无灯带且不支持逆转除尘。
                UnleashedModeByte = (byte)ThermalMode.Performance_L7,
                UseTwoByteThermalMode = true,
                UseNativeMaxFanForBoost = true,
                RequiresUnleashedModeForManualFan = false,
                PostModeSwitchDelayMs = 1200,
                SplitPowerLimitAndTppWrites = true
            };
        }

        public static BoardProfile CreateDefault8E9A()
        {
            return new BoardProfile
            {
                BoardId = "8E9A",
                Status = "experimental",
                DeviceLabel = "OMEN MAX 16",
                DisplayName = "HP HyperX OMEN MAX 16 2026 (8E9A)",
                PlatformCodename = "OMEN_MAX_16_ah1xxx",
                CpuVendor = "Intel",
                CpuModelHint = "Intel Core Ultra 9 290HX Plus",
                GpuModelHint = "NVIDIA GeForce RTX 5090 Laptop GPU",
                GpuDefaultTgpW = 95,
                GpuMaxTgpW = 175,
                Pl1MinW = 15,
                Pl1MaxW = 160,
                Pl2MinW = 15,
                Pl2MaxW = 160,
                TppMinW = 60,
                TppMaxW = 240,
                FanMinNonZero100Rpm = 20,
                FanMaxSafe100Rpm = 64,
                FanMaxGpu100Rpm = 64,
                FanBoostTarget100Rpm = 64,
                FanEmergencyCpu100Rpm = 60,
                FanEmergencyGpu100Rpm = 60,
                ThirdFanRun100Rpm = 81,
                ThirdFanStartCpu100Rpm = 39,
                ThirdFanStartGpu100Rpm = 37,
                IrThrottleMinC = 45,
                IrThrottleMaxC = 60,
                IrDefaultThresholdC = 55,
                SupportsAdvancedOptimus = true,
                LacksHybridMux = true,
                CleanCreekWriteAllowed = false,
                SupportsAmdCppc = false,
                SupportsAmdCurveOptimizer = false,
                UsePowerOverlay = true,
                HasPerKeyRgb = true,
                HasChassisLightBar = true,
                WmiControlsChassisLightBarOnly = true,
                IsSingleColorBacklightOnly = false,
                SupportsDojoLighting = true,
                // 8E9A 只读探测包 + 固件反编译 (BIOS F.05 / EC 95.21 + GM28=CC 01 32 01 13 D1 01 0D 3C 13 0F 02)，尚无实机写入验证：
                // 1. 固件实据：460W 适配器、TPP 下限 GM28[8]=0x3C=60W、三风扇、GM2F 风扇表上限 CPU/GPU 均为 0x40=6400 RPM；
                // 2. 第三风扇在固件表中只有 0 / 8100 RPM 两档，CPU 3900 / GPU 3700 RPM 起转，GM2E 因此发送第 3 字节；
                // 3. 沿用同平台上一代 8D41 的保守值：PL 上限 160W、TPP 上限 240W、IR 45..60°C、2 字节 GM1A、L7 大师档、1000ms 延迟与分离写入。
                UnleashedModeByte = (byte)ThermalMode.Performance_L7,
                UseTwoByteThermalMode = true,
                UseNativeMaxFanForBoost = true,
                RequiresUnleashedModeForManualFan = false,
                PostModeSwitchDelayMs = 1000,
                SplitPowerLimitAndTppWrites = true
            };
        }

        public static BoardProfile CreateDefault8E35()
        {
            return new BoardProfile
            {
                BoardId = "8E35",
                Status = "experimental",
                DeviceLabel = "OMEN 16 (暗影精灵11 锐龙)",
                DisplayName = "HP OMEN 16 2025 (8E35)",
                PlatformCodename = "OMEN_16_ap0xxx",
                CpuVendor = "AMD",
                CpuModelHint = "AMD Ryzen 9 8945HX",
                GpuModelHint = "NVIDIA GeForce RTX 5060 Laptop GPU",
                GpuDefaultTgpW = 80,
                GpuMaxTgpW = 115,
                Pl1MinW = 15,
                Pl1MaxW = 120,
                Pl2MinW = 15,
                Pl2MaxW = 130,
                TppMinW = 45,
                TppMaxW = 195,
                FanMinNonZero100Rpm = 16,
                FanMaxSafe100Rpm = 48,
                FanMaxGpu100Rpm = 51,
                FanBoostTarget100Rpm = 48,
                FanEmergencyCpu100Rpm = 48,
                FanEmergencyGpu100Rpm = 51,
                IrThrottleMinC = 42,
                IrThrottleMaxC = 54,
                IrDefaultThresholdC = 50,
                SupportsAdvancedOptimus = true,
                CleanCreekWriteAllowed = false,
                SupportsAmdCppc = true,
                SupportsAmdCurveOptimizer = true,
                UsePowerOverlay = false,
                HasPerKeyRgb = false,
                HasChassisLightBar = false,
                WmiControlsChassisLightBarOnly = false,
                IsSingleColorBacklightOnly = false,
                SupportsDojoLighting = false,
                // 8E35 远程 SSH 实机与 DSDT 反编译实锤 (BIOS F.08 / EC 99.20 + GM28=E6 00 2D 01 0B 00 01 07 2D):
                // 1. 230W 适配器，GM28[4]=0x0B (无 L8 解锁) -> 狂暴/大师使用纯 2 字节 GM1A(0xFF, 0x31) + 1000ms + 拆分写 GM29；
                // 2. 强冷走原生 GM27(1) (实测稳态 4813/5133 RPM，对齐 DSDT P1F1=0x30 / P1F2=0x33)；手动走 GM27(0)+GM2E；
                // 3. 四区 WMI RGB (LM02/LM03/LM04/LM05)，DSDT 中 LM0B(Dojo) 为空桩，须自动走 BasicFourZone(LM03) 驱动静态与 9 种动态灯效；
                // 4. GM35/36 返回 RC=5，不支持逆转除尘。
                UnleashedModeByte = (byte)ThermalMode.Performance_L7,
                UseTwoByteThermalMode = true,
                UseNativeMaxFanForBoost = true,
                RequiresUnleashedModeForManualFan = false,
                PostModeSwitchDelayMs = 1000,
                SplitPowerLimitAndTppWrites = true
            };
        }
    }

    public static class BoardProfileRegistry
    {
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, BoardProfile> _profiles = new Dictionary<string, BoardProfile>(StringComparer.OrdinalIgnoreCase);
        private static BoardProfile _active;
        private static bool _pinnedForSimulation;

        static BoardProfileRegistry()
        {
            BoardProfile p8f06 = BoardProfile.CreateDefault8F06();
            BoardProfile p8d41 = BoardProfile.CreateDefault8D41();
            BoardProfile p8d3f = BoardProfile.CreateDefault8D3F();
            BoardProfile p8e35 = BoardProfile.CreateDefault8E35();
            BoardProfile p8e9a = BoardProfile.CreateDefault8E9A();
            ApplyEmbeddedJsonOverlay("AXION.Profiles.HP-8F06.json", p8f06);
            ApplyEmbeddedJsonOverlay("AXION.Profiles.HP-8D41.json", p8d41);
            ApplyEmbeddedJsonOverlay("AXION.Profiles.HP-8D3F.json", p8d3f);
            ApplyEmbeddedJsonOverlay("AXION.Profiles.HP-8E35.json", p8e35);
            ApplyEmbeddedJsonOverlay("AXION.Profiles.HP-8E9A.json", p8e9a);
            _profiles[p8f06.BoardId] = p8f06;
            _profiles[p8d41.BoardId] = p8d41;
            _profiles[p8d3f.BoardId] = p8d3f;
            _profiles[p8e35.BoardId] = p8e35;
            _profiles[p8e9a.BoardId] = p8e9a;
            _active = p8f06;
        }

        public static BoardProfile Active
        {
            get { lock (_lock) { return _active; } }
        }

        public static bool IsSupportedBoard(string boardId)
        {
            if (string.IsNullOrWhiteSpace(boardId)) return false;
            lock (_lock) { return _profiles.ContainsKey(boardId.Trim()); }
        }

        public static BoardProfile GetByBoardId(string boardId)
        {
            if (string.IsNullOrWhiteSpace(boardId)) return null;
            lock (_lock)
            {
                BoardProfile p;
                return _profiles.TryGetValue(boardId.Trim(), out p) ? p : null;
            }
        }

        public static bool IsPinnedForSimulation
        {
            get { lock (_lock) { return _pinnedForSimulation; } }
        }

        public static bool PinSimulatedBoard(string boardId)
        {
            if (string.IsNullOrWhiteSpace(boardId)) return false;
            lock (_lock)
            {
                BoardProfile p;
                if (!_profiles.TryGetValue(boardId.Trim(), out p)) return false;
                _active = p;
                _pinnedForSimulation = true;
                ConfigStore.SetActiveBoardId(p.BoardId);
                return true;
            }
        }

        public static bool SelectBoard(string boardId)
        {
            if (string.IsNullOrWhiteSpace(boardId)) return false;
            lock (_lock)
            {
                if (_pinnedForSimulation) return true;
                BoardProfile p;
                if (!_profiles.TryGetValue(boardId.Trim(), out p)) return false;
                _active = p;
                ConfigStore.SetActiveBoardId(p.BoardId);
                return true;
            }
        }

        public static void ResetToDefault()
        {
            lock (_lock) { _pinnedForSimulation = false; }
            SelectBoard(HardwareConstants.ExpectedBoardId);
        }

        public static string GetSupportedBoardsSummary()
        {
            lock (_lock)
            {
                List<string> ids = new List<string>(_profiles.Keys);
                ids.Sort(StringComparer.OrdinalIgnoreCase);
                return string.Join(" / ", ids.ToArray());
            }
        }

        private static void ApplyEmbeddedJsonOverlay(string resourceName, BoardProfile target)
        {
            try
            {
                Assembly asm = typeof(BoardProfileRegistry).Assembly;
                using (Stream st = asm.GetManifestResourceStream(resourceName))
                {
                    if (st == null) return;
                    using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        JavaScriptSerializer js = new JavaScriptSerializer();
                        Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(json);
                        if (root == null) return;
                        string status = GetStr(root, "status");
                        if (!string.IsNullOrEmpty(status)) target.Status = status;

                        Dictionary<string, object> fan = GetDict(root, "fan");
                        if (fan != null)
                        {
                            int maxRpm = GetInt(fan, "maxSafeRpm", 0);
                            if (maxRpm >= 3000 && maxRpm <= 8000) target.FanMaxSafe100Rpm = maxRpm / 100;
                            int maxGpuRpm = GetInt(fan, "maxGpuRpm", 0);
                            if (maxGpuRpm >= 3000 && maxGpuRpm <= 8000) target.FanMaxGpu100Rpm = maxGpuRpm / 100;
                            int minRpm = GetInt(fan, "minNonZeroRpm", 0);
                            if (minRpm >= 1000 && minRpm <= 3000) target.FanMinNonZero100Rpm = minRpm / 100;
                            bool ccWrite;
                            if (TryGetBool(fan, "cleanCreekWriteAllowed", out ccWrite)) target.CleanCreekWriteAllowed = ccWrite;
                        }

                        Dictionary<string, object> pwr = GetDict(root, "powerLimits") ?? GetDict(root, "power");
                        if (pwr != null)
                        {
                            int pl1Min = GetInt(pwr, "pl1MinW", 0);
                            int pl1Max = GetInt(pwr, "pl1MaxW", 0);
                            int pl2Min = GetInt(pwr, "pl2MinW", 0);
                            int pl2Max = GetInt(pwr, "pl2MaxW", 0);
                            int tppMin = GetInt(pwr, "tppMinW", 0);
                            int tppMax = GetInt(pwr, "tppMaxW", 0);
                            int irMin = GetInt(pwr, "irThrottleMinC", GetInt(pwr, "irTempLimitMinC", 0));
                            int irMax = GetInt(pwr, "irThrottleMaxC", GetInt(pwr, "irTempLimitMaxC", 0));
                            if (pl1Min >= 10 && pl1Max >= pl1Min && pl1Max <= 250) { target.Pl1MinW = pl1Min; target.Pl1MaxW = pl1Max; }
                            if (pl2Min >= 10 && pl2Max >= pl2Min && pl2Max <= 250) { target.Pl2MinW = pl2Min; target.Pl2MaxW = pl2Max; }
                            if (tppMin >= 30 && tppMax >= tppMin && tppMax <= 250) { target.TppMinW = tppMin; target.TppMaxW = tppMax; }
                            if (irMin >= 35 && irMax >= irMin && irMax <= 70) { target.IrThrottleMinC = irMin; target.IrThrottleMaxC = irMax; }
                        }

                        Dictionary<string, object> gpu = GetDict(root, "gpu");
                        if (gpu != null)
                        {
                            int dTgp = GetInt(gpu, "defaultTgpW", 0);
                            int mTgp = GetInt(gpu, "maxTgpW", 0);
                            if (dTgp > 0) target.GpuDefaultTgpW = dTgp;
                            if (mTgp > 0) target.GpuMaxTgpW = mTgp;
                            bool advOpt;
                            if (TryGetBool(gpu, "supportsAdvancedOptimus", out advOpt)) target.SupportsAdvancedOptimus = advOpt;
                        }

                        Dictionary<string, object> light = GetDict(root, "lighting");
                        if (light != null)
                        {
                            bool singleColor;
                            if (TryGetBool(light, "isSingleColorBacklightOnly", out singleColor)) target.IsSingleColorBacklightOnly = singleColor;
                            bool dojoSupport;
                            if (TryGetBool(light, "supportsDojoLM0B", out dojoSupport)) target.SupportsDojoLighting = dojoSupport;
                        }
                    }
                }
            }
            catch { }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> root, string key)
        {
            object v;
            return (root != null && root.TryGetValue(key, out v)) ? v as Dictionary<string, object> : null;
        }

        private static string GetStr(Dictionary<string, object> root, string key)
        {
            object v;
            return (root != null && root.TryGetValue(key, out v) && v != null) ? v.ToString() : "";
        }

        private static int GetInt(Dictionary<string, object> root, string key, int fallback)
        {
            object v;
            if (root != null && root.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt32(v); } catch { }
            }
            return fallback;
        }

        private static bool TryGetBool(Dictionary<string, object> root, string key, out bool value)
        {
            value = false;
            object v;
            if (root != null && root.TryGetValue(key, out v) && v != null)
            {
                try { value = Convert.ToBoolean(v); return true; } catch { }
            }
            return false;
        }
    }
}
