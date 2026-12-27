using System;
using System.Collections.Generic;

namespace AXION.Models
{
    public enum ThermalMode : byte
    {
        Balanced_L2 = 0x30,
        Performance_L7 = 0x31,
        Unleashed_L8 = 0x04
    }

    public enum GraphicsMode : int
    {
        Hybrid = 0,
        Discrete = 1,
        Optimus_UnsupportedOn8F06 = 2,
        UmaOnly = 3
    }

    public enum FanControlMode
    {
        AutoBios = 0,
        OfficialDefaultCurve = 1,
        OfficialPerformanceCurve = 2,
        OfficialUnleashedCurve = 3,
        CustomCurve = 4,
        ManualFixed = 5
    }

    public enum OmenKeyAction
    {
        ToggleWindow = 0,
        CyclePreset = 1,
        TogglePerformanceOverlay = 2,
        Disabled = 3
    }

    public enum ChannelHealth
    {
        Unknown = 0,
        Simulated = 1,
        Healthy = 2,
        Degraded = 3,
        CircuitOpen = 4,
        Unavailable = 5
    }

    public enum AlertSeverity
    {
        Info = 0,
        Success = 1,
        Warning = 2,
        Danger = 3
    }

    public class FanCurvePoint
    {
        public int TempC { get; set; }
        public int Speed100Rpm { get; set; } // 0 或 15..54 (单位 100 RPM)

        public FanCurvePoint() { }
        public FanCurvePoint(int tempC, int speed100Rpm)
        {
            TempC = tempC;
            Speed100Rpm = speed100Rpm;
        }
    }

    public class HysteresisCurveTable
    {
        public string Name { get; set; }
        public double LambdaIncrease { get; set; }
        public double LambdaDecrease { get; set; }
        public int[] CpuUpTemps { get; set; }
        public int[] CpuDownTemps { get; set; }
        public int[] CpuSpeeds { get; set; }
        public int[] GpuUpTemps { get; set; }
        public int[] GpuDownTemps { get; set; }
        public int[] GpuSpeeds { get; set; }
        public int[] IrTemps { get; set; }
        public int[] IrSpeeds { get; set; }
    }

    /// <summary>
    /// HP HyperX OMEN 16-ap1xxx (Board 8F06 / Khalilah / BIOS F.04) 实机验证硬件边界与官方参数表。
    /// 严禁随意放宽任何硬件上限常数。
    /// </summary>
    public static class HardwareConstants
    {
        public const string DeviceLabel = "OMEN 16";
        public const string GpuDisplayName = "NVIDIA 独显";
        public const string ExpectedBoardId = "8F06";
        public const string PlatformCodename = "Khalilah_FR_N22RX4X6";
        public const string CpuModelHint = "AMD Ryzen 9 9955HX";
        public const string GpuModelHint = "NVIDIA GeForce Laptop GPU";

        // PawnIO 驱动路径（本机已验证签名驱动）
        public const string PawnDllPath = @"C:\Program Files\PawnIO\PawnIOLib.dll";
        public const string PawnModulesDir = @"D:\macosefi\_acpi\pawnio\modules";

        // WMI hpqBIntM 命令通道
        public const uint WmiCmdBiosRead = 0x00000001;
        public const uint WmiCmdBiosWrite = 0x00000002;
        public const uint WmiCmdGaming = 0x00020008;
        public const uint WmiCmdLighting = 0x00020009;

        // 严格验证的 CPU 功耗边界 (单位: W)
        public const int Pl1MinW = 15;
        public const int Pl1MaxW = 105;
        public const int Pl2MinW = 15;
        public const int Pl2MaxW = 105;
        public const int Pl4FixedThresholdW = 110;
        public const int TppMinW = 60;
        public const int TppMaxW = 102;

        // 严格验证的 9955HX AMD CPPC (MSR 0xC00102B3) 边界
        public const int CppcLowestPerf = 37;
        public const int CppcLowestNonlinearPerf = 45;
        public const int CppcNominalPerf = 76;
        public const int CppcHighestPerf = 226;
        public const double CppcLinearMhzFactor = 28.65;

        // 严格验证的 9955HX Fire Range SMU 邮箱地址 & CO 边界
        public const uint SmuMp1Msg = 0x03B10530;
        public const uint SmuMp1Rsp = 0x03B1057C;
        public const uint SmuMp1Arg = 0x03B109C4;
        public const uint SmuPsmuMsg = 0x03B10524;
        public const uint SmuPsmuRsp = 0x03B10570;
        public const uint SmuPsmuArg = 0x03B10A40;
        public const uint SmuCmdMp1AllCoreCo = 0x36;
        public const uint SmuCmdPsmuAllCoreCo = 0x07;
        public const uint SmuCmdMp1PerCoreCo = 0x35;
        public const uint SmuCmdPsmuPerCoreCo = 0x06;
        public const int CoMinSafeOffset = -40;         // 绝对安全下限（防死机）
        public const int CoWarnThreshold = -15;         // 超过 -15 需二次确认
        public const int CoMaxSafeOffset = 0;           // 仅允许负压或 0，禁止正压加压
        public const int MaxPhysicalCores = 16;

        // 严格验证的 8F06 风扇边界 (单位: 100 RPM)
        public const int FanAutoValue = 0;
        public const int FanMinNonZero100Rpm = 15;      // 1500 RPM（低于 15 易引发 EC 反弹）
        public const int FanMaxSafe100Rpm = 54;         // 5400 RPM（官方 Unleashed 上限）
        public const int FanEmergencyCpu100Rpm = 50;    // 超温保护强拉 CPU 5000 RPM
        public const int FanEmergencyGpu100Rpm = 52;    // 超温保护强拉 GPU 5200 RPM

        // 温控熔断红线 (°C)
        public const int ThermalEmergencyCpuC = 95;
        public const int ThermalEmergencyGpuC = 87;
        public const int ThermalEmergencyClearCpuC = 88;
        public const int ThermalEmergencyClearGpuC = 80;
        public const int IrThrottleMinC = 42;
        public const int IrThrottleMaxC = 54;

        // CleanCreek 30s 双扇逆转除尘官方参数 (Khalilah_FR_N22RX4X6.json)
        public const int CleanCreekCpuSpeed = 37;       // +128 = 165
        public const int CleanCreekGpuSpeed = 39;       // +128 = 167
        public const byte CleanCreekStopByte = 127;
        public const int CleanCreekDurationSec = 30;
        public const int CleanCreekMaxCpuTempC = 65;
        public const int CleanCreekMaxGpuTempC = 80;
        public const int CleanCreekMaxIrTempC = 45;

        // 8F06 系列（RTX 5060 / 5070 等）安全超频边界与默认模拟/回退 TGP (实机优先使用 NVML 读回值)
        public const int GpuCoreOcMinMhz = -200;
        public const int GpuCoreOcMaxMhz = 200;
        public const int GpuMemOcMinMhz = -200;
        public const int GpuMemOcMaxMhz = 400;
        public const int GpuBaseTgpW = 80;
        public const int GpuMaxTgpW = 115;

        public static string FormatShortGpuName(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName)) return "未检测独显";
            string s = fullName.Trim();
            if (s.StartsWith("NVIDIA GeForce ", StringComparison.OrdinalIgnoreCase))
                s = s.Substring("NVIDIA GeForce ".Length);
            else if (s.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase))
                s = s.Substring("NVIDIA ".Length);
            if (s.EndsWith(" GPU", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - " GPU".Length);
            return s.Trim();
        }

        public static string ResolveGpuTgpSummary(bool ppab, int defaultLimitW, int maxLimitW)
        {
            if (ppab)
                return maxLimitW > 0 ? (maxLimitW + "W 动态增强") : "动态增强 TGP";
            return defaultLimitW > 0 ? (defaultLimitW + "W 标准") : "标准 TGP";
        }

        // 官方三档迟滞风扇表 (直取 Khalilah_FR_N22RX4X6.json)
        public static HysteresisCurveTable CreateOfficialDefaultCurve()
        {
            return new HysteresisCurveTable
            {
                Name = "官方均衡曲线 (Default)",
                LambdaIncrease = 0.05,
                LambdaDecrease = 0.7,
                CpuUpTemps = new int[] { 63, 66, 70, 74, 77, 80, 92, 94, 97 },
                CpuDownTemps = new int[] { 0, 60, 63, 67, 69, 72, 75, 83, 88 },
                CpuSpeeds = new int[] { 0, 15, 17, 19, 24, 27, 28, 28, 28 },
                GpuUpTemps = new int[] { 54, 56, 58, 62, 66, 68, 70, 72, 87 },
                GpuDownTemps = new int[] { 43, 49, 51, 55, 59, 61, 63, 65, 69 },
                GpuSpeeds = new int[] { 0, 15, 17, 19, 24, 27, 28, 28, 28 },
                IrTemps = new int[] { 41, 42, 43, 44, 45, 46 },
                IrSpeeds = new int[] { 0, 15, 17, 19, 24, 27 }
            };
        }

        public static HysteresisCurveTable CreateOfficialPerformanceCurve()
        {
            return new HysteresisCurveTable
            {
                Name = "官方狂暴曲线 (Performance)",
                LambdaIncrease = 0.07,
                LambdaDecrease = 0.5,
                CpuUpTemps = new int[] { 60, 66, 68, 70, 72, 76, 82, 90, 100 },
                CpuDownTemps = new int[] { 0, 53, 59, 63, 65, 67, 74, 80, 87 },
                CpuSpeeds = new int[] { 15, 17, 19, 24, 27, 28, 34, 39, 39 },
                GpuUpTemps = new int[] { 58, 62, 64, 66, 68, 70, 72, 78, 87 },
                GpuDownTemps = new int[] { 49, 56, 58, 60, 61, 63, 65, 67, 76 },
                GpuSpeeds = new int[] { 15, 17, 19, 24, 27, 28, 34, 39, 39 },
                IrTemps = new int[] { 32, 36, 37, 38, 42, 45 },
                IrSpeeds = new int[] { 15, 17, 19, 24, 27, 28 }
            };
        }

        public static HysteresisCurveTable CreateOfficialUnleashedCurve()
        {
            return new HysteresisCurveTable
            {
                Name = "官方大师曲线 (Unleashed)",
                LambdaIncrease = 0.07,
                LambdaDecrease = 0.5,
                CpuUpTemps = new int[] { 60, 66, 68, 70, 71, 73, 74, 81, 90, 95, 100 },
                CpuDownTemps = new int[] { 0, 53, 59, 63, 65, 67, 69, 71, 74, 78, 90 },
                CpuSpeeds = new int[] { 15, 17, 19, 24, 27, 28, 34, 39, 42, 50, 54 },
                GpuUpTemps = new int[] { 58, 62, 66, 69, 70, 72, 74, 80, 82, 84, 90 },
                GpuDownTemps = new int[] { 49, 56, 58, 60, 61, 63, 65, 67, 72, 75, 82 },
                GpuSpeeds = new int[] { 15, 17, 19, 24, 27, 28, 34, 39, 42, 50, 54 },
                IrTemps = new int[] { 32, 36, 37, 38, 42, 45 },
                IrSpeeds = new int[] { 15, 19, 24, 27, 28, 34 }
            };
        }

        public static List<FanCurvePoint> CreateDefaultCustomCurve(bool isGpu)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            int maxSpd = bp != null ? bp.FanMaxSafe100Rpm : FanMaxSafe100Rpm;
            int minSpd = bp != null ? bp.FanMinNonZero100Rpm : FanMinNonZero100Rpm;
            int s1 = Math.Max(minSpd, 17);
            int s2 = Math.Max(s1 + 2, 24);
            int s3 = Math.Max(s2 + 2, 28);
            int s4 = Math.Max(s3 + 4, 34);
            int s5 = Math.Max(s4 + 4, (maxSpd >= 60) ? 46 : 42);
            int s6 = Math.Max(s5 + 4, (maxSpd >= 60) ? 54 : 50);
            if (isGpu)
            {
                return new List<FanCurvePoint>
                {
                    new FanCurvePoint(45, 0),
                    new FanCurvePoint(55, s1),
                    new FanCurvePoint(62, s2),
                    new FanCurvePoint(68, s3),
                    new FanCurvePoint(74, s4),
                    new FanCurvePoint(80, s5),
                    new FanCurvePoint(85, s6),
                    new FanCurvePoint(90, maxSpd)
                };
            }
            return new List<FanCurvePoint>
            {
                new FanCurvePoint(50, 0),
                new FanCurvePoint(60, s1),
                new FanCurvePoint(68, s2),
                new FanCurvePoint(74, s3),
                new FanCurvePoint(80, s4),
                new FanCurvePoint(86, s5),
                new FanCurvePoint(92, s6),
                new FanCurvePoint(98, maxSpd)
            };
        }

        public static string GetThermalModeDisplayName(ThermalMode mode)
        {
            if (mode == ThermalMode.Balanced_L2) return "L2 平衡 (0x30)";
            if (mode == ThermalMode.Performance_L7) return "L7 狂暴 (0x31)";
            if (mode == ThermalMode.Unleashed_L8) return "L8 大师 (0x04)";
            return string.Format("未知 (0x{0:X2})", (byte)mode);
        }

        public static string GetGraphicsModeDisplayName(GraphicsMode mode)
        {
            if (mode == GraphicsMode.Hybrid) return "混合模式 (Hybrid · 0)";
            if (mode == GraphicsMode.Discrete) return "独显直连 (Discrete · 1)";
            if (mode == GraphicsMode.Optimus_UnsupportedOn8F06) return "动态独显直连 (Advanced Optimus · 2)";
            if (mode == GraphicsMode.UmaOnly) return "纯核显模式 (UMAMode · 3)";
            return string.Format("未知 ({0})", (int)mode);
        }

        public static int EstimateCppcFreqMhz(int maxPerf)
        {
            if (maxPerf >= CppcHighestPerf) return 5400;
            if (maxPerf <= CppcLowestPerf) return 1050;
            if (maxPerf <= 155) return (int)Math.Round(maxPerf * CppcLinearMhzFactor);
            // 155..226 平滑映射到 4440..5400 MHz
            double t = (maxPerf - 155.0) / (CppcHighestPerf - 155.0);
            return (int)Math.Round(4440.0 + t * (5400.0 - 4440.0));
        }
    }
}
