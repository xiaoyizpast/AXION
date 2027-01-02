using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AXION.Models
{
    public class PresetProfile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Subtitle { get; set; }
        public string AccentHex { get; set; }
        public byte ThermalModeByte { get; set; }
        public int CpuPl1W { get; set; }
        public int CpuPl2W { get; set; }
        public int TppW { get; set; }
        public bool CppcLimitEnabled { get; set; }
        public int CppcMinPerf { get; set; }
        public int CppcMaxPerf { get; set; }
        public int CppcEpp { get; set; }
        public bool GpuCtgp { get; set; }
        public bool GpuPpab { get; set; }
        public int GpuCoreOffsetMhz { get; set; }
        public int GpuMemOffsetMhz { get; set; }
        public int FanModeInt { get; set; }
        public int ManualFanCpu100Rpm { get; set; }
        public int ManualFanGpu100Rpm { get; set; }
        public int TargetRefreshRateHz { get; set; } // 0 = 不更改
        public int GpuClockLimitMhz { get; set; }    // 0 = 无限制, 900..2700
        public string WindowsPowerPlan { get; set; } // "" / "power_saver" / "balanced" / "high_performance"
    }

    public class AutomationConfig
    {
        public bool Enabled { get; set; }
        public bool AutoAcBatterySwitch { get; set; }
        public bool BatteryAuto60Hz { get; set; }
        public bool AcAutoMaxHz { get; set; }
        public bool SkipRefreshSwitchWithExternalMonitor { get; set; }
        public bool BatteryAutoEcoQoS { get; set; }
        public bool GameAutoBoostEnabled { get; set; }
        public string GamePresetId { get; set; }
        public bool GameAutoWinLock { get; set; }
        public bool GameAutoMaxHz { get; set; }
        public bool GameAutoOverlay { get; set; }
        public bool LowBatteryGuardEnabled { get; set; }
        public int LowBatteryThresholdPct { get; set; }
        public List<string> GameProcessNames { get; set; }

        public AutomationConfig()
        {
            Enabled = true;
            AutoAcBatterySwitch = true;
            BatteryAuto60Hz = false;
            AcAutoMaxHz = false;
            SkipRefreshSwitchWithExternalMonitor = true;
            BatteryAutoEcoQoS = true;
            GameAutoBoostEnabled = true;
            GamePresetId = "gpu_priority";
            GameAutoWinLock = false;
            GameAutoMaxHz = false;
            GameAutoOverlay = true;
            LowBatteryGuardEnabled = true;
            LowBatteryThresholdPct = 25;
            GameProcessNames = CreateDefaultGameList();
        }

        public static List<string> CreateDefaultGameList()
        {
            return new List<string>
            {
                "Cyberpunk2077", "b1-Win64-Shipping", "cs2", "VALORANT-Win64-Shipping",
                "YuanShen", "StarRail", "ZenlessZoneZero", "Client-Win64-Shipping",
                "eldenring", "GTA5", "RDR2", "NarakaBladepoint", "TslGame",
                "ApexLegends", "r5apex", "League of Legends", "dota2",
                "MonsterHunterWilds", "ForzaHorizon5", "helldivers2"
            };
        }
    }

    public class CoreKeepRule
    {
        public string ProcessName { get; set; }
        public int TargetMode { get; set; } // 0=CCD0(游戏低延迟), 1=CCD1(后台隔离), 2=全16核
        public bool Enabled { get; set; }

        public CoreKeepRule()
        {
            Enabled = true;
        }
    }

    public class CoreKeepConfig
    {
        public bool Enabled { get; set; }
        public List<CoreKeepRule> Rules { get; set; }

        public CoreKeepConfig()
        {
            Enabled = false;
            Rules = new List<CoreKeepRule>
            {
                new CoreKeepRule { ProcessName = "cs2", TargetMode = 0, Enabled = true },
                new CoreKeepRule { ProcessName = "VALORANT-Win64-Shipping", TargetMode = 0, Enabled = true },
                new CoreKeepRule { ProcessName = "YuanShen", TargetMode = 0, Enabled = true }
            };
        }
    }

    public class EcoQoSConfig
    {
        public bool Enabled { get; set; }
        public bool ThrottleOnAc { get; set; }
        public List<string> Whitelist { get; set; }

        public EcoQoSConfig()
        {
            Enabled = false;
            ThrottleOnAc = false;
            Whitelist = new List<string>
            {
                "AXION", "explorer", "dwm", "audiodg", "WeChat", "QQ", "cloudmusic", "obs64", "Spotify"
            };
        }
    }

    public class OverlayConfig
    {
        public bool Enabled { get; set; }
        public int Position { get; set; }       // 0=左上, 1=右上, 2=左下, 3=右下
        public int LayoutMode { get; set; }     // 0=精简横条, 1=游戏竖排 HUD
        public int FontSize { get; set; }       // 11..22
        public int OpacityPct { get; set; }     // 40..100
        public bool ClickThrough { get; set; }
        public bool OsdEnabled { get; set; }
        public bool GlobalHotkeysEnabled { get; set; }

        public OverlayConfig()
        {
            Enabled = false;
            Position = 0;
            LayoutMode = 1; // 默认游戏竖排 HUD，温度与双扇一目了然
            FontSize = 13;
            OpacityPct = 86;
            ClickThrough = true;
            OsdEnabled = true;
            GlobalHotkeysEnabled = true;
        }
    }

    public class LightingConfig
    {
        public bool Enabled { get; set; }
        public int BrightnessPct { get; set; }          // 0..100
        public bool UseDojoAnimation { get; set; }
        public int DojoEffectId { get; set; }           // 1..9
        public int DojoSpeed { get; set; }              // 0..3
        public int DojoDirection { get; set; }          // 0..1
        public int DojoTheme { get; set; }              // 0..4
        public int ProtocolMode { get; set; }           // 0=自动（动态优先 Dojo）, 1=仅Dojo(LM0B), 2=仅Basic(LM03)
        public bool ReverseZoneOrder { get; set; }      // 反转 4 区左右映射
        public bool TempSyncMode { get; set; }          // 键盘背光随温度实时变色
        public bool EnablePerKeyKeyboard { get; set; }  // 8D41 等双路机型：控制单键 RGB 键盘 (Darfon USB HID)
        public bool EnableChassisLightBar { get; set; } // 8D41 等双路机型：控制机身 D 面灯带 (BIOS WMI)
        public string[] ZoneHexColors { get; set; }     // 4 个区域 #RRGGBB

        public LightingConfig()
        {
            Enabled = true;
            BrightnessPct = 80;
            UseDojoAnimation = false;
            DojoEffectId = 4; // Wave
            DojoSpeed = 2;
            DojoDirection = 0;
            DojoTheme = 0; // Galaxy 默认主题更直观
            ProtocolMode = 0;
            ReverseZoneOrder = false;
            TempSyncMode = false;
            EnablePerKeyKeyboard = true;
            EnableChassisLightBar = true;
            ZoneHexColors = new string[] { "#F43F5E", "#FB7185", "#38BDF8", "#818CF8" };
        }
    }

    public class CurveOptimizerConfig
    {
        // 默认关闭，必须由用户显式开启
        public bool Enabled { get; set; }
        public bool ApplyOnStartup { get; set; }
        public bool PerCoreMode { get; set; }
        public int AllCoreOffset { get; set; }          // -40..0
        public int[] PerCoreOffsets { get; set; }       // 16 核 -40..0

        public CurveOptimizerConfig()
        {
            Enabled = false;
            ApplyOnStartup = false;
            PerCoreMode = false;
            AllCoreOffset = 0;
            PerCoreOffsets = new int[HardwareConstants.MaxPhysicalCores];
        }
    }

    public class CoWatchdogState
    {
        public bool PendingActive { get; set; }
        public int ConsecutiveCrashCount { get; set; }
        public string LastAppliedUtc { get; set; }
        public string LastNote { get; set; }
    }

    public class AppConfig
    {
        public const int ConsentRevision = 3;
        public bool AdvancedModeEnabled { get; set; }
        public int AcceptedWarningVersion { get; set; }
        public string StandardPresetId { get; set; }
        public bool StandardAutoPowerSwitch { get; set; }       // 普通模式：拔电切节能，插电恢复
        public string StandardPresetBeforeBattery { get; set; } // 拔电前的档位，恢复后清空

        public bool HasAdvancedAccess()
        {
            return AdvancedModeEnabled && AcceptedWarningVersion == ConsentRevision;
        }

        // Standard sessions do not inherit edited presets, automation or previously armed
        // overclock/undervolt settings. Keep the original profile intact for advanced use.
        internal AppConfig StandardCopy()
        {
            var session = new AppConfig
            {
                ForceSimulationMode = ForceSimulationMode, CloseToTray = CloseToTray,
                TrayLeftClickPopup = TrayLeftClickPopup, Lighting = Lighting,
                WinLockEnabled = WinLockEnabled, OmenKeyActionInt = OmenKeyActionInt,
                ReceiveExperimentalUpdates = ReceiveExperimentalUpdates,
                IrPl1ProtectionEnabled = IrPl1ProtectionEnabled,
                IrThrottleThresholdC = IrThrottleThresholdC,
                StandardAutoPowerSwitch = StandardAutoPowerSwitch,
                StandardPresetBeforeBattery = StandardPresetBeforeBattery,
                ActivePresetId = StandardPresetId ?? "office"
            };
            session.Automation.Enabled = false;
            session.EcoQoS.Enabled = false;
            session.CoreKeep.Enabled = false;
            session.Presets.RemoveAll(p => p.Id == "gpu_priority");
            string[] names = { "节能", "平衡", "狂暴", "大师" };
            string[] summaries = { "平衡模式搭配 Windows 节能计划", "日常使用，兼顾性能与噪声",
                "提高性能，适合游戏与创作", "高负载任务，支持自定义 PL1/PL2/TPP 与机身温限" };
            PresetProfile srcMaster = FindPreset("unleashed");
            for (int i=0; i<4; i++)
            {
                var p = session.Presets[i];
                p.Name = names[i]; p.Subtitle = summaries[i];
                p.FanModeInt = (int)FanControlMode.AutoBios;
                p.GpuCoreOffsetMhz = p.GpuMemOffsetMhz = 0;
                p.CppcLimitEnabled = false;
                p.WindowsPowerPlan = i == 0 ? "power_saver" : (i == 3 ? "high_performance" : "balanced");
                if (p.Id == "unleashed" && srcMaster != null)
                {
                    BoardProfile bp = BoardProfileRegistry.Active;
                    int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
                    int pl1Max = bp != null ? bp.Pl1MaxW : HardwareConstants.Pl1MaxW;
                    int pl2Max = bp != null ? bp.Pl2MaxW : HardwareConstants.Pl2MaxW;
                    int tppMin = bp != null ? bp.TppMinW : HardwareConstants.TppMinW;
                    int tppMax = bp != null ? bp.TppMaxW : HardwareConstants.TppMaxW;
                    p.CpuPl1W = Math.Max(pl1Min, Math.Min(pl1Max, srcMaster.CpuPl1W));
                    p.CpuPl2W = Math.Max(p.CpuPl1W, Math.Min(pl2Max, srcMaster.CpuPl2W));
                    p.TppW = Math.Max(tppMin, Math.Min(tppMax, srcMaster.TppW));
                    p.GpuCtgp = true;
                    p.GpuPpab = srcMaster.GpuPpab;
                }
            }
            BoardProfile activeBp = BoardProfileRegistry.Active;
            int irMin = activeBp != null ? activeBp.IrThrottleMinC : HardwareConstants.IrThrottleMinC;
            int irMax = activeBp != null ? activeBp.IrThrottleMaxC : HardwareConstants.IrThrottleMaxC;
            session.IrThrottleThresholdC = Math.Max(irMin, Math.Min(irMax, session.IrThrottleThresholdC));
            if (session.FindPreset(session.ActivePresetId) == null) session.ActivePresetId = "office";
            return session;
        }

        internal void MergeStandard(AppConfig session)
        {
            StandardPresetId = session.ActivePresetId;
            StandardAutoPowerSwitch = session.StandardAutoPowerSwitch;
            StandardPresetBeforeBattery = session.StandardPresetBeforeBattery;
            CloseToTray = session.CloseToTray;
            TrayLeftClickPopup = session.TrayLeftClickPopup;
            Lighting = session.Lighting;
            WinLockEnabled = session.WinLockEnabled;
            OmenKeyActionInt = session.OmenKeyActionInt;
            ReceiveExperimentalUpdates = session.ReceiveExperimentalUpdates;
            IrPl1ProtectionEnabled = session.IrPl1ProtectionEnabled;
            IrThrottleThresholdC = session.IrThrottleThresholdC;
            PresetProfile srcMaster = session.FindPreset("unleashed");
            PresetProfile dstMaster = FindPreset("unleashed");
            if (srcMaster != null && dstMaster != null)
            {
                dstMaster.CpuPl1W = srcMaster.CpuPl1W;
                dstMaster.CpuPl2W = srcMaster.CpuPl2W;
                dstMaster.TppW = srcMaster.TppW;
                dstMaster.GpuPpab = srcMaster.GpuPpab;
            }
        }

        public int SchemaVersion { get; set; }
        public string ActivePresetId { get; set; }
        public bool ForceSimulationMode { get; set; }
        public bool CloseToTray { get; set; }
        public bool RestoreAutoFanOnExit { get; set; }
        public bool AutoSwitchOnAcChange { get; set; }
        public string AcPresetId { get; set; }
        public string BatteryPresetId { get; set; }
        public bool IrPl1ProtectionEnabled { get; set; }
        public int IrThrottleThresholdC { get; set; }
        public bool UseIrForFanCurve { get; set; }
        public bool FanSyncDual { get; set; }
        public double SmartFanHysteresisC { get; set; }
        public int SmartFanStepDownRpmPerSec { get; set; }
        public int OmenKeyActionInt { get; set; }
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool WinLockEnabled { get; set; }
        public string ThemeMode { get; set; }            // "Dark" / "Light"
        public bool TrayLeftClickPopup { get; set; }
        public bool HttpApiEnabled { get; set; }
        public int HttpApiPort { get; set; }
        public bool ReceiveExperimentalUpdates { get; set; }

        public List<PresetProfile> Presets { get; set; }
        public List<FanCurvePoint> CustomCpuFanCurve { get; set; }
        public List<FanCurvePoint> CustomGpuFanCurve { get; set; }
        public LightingConfig Lighting { get; set; }
        public CurveOptimizerConfig CurveOptimizer { get; set; }
        public AutomationConfig Automation { get; set; }
        public CoreKeepConfig CoreKeep { get; set; }
        public EcoQoSConfig EcoQoS { get; set; }
        public OverlayConfig Overlay { get; set; }

        public AppConfig()
        {
            SchemaVersion = 3;
            ActivePresetId = "office";
            ForceSimulationMode = false;
            CloseToTray = true;
            RestoreAutoFanOnExit = true;
            AutoSwitchOnAcChange = false;
            StandardAutoPowerSwitch = true;
            AcPresetId = "balanced";
            BatteryPresetId = "eco";
            IrPl1ProtectionEnabled = true;
            IrThrottleThresholdC = BoardProfileRegistry.Active.IrDefaultThresholdC;
            UseIrForFanCurve = true;
            FanSyncDual = false;
            SmartFanHysteresisC = 1.5;
            SmartFanStepDownRpmPerSec = 250;
            OmenKeyActionInt = (int)OmenKeyAction.ToggleWindow;
            WinLockEnabled = false;
            ThemeMode = "Dark";
            TrayLeftClickPopup = true;
            HttpApiEnabled = false;
            HttpApiPort = 5055;
            ReceiveExperimentalUpdates = BoardProfileRegistry.Active.IsExperimental;
            Presets = CreateBuiltInPresets();
            CustomCpuFanCurve = HardwareConstants.CreateDefaultCustomCurve(false);
            CustomGpuFanCurve = HardwareConstants.CreateDefaultCustomCurve(true);
            Lighting = new LightingConfig();
            CurveOptimizer = new CurveOptimizerConfig();
            Automation = new AutomationConfig();
            CoreKeep = new CoreKeepConfig();
            EcoQoS = new EcoQoSConfig();
            Overlay = new OverlayConfig();
        }

        public static List<PresetProfile> CreateBuiltInPresets()
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            bool isIntel = bp != null && bp.IsIntel;
            int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
            int pl1Max = bp != null ? bp.Pl1MaxW : HardwareConstants.Pl1MaxW;
            int pl2Max = bp != null ? bp.Pl2MaxW : HardwareConstants.Pl2MaxW;
            int tppMin = bp != null ? bp.TppMinW : HardwareConstants.TppMinW;
            int tppMax = bp != null ? bp.TppMaxW : HardwareConstants.TppMaxW;

            int ecoPl = Math.Max(pl1Min, 25);
            int offPl1 = Math.Max(pl1Min, isIntel ? 45 : 35);
            int offPl2 = Math.Max(offPl1, isIntel ? 60 : 45);
            int balPl1 = Math.Max(pl1Min, isIntel ? 60 : 55);
            int balPl2 = Math.Max(balPl1, isIntel ? 80 : 65);
            int balTpp = Math.Min(tppMax, isIntel ? 95 : 85);
            int gpuPl1 = Math.Max(pl1Min, isIntel ? 55 : 45);
            int gpuPl2 = Math.Max(gpuPl1, isIntel ? 70 : 55);
            int gpuTpp = Math.Min(tppMax, isIntel ? 200 : 102);

            return new List<PresetProfile>
            {
                new PresetProfile
                {
                    Id = "eco",
                    Name = "超静音续航",
                    Subtitle = isIntel ? (ecoPl + "W 静谧 · 节能电源模式 · 离电首选") : "25W 静谧 · CPPC ~2.18 GHz · 离电首选",
                    AccentHex = "#34D399",
                    ThermalModeByte = (byte)ThermalMode.Balanced_L2,
                    CpuPl1W = ecoPl,
                    CpuPl2W = ecoPl,
                    TppW = tppMin,
                    CppcLimitEnabled = !isIntel,
                    CppcMinPerf = 37,
                    CppcMaxPerf = 76,
                    CppcEpp = 255,
                    GpuCtgp = false,
                    GpuPpab = false,
                    GpuCoreOffsetMhz = 0,
                    GpuMemOffsetMhz = 0,
                    FanModeInt = (int)FanControlMode.OfficialDefaultCurve,
                    ManualFanCpu100Rpm = 0,
                    ManualFanGpu100Rpm = 0,
                    TargetRefreshRateHz = 0,
                    GpuClockLimitMhz = 0,
                    WindowsPowerPlan = "power_saver"
                },
                new PresetProfile
                {
                    Id = "office",
                    Name = "日常办公",
                    Subtitle = isIntel ? (offPl1 + "/" + offPl2 + "W 低温极静 · 平衡电源模式") : "35/45W 低温极静 · CPPC ~3.30 GHz",
                    AccentHex = "#38BDF8",
                    ThermalModeByte = (byte)ThermalMode.Balanced_L2,
                    CpuPl1W = offPl1,
                    CpuPl2W = offPl2,
                    TppW = tppMin,
                    CppcLimitEnabled = !isIntel,
                    CppcMinPerf = 37,
                    CppcMaxPerf = 115,
                    CppcEpp = 192,
                    GpuCtgp = false,
                    GpuPpab = false,
                    GpuCoreOffsetMhz = 0,
                    GpuMemOffsetMhz = 0,
                    FanModeInt = (int)FanControlMode.OfficialDefaultCurve,
                    ManualFanCpu100Rpm = 0,
                    ManualFanGpu100Rpm = 0,
                    TargetRefreshRateHz = 0,
                    GpuClockLimitMhz = 0,
                    WindowsPowerPlan = "balanced"
                },
                new PresetProfile
                {
                    Id = "balanced",
                    Name = "均衡游戏",
                    Subtitle = string.Format("L7 狂暴 · {0}/{1}W + {2}W TPP · GPU 默认频率", balPl1, balPl2, balTpp),
                    AccentHex = "#FBBF24",
                    ThermalModeByte = (byte)ThermalMode.Performance_L7,
                    CpuPl1W = balPl1,
                    CpuPl2W = balPl2,
                    TppW = balTpp,
                    CppcLimitEnabled = !isIntel,
                    CppcMinPerf = 37,
                    CppcMaxPerf = 145,
                    CppcEpp = 64,
                    GpuCtgp = true,
                    GpuPpab = true,
                    GpuCoreOffsetMhz = 0,
                    GpuMemOffsetMhz = 0,
                    FanModeInt = (int)FanControlMode.OfficialPerformanceCurve,
                    ManualFanCpu100Rpm = 0,
                    ManualFanGpu100Rpm = 0,
                    TargetRefreshRateHz = 0,
                    GpuClockLimitMhz = 0,
                    WindowsPowerPlan = "balanced"
                },
                new PresetProfile
                {
                    Id = "gpu_priority",
                    Name = "GPU 优先",
                    Subtitle = string.Format("3A 游戏甜点 · CPU {0}W 控温 + GPU 满血 TGP", gpuPl1),
                    AccentHex = "#A78BFA",
                    ThermalModeByte = (byte)ThermalMode.Performance_L7,
                    CpuPl1W = gpuPl1,
                    CpuPl2W = gpuPl2,
                    TppW = gpuTpp,
                    CppcLimitEnabled = !isIntel,
                    CppcMinPerf = 37,
                    CppcMaxPerf = 165,
                    CppcEpp = 32,
                    GpuCtgp = true,
                    GpuPpab = true,
                    GpuCoreOffsetMhz = 0,
                    GpuMemOffsetMhz = 0,
                    FanModeInt = (int)FanControlMode.OfficialPerformanceCurve,
                    ManualFanCpu100Rpm = 0,
                    ManualFanGpu100Rpm = 0,
                    TargetRefreshRateHz = 0,
                    GpuClockLimitMhz = 0,
                    WindowsPowerPlan = "high_performance"
                },
                new PresetProfile
                {
                    Id = "unleashed",
                    Name = "满血大师",
                    Subtitle = string.Format("L8 大师 · {0}W + {1}W TPP + GPU 满血 TGP", pl1Max, tppMax),
                    AccentHex = "#F43F5E",
                    ThermalModeByte = (byte)ThermalMode.Unleashed_L8,
                    CpuPl1W = pl1Max,
                    CpuPl2W = pl2Max,
                    TppW = tppMax,
                    CppcLimitEnabled = false,
                    CppcMinPerf = 37,
                    CppcMaxPerf = 226,
                    CppcEpp = 0,
                    GpuCtgp = true,
                    GpuPpab = true,
                    GpuCoreOffsetMhz = 0,
                    GpuMemOffsetMhz = 0,
                    FanModeInt = (int)FanControlMode.OfficialUnleashedCurve,
                    ManualFanCpu100Rpm = 0,
                    ManualFanGpu100Rpm = 0,
                    TargetRefreshRateHz = 0,
                    GpuClockLimitMhz = 0,
                    WindowsPowerPlan = "high_performance"
                }
            };
        }

        public PresetProfile GetActivePreset()
        {
            if (Presets == null || Presets.Count == 0) Presets = CreateBuiltInPresets();
            for (int i = 0; i < Presets.Count; i++)
            {
                if (string.Equals(Presets[i].Id, ActivePresetId, StringComparison.OrdinalIgnoreCase))
                    return Presets[i];
            }
            ActivePresetId = Presets[0].Id;
            return Presets[0];
        }

        public PresetProfile FindPreset(string id)
        {
            if (Presets == null) return null;
            for (int i = 0; i < Presets.Count; i++)
            {
                if (string.Equals(Presets[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return Presets[i];
            }
            return null;
        }
    }

    public static class ConfigStore
    {
        private static readonly string LocalData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string LegacyDir=Path.Combine(LocalData,"Omen8F06Hub");
        private static string _activeBoardId = HardwareConstants.ExpectedBoardId;

        public static string ActiveBoardId { get { return _activeBoardId; } }
        public static string DataDir { get { return Path.Combine(LocalData, "AXION", "Profiles", "HP-" + _activeBoardId); } }
        public static string ConfigPath { get { return Path.Combine(DataDir, "config.json"); } }
        public static string CoWatchdogPath { get { return Path.Combine(DataDir, "co_watchdog.json"); } }

        public static void SetActiveBoardId(string boardId)
        {
            if (string.IsNullOrWhiteSpace(boardId)) return;
            _activeBoardId = boardId.Trim().ToUpperInvariant();
        }

        // 自检或预览模式置为 true，严禁污染用户真实 config.json 与 co_watchdog.json！
        public static bool SuppressDiskWrites = false;

        private static readonly object _ioLock = new object();

        // Never use 8F06 settings as a fallback for a different hardware profile.
        internal static bool MayReadLegacy(string board, bool currentExists)
        {
            return !currentExists && string.Equals(board,"8F06",StringComparison.OrdinalIgnoreCase);
        }

        private static string ReadPath(string current)
        {
            return MayReadLegacy(_activeBoardId, File.Exists(current))
                ? Path.Combine(LegacyDir,Path.GetFileName(current)) : current;
        }

        internal static AppConfig DecodeProfile(string json,bool legacy)
        {
            var cfg=new JavaScriptSerializer().Deserialize<AppConfig>(json) ?? new AppConfig();
            Sanitize(cfg);
            cfg.WinLockEnabled=false;
            if (legacy)
            {
                cfg.AdvancedModeEnabled=false;
                cfg.AcceptedWarningVersion=0;
                cfg.Automation.GameAutoWinLock=false;
                cfg.CurveOptimizer.ApplyOnStartup=false;
                cfg.HttpApiEnabled=false;
            }
            return cfg;
        }

        public static AppConfig Load(bool simulation = false)
        {
            lock (_ioLock)
            {
                string path = simulation ? Path.Combine(DataDir, "simulation.json") : ConfigPath;
                string issue;
                AppConfig cfg = LoadFile(path, ReadPath(path), !SuppressDiskWrites, out issue);
                LastLoadIssue = issue;
                if (issue != null) AXION.Services.AppLogger.Warn("CONFIG", issue);
                return cfg;
            }
        }

        /// <summary>最近一次读取配置时遇到的问题，正常时为 null。</summary>
        public static string LastLoadIssue { get; private set; }

        /// <summary>
        /// 读取配置。文件损坏时保留原文件（改名为 *.corrupt-时间），优先用上一次成功保存的 .bak 恢复。
        /// </summary>
        internal static AppConfig LoadFile(string path, string source, bool repair, out string issue)
        {
            issue = null;
            if (!File.Exists(source)) return new AppConfig();
            string json = null;
            for (int i = 0; json == null; i++)
            {
                try { json = File.ReadAllText(source, Encoding.UTF8); }
                catch (Exception ex)
                {
                    if (i < 4) { System.Threading.Thread.Sleep(100); continue; }
                    issue = "暂时无法读取配置文件，本次使用默认设置。" + ex.Message;
                    return new AppConfig();
                }
            }
            AppConfig cfg;
            if (TryDecode(json, source != path, out cfg)) return cfg;
            if (source != path)
            {
                issue = "旧版配置文件已损坏，未导入，已使用默认设置。";
                return new AppConfig();
            }
            string backup = path + ".bak";
            string good = null;
            try { if (File.Exists(backup)) good = File.ReadAllText(backup, Encoding.UTF8); } catch { }
            bool recovered = good != null && TryDecode(good, false, out cfg);
            if (!recovered) cfg = new AppConfig();
            string kept = "";
            if (repair)
            {
                try
                {
                    string aside = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(path, aside, true);
                    // 直接覆盖损坏文件，不经过 .bak，避免冲掉完好的备份。
                    File.WriteAllText(path, recovered ? good : FormatJson(new JavaScriptSerializer().Serialize(cfg)), new UTF8Encoding(false));
                    kept = "原文件已保留为 " + Path.GetFileName(aside) + "。";
                }
                catch { }
            }
            issue = (recovered ? "配置文件已损坏，已从上一次的备份恢复。" : "配置文件已损坏且没有可用备份，已恢复默认设置。") + kept;
            return cfg;
        }

        private static bool TryDecode(string json, bool legacy, out AppConfig cfg)
        {
            cfg = null;
            try
            {
                if (json == null || !json.TrimStart().StartsWith("{", StringComparison.Ordinal)) return false;
                cfg = DecodeProfile(json, legacy);
                return true;
            }
            catch { return false; }
        }

        internal static void WriteFile(string path, string text)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
                else File.Move(tmp, path);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        public static bool Save(AppConfig cfg, out string error, bool simulation = false)
        {
            error = null;
            if (cfg == null) return false;
            if (SuppressDiskWrites) { Sanitize(cfg); return true; }
            lock (_ioLock)
            {
                try
                {
                    Sanitize(cfg);
                    if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    string raw = js.Serialize(cfg);
                    string pretty = FormatJson(raw);
                    string path = simulation ? Path.Combine(DataDir, "simulation.json") : ConfigPath;
                    WriteFile(path, pretty);
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }
        }

        public static CoWatchdogState LoadCoWatchdog()
        {
            lock (_ioLock)
            {
                try
                {
                    string source=ReadPath(CoWatchdogPath);
                    if (!File.Exists(source)) return new CoWatchdogState();
                    string json = File.ReadAllText(source, Encoding.UTF8);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    CoWatchdogState st = js.Deserialize<CoWatchdogState>(json);
                    return st ?? new CoWatchdogState();
                }
                catch
                {
                    return new CoWatchdogState();
                }
            }
        }

        public static void SaveCoWatchdog(CoWatchdogState st)
        {
            if (st == null || SuppressDiskWrites) return;
            lock (_ioLock)
            {
                try
                {
                    if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    File.WriteAllText(CoWatchdogPath, FormatJson(js.Serialize(st)), new UTF8Encoding(false));
                }
                catch { }
            }
        }

        public static void Sanitize(AppConfig cfg)
        {
            if (cfg.Presets == null || cfg.Presets.Count == 0)
                cfg.Presets = AppConfig.CreateBuiltInPresets();
            cfg.Presets.RemoveAll(delegate(PresetProfile item) { return item == null; });
            if (cfg.Presets.Count == 0) cfg.Presets = AppConfig.CreateBuiltInPresets();
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in cfg.Presets)
            {
                if (string.IsNullOrWhiteSpace(profile.Id) || !ids.Add(profile.Id))
                {
                    profile.Id = "custom_" + Guid.NewGuid().ToString("N");
                    ids.Add(profile.Id);
                }
                if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = "自定义";
            }
            // 兼容旧配置自动补充 GPU 优先预设
            if (cfg.FindPreset("gpu_priority") == null)
            {
                List<PresetProfile> defaults = AppConfig.CreateBuiltInPresets();
                for (int d = 0; d < defaults.Count; d++)
                {
                    if (defaults[d].Id == "gpu_priority")
                    {
                        int idx = Math.Max(0, cfg.Presets.Count - 1);
                        cfg.Presets.Insert(idx, defaults[d]);
                        break;
                    }
                }
            }
            BoardProfile bp = BoardProfileRegistry.Active;
            int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
            int pl1Max = bp != null ? bp.Pl1MaxW : HardwareConstants.Pl1MaxW;
            int pl2Max = bp != null ? bp.Pl2MaxW : HardwareConstants.Pl2MaxW;
            int tppMin = bp != null ? bp.TppMinW : HardwareConstants.TppMinW;
            int tppMax = bp != null ? bp.TppMaxW : HardwareConstants.TppMaxW;
            int irMin = bp != null ? bp.IrThrottleMinC : HardwareConstants.IrThrottleMinC;
            int irMax = bp != null ? bp.IrThrottleMaxC : HardwareConstants.IrThrottleMaxC;

            for (int i = 0; i < cfg.Presets.Count; i++)
            {
                PresetProfile p = cfg.Presets[i];
                p.CpuPl1W = Clamp(p.CpuPl1W, pl1Min, pl1Max);
                p.CpuPl2W = Clamp(p.CpuPl2W, p.CpuPl1W, pl2Max);
                p.TppW = Clamp(p.TppW, tppMin, tppMax);
                p.CppcMinPerf = Clamp(p.CppcMinPerf, HardwareConstants.CppcLowestPerf, HardwareConstants.CppcHighestPerf);
                p.CppcMaxPerf = Clamp(p.CppcMaxPerf, p.CppcMinPerf, HardwareConstants.CppcHighestPerf);
                p.CppcEpp = Clamp(p.CppcEpp, 0, 255);
                p.GpuCoreOffsetMhz = Clamp(p.GpuCoreOffsetMhz, HardwareConstants.GpuCoreOcMinMhz, HardwareConstants.GpuCoreOcMaxMhz);
                p.GpuMemOffsetMhz = Clamp(p.GpuMemOffsetMhz, HardwareConstants.GpuMemOcMinMhz, HardwareConstants.GpuMemOcMaxMhz);
                p.ManualFanCpu100Rpm = SanitizeFanSpeed(p.ManualFanCpu100Rpm);
                p.ManualFanGpu100Rpm = SanitizeFanSpeed(p.ManualFanGpu100Rpm);
                if (p.GpuClockLimitMhz != 0) p.GpuClockLimitMhz = Clamp(p.GpuClockLimitMhz, 900, 2700);
            }
            if (cfg.CustomCpuFanCurve == null || cfg.CustomCpuFanCurve.Count < 2)
                cfg.CustomCpuFanCurve = HardwareConstants.CreateDefaultCustomCurve(false);
            if (cfg.CustomGpuFanCurve == null || cfg.CustomGpuFanCurve.Count < 2)
                cfg.CustomGpuFanCurve = HardwareConstants.CreateDefaultCustomCurve(true);
            SanitizeCurvePoints(cfg.CustomCpuFanCurve);
            SanitizeCurvePoints(cfg.CustomGpuFanCurve);

            if (cfg.Lighting == null) cfg.Lighting = new LightingConfig();
            if (cfg.Lighting.UseDojoAnimation) cfg.Lighting.TempSyncMode = false;
            cfg.Lighting.BrightnessPct = Clamp(cfg.Lighting.BrightnessPct, 0, 100);
            cfg.Lighting.DojoEffectId = Clamp(cfg.Lighting.DojoEffectId, 1, 9);
            cfg.Lighting.DojoSpeed = Clamp(cfg.Lighting.DojoSpeed, 0, 3);
            cfg.Lighting.DojoDirection = Clamp(cfg.Lighting.DojoDirection, 0, 1);
            cfg.Lighting.DojoTheme = Clamp(cfg.Lighting.DojoTheme, 0, 4);
            cfg.Lighting.ProtocolMode = Clamp(cfg.Lighting.ProtocolMode, 0, 2);
            if (cfg.Lighting.ZoneHexColors == null || cfg.Lighting.ZoneHexColors.Length != 4)
                cfg.Lighting.ZoneHexColors = new string[] { "#F43F5E", "#FB7185", "#38BDF8", "#818CF8" };

            if (cfg.CurveOptimizer == null) cfg.CurveOptimizer = new CurveOptimizerConfig();
            cfg.CurveOptimizer.AllCoreOffset = Clamp(cfg.CurveOptimizer.AllCoreOffset, HardwareConstants.CoMinSafeOffset, HardwareConstants.CoMaxSafeOffset);
            if (cfg.CurveOptimizer.PerCoreOffsets == null || cfg.CurveOptimizer.PerCoreOffsets.Length != HardwareConstants.MaxPhysicalCores)
                cfg.CurveOptimizer.PerCoreOffsets = new int[HardwareConstants.MaxPhysicalCores];
            for (int c = 0; c < cfg.CurveOptimizer.PerCoreOffsets.Length; c++)
                cfg.CurveOptimizer.PerCoreOffsets[c] = Clamp(cfg.CurveOptimizer.PerCoreOffsets[c], HardwareConstants.CoMinSafeOffset, HardwareConstants.CoMaxSafeOffset);

            cfg.IrThrottleThresholdC = Clamp(cfg.IrThrottleThresholdC, irMin, irMax);
            if (cfg.SmartFanHysteresisC < 0.5) cfg.SmartFanHysteresisC = 0.5;
            if (cfg.SmartFanHysteresisC > 6.0) cfg.SmartFanHysteresisC = 6.0;
            cfg.SmartFanStepDownRpmPerSec = Clamp(cfg.SmartFanStepDownRpmPerSec, 50, 1000);

            if (cfg.Automation == null) cfg.Automation = new AutomationConfig();
            if (cfg.Automation.GameProcessNames == null) cfg.Automation.GameProcessNames = AutomationConfig.CreateDefaultGameList();
            cfg.Automation.LowBatteryThresholdPct = Clamp(cfg.Automation.LowBatteryThresholdPct, 10, 50);

            // Schema v1 -> v2 安全迁移：关闭旧版默认自动切刷新率并强制开启外接显示器防黑屏保护
            if (cfg.SchemaVersion < 2)
            {
                cfg.SchemaVersion = 2;
                cfg.Automation.BatteryAuto60Hz = false;
                cfg.Automation.AcAutoMaxHz = false;
                cfg.Automation.GameAutoMaxHz = false;
                cfg.Automation.SkipRefreshSwitchWithExternalMonitor = true;
                PresetProfile ecoPreset = cfg.FindPreset("eco");
                if (ecoPreset != null && ecoPreset.TargetRefreshRateHz == 60)
                    ecoPreset.TargetRefreshRateHz = 0;
            }

            if (cfg.SchemaVersion < 3)
            {
                cfg.Automation.GameAutoWinLock=false;
                cfg.WinLockEnabled=false;
                cfg.SchemaVersion=3;
            }
            cfg.RestoreAutoFanOnExit=true;
            if (cfg.CoreKeep == null) cfg.CoreKeep = new CoreKeepConfig();
            if (cfg.CoreKeep.Rules == null) cfg.CoreKeep.Rules = new List<CoreKeepRule>();

            if (cfg.EcoQoS == null) cfg.EcoQoS = new EcoQoSConfig();
            if (cfg.EcoQoS.Whitelist == null) cfg.EcoQoS.Whitelist = new EcoQoSConfig().Whitelist;

            if (cfg.Overlay == null) cfg.Overlay = new OverlayConfig();
            cfg.Overlay.Position = Clamp(cfg.Overlay.Position, 0, 3);
            cfg.Overlay.LayoutMode = Clamp(cfg.Overlay.LayoutMode, 0, 1);
            cfg.Overlay.FontSize = Clamp(cfg.Overlay.FontSize, 11, 22);
            cfg.Overlay.OpacityPct = Clamp(cfg.Overlay.OpacityPct, 40, 100);

            if (cfg.ThemeMode != "Light" && cfg.ThemeMode != "Dark") cfg.ThemeMode = "Dark";
            if (cfg.HttpApiPort < 1024 || cfg.HttpApiPort > 65535) cfg.HttpApiPort = 5055;
        }

        private static void SanitizeCurvePoints(List<FanCurvePoint> pts)
        {
            pts.Sort(delegate(FanCurvePoint a, FanCurvePoint b) { return a.TempC.CompareTo(b.TempC); });
            int prevSpeed = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                pts[i].TempC = Clamp(pts[i].TempC, 30, 100);
                int s = SanitizeFanSpeed(pts[i].Speed100Rpm);
                if (s < prevSpeed) s = prevSpeed; // 保证单调不降，防止温升反而降速
                pts[i].Speed100Rpm = s;
                prevSpeed = s;
            }
        }

        public static int SanitizeFanSpeed(int speed100)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            int minSpd = bp != null ? bp.FanMinNonZero100Rpm : HardwareConstants.FanMinNonZero100Rpm;
            int maxSpd = bp != null ? bp.FanMaxSafe100Rpm : HardwareConstants.FanMaxSafe100Rpm;
            if (speed100 <= 0) return 0;
            if (speed100 < minSpd) return minSpd;
            if (speed100 > maxSpd) return maxSpd;
            return speed100;
        }

        private static int Clamp(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        public static string FormatJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return "{}";
            StringBuilder sb = new StringBuilder(json.Length * 2);
            int indent = 0;
            bool inStr = false;
            bool esc = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') { inStr = true; sb.Append(c); }
                else if (c == '{' || c == '[')
                {
                    sb.Append(c); sb.AppendLine(); indent++; sb.Append(new string(' ', indent * 2));
                }
                else if (c == '}' || c == ']')
                {
                    sb.AppendLine(); indent = Math.Max(0, indent - 1); sb.Append(new string(' ', indent * 2)); sb.Append(c);
                }
                else if (c == ',')
                {
                    sb.Append(c); sb.AppendLine(); sb.Append(new string(' ', indent * 2));
                }
                else if (c == ':') { sb.Append(": "); }
                else if (!char.IsWhiteSpace(c)) { sb.Append(c); }
            }
            return sb.ToString();
        }
    }
}
