using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Omen8F06Hub.Models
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
            GameAutoWinLock = true;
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
                "Omen8F06Hub", "explorer", "dwm", "audiodg", "WeChat", "QQ", "cloudmusic", "obs64", "Spotify"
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
        public int ProtocolMode { get; set; }           // 0=自动双路(推荐8F06), 1=仅Dojo(LM0B), 2=仅Basic(LM03)
        public bool ReverseZoneOrder { get; set; }      // 反转 4 区左右映射
        public bool TempSyncMode { get; set; }          // 键盘背光随温度实时变色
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
        public bool WinLockEnabled { get; set; }
        public string ThemeMode { get; set; }            // "Dark" / "Light"
        public bool TrayLeftClickPopup { get; set; }
        public bool HttpApiEnabled { get; set; }
        public int HttpApiPort { get; set; }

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
            SchemaVersion = 2;
            ActivePresetId = "office";
            ForceSimulationMode = false;
            CloseToTray = true;
            RestoreAutoFanOnExit = true;
            AutoSwitchOnAcChange = false;
            AcPresetId = "balanced";
            BatteryPresetId = "eco";
            IrPl1ProtectionEnabled = true;
            IrThrottleThresholdC = 52;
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
            return new List<PresetProfile>
            {
                new PresetProfile
                {
                    Id = "eco",
                    Name = "超静音续航",
                    Subtitle = "25W 静谧 · CPPC ~2.18 GHz · 离电首选",
                    AccentHex = "#34D399",
                    ThermalModeByte = (byte)ThermalMode.Balanced_L2,
                    CpuPl1W = 25,
                    CpuPl2W = 25,
                    TppW = 60,
                    CppcLimitEnabled = true,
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
                    Subtitle = "35/45W 低温极静 · CPPC ~3.30 GHz",
                    AccentHex = "#38BDF8",
                    ThermalModeByte = (byte)ThermalMode.Balanced_L2,
                    CpuPl1W = 35,
                    CpuPl2W = 45,
                    TppW = 60,
                    CppcLimitEnabled = true,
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
                    Subtitle = "L7 狂暴 · 55/65W + 85W TPP · RTX +100/+100",
                    AccentHex = "#FBBF24",
                    ThermalModeByte = (byte)ThermalMode.Performance_L7,
                    CpuPl1W = 55,
                    CpuPl2W = 65,
                    TppW = 85,
                    CppcLimitEnabled = true,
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
                    Subtitle = "3A 游戏甜点 · CPU 45W 控温 + GPU 满血 115W",
                    AccentHex = "#A78BFA",
                    ThermalModeByte = (byte)ThermalMode.Performance_L7,
                    CpuPl1W = 45,
                    CpuPl2W = 55,
                    TppW = 102,
                    CppcLimitEnabled = true,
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
                    Subtitle = "L8 大师 · 105W + 102W TPP + 115W TGP",
                    AccentHex = "#F43F5E",
                    ThermalModeByte = (byte)ThermalMode.Unleashed_L8,
                    CpuPl1W = 105,
                    CpuPl2W = 105,
                    TppW = 102,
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
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Omen8F06Hub");
        public static readonly string ConfigPath = Path.Combine(DataDir, "config.json");
        public static readonly string CoWatchdogPath = Path.Combine(DataDir, "co_watchdog.json");

        // 自检或预览模式置为 true，严禁污染用户真实 config.json 与 co_watchdog.json！
        public static bool SuppressDiskWrites = false;

        private static readonly object _ioLock = new object();

        public static AppConfig Load()
        {
            lock (_ioLock)
            {
                try
                {
                    if (!File.Exists(ConfigPath)) return new AppConfig();
                    string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    AppConfig cfg = js.Deserialize<AppConfig>(json);
                    if (cfg == null) return new AppConfig();
                    Sanitize(cfg);
                    return cfg;
                }
                catch
                {
                    return new AppConfig();
                }
            }
        }

        public static bool Save(AppConfig cfg, out string error)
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
                    string tmp = ConfigPath + ".tmp";
                    File.WriteAllText(tmp, pretty, new UTF8Encoding(false));
                    if (File.Exists(ConfigPath)) File.Delete(ConfigPath);
                    File.Move(tmp, ConfigPath);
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
                    if (!File.Exists(CoWatchdogPath)) return new CoWatchdogState();
                    string json = File.ReadAllText(CoWatchdogPath, Encoding.UTF8);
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
            for (int i = 0; i < cfg.Presets.Count; i++)
            {
                PresetProfile p = cfg.Presets[i];
                p.CpuPl1W = Clamp(p.CpuPl1W, HardwareConstants.Pl1MinW, HardwareConstants.Pl1MaxW);
                p.CpuPl2W = Clamp(p.CpuPl2W, p.CpuPl1W, HardwareConstants.Pl2MaxW);
                p.TppW = Clamp(p.TppW, HardwareConstants.TppMinW, HardwareConstants.TppMaxW);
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

            cfg.IrThrottleThresholdC = Clamp(cfg.IrThrottleThresholdC, HardwareConstants.IrThrottleMinC, HardwareConstants.IrThrottleMaxC);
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
            if (speed100 <= 0) return 0;
            if (speed100 < HardwareConstants.FanMinNonZero100Rpm) return HardwareConstants.FanMinNonZero100Rpm;
            if (speed100 > HardwareConstants.FanMaxSafe100Rpm) return HardwareConstants.FanMaxSafe100Rpm;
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
