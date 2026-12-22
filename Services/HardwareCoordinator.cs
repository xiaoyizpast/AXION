using System;
using System.Collections.Generic;
using System.Security.Principal;
using System.Threading;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    /// <summary>
    /// 8F06 性能控制台核心协调中枢：
    ///   - 统一管理实机硬件模式与安全模拟模式（非管理员默认安全模拟模式，零风险零崩溃）；
    ///   - 1 秒后台守护循环：遥测采集 + 曲线控扇 + 95°C/87°C 高温熔断 + IR 表面温控保护 + CleanCreek 倒计时；
    ///   - 严格遵循 8F06 实测协议：GM1A -> 延迟 300ms -> GM22 + GM29 三步联动、FAMC=0 软件控扇；
    ///   - 退出/崩溃/睡眠安全收尾：自动释放手动风扇锁回退 BIOS 自动，确保永不卡死低转速！
    /// </summary>
    public class HardwareCoordinator : IDisposable
    {
        private readonly object _stateLock = new object();
        private readonly HpBiosWmiClient _wmi = new HpBiosWmiClient();
        private readonly HpBiosSettingsClient _biosSettings = new HpBiosSettingsClient();
        private readonly PawnIoHal _pawnIo = new PawnIoHal();
        private readonly NvmlGpuClient _nvml = new NvmlGpuClient();
        private readonly SystemTelemetryClient _sys = new SystemTelemetryClient();
        private readonly FanCurveEngine _fanEngine = new FanCurveEngine();
        private readonly CurveOptimizerManager _coManager;
        private readonly CleanCreekController _cleanCreek;
        private readonly LightingController _lighting;
        private readonly OmenKeyAndHooks _hooks = new OmenKeyAndHooks();
        private readonly TelemetryHistory _history = new TelemetryHistory(60);
        private readonly ProcessOptimizerService _procOpt = new ProcessOptimizerService();
        private readonly AutomationEngine _automation = new AutomationEngine();
        private readonly LocalApiService _localApi;

        private AppConfig _config;
        private TelemetrySnapshot _latest = new TelemetrySnapshot();
        private List<DiskDriveInfo> _cachedDrives = new List<DiskDriveInfo>();
        private string _cachedResolution = "";
        private string _cachedPowerPlan = "balanced";
        private int _simGpuClockLimitMhz = 0;
        private Timer _loopTimer;
        private int _tickCounter;
        private bool _disposed;
        private bool _isAdmin;
        private bool _forceSimByCli;
        private bool _lastPowerOnline;
        private const int PowerChangeDebounceMs = 4000;
        private readonly object _powerDebounceLock = new object();
        private Timer _powerDebounceTimer;

        // 模拟模式物理仿真状态
        private double _simPhase;
        private byte _simHpcm = (byte)ThermalMode.Balanced_L2;
        private int _simPl1 = 35;
        private int _simPl2 = 45;
        private int _simTpp = 60;
        private int _simCppcMin = 37;
        private int _simCppcMax = 115;
        private int _simCppcEpp = 192;
        private bool _simCtgp = false;
        private bool _simPpab = false;
        private int _simGpuCoreOff = 0;
        private int _simGpuMemOff = 0;
        private int _simFanCpu100 = 20;
        private int _simFanGpu100 = 22;
        private bool _simBhmOn = false;
        private GraphicsMode _simGfxMode = GraphicsMode.Discrete;

        // 缓存低频查询项
        private HpBiosSettingsSnapshot _cachedBiosSnap = new HpBiosSettingsSnapshot();
        private EnvironmentConflictInfo _cachedEnv = new EnvironmentConflictInfo();
        private GraphicsMode _cachedGfxMode = GraphicsMode.Discrete;
        private byte _cachedDState = 0;
        private byte _cachedGpst = 87;
        private bool _cachedCtgp = false;
        private bool _cachedPpab = false;
        private HpWmiPowerReadback _cachedPowerReadback = new HpWmiPowerReadback();
        private int _cachedIrTempC = 0;
        private bool _cachedMaxFan = false;
        private int _cachedFanCpuRpm = 0;
        private int _cachedFanGpuRpm = 0;
        private byte _lastAppliedHpcmByte = (byte)ThermalMode.Balanced_L2;
        private bool _lastFamcAuto = true;
        private bool _forceWmiRefresh = true;
        private int _irPl1ReductionW = 0;
        private int _lastSentFanCpu100 = -1;
        private int _lastSentFanGpu100 = -1;
        private int _fanKeepaliveTick = 0;

        public event Action<TelemetrySnapshot> TelemetryUpdated;
        public event Action<string, AlertSeverity> NotificationRaised;
        public event Action OmenKeyTriggered;
        public event Action<string, string> OsdTriggered;
        public event Action OverlayConfigChanged;
        public event Action<string> ThemeChanged;
        public event Action PresetsChanged;
        public event Action<string[]> LightingFrameRendered;

        public AppConfig Config { get { return _config; } }
        public TelemetrySnapshot Latest { get { lock (_stateLock) { return _latest; } } }
        public TelemetryHistory History { get { return _history; } }
        public bool IsAdministrator { get { return _isAdmin; } }
        public bool IsSimulationMode { get { return _forceSimByCli || !_isAdmin || (_config != null && _config.ForceSimulationMode); } }
        public CurveOptimizerManager CoManager { get { return _coManager; } }
        public CleanCreekController CleanCreek { get { return _cleanCreek; } }
        public OmenKeyAndHooks Hooks { get { return _hooks; } }
        public ProcessOptimizerService ProcessOptimizer { get { return _procOpt; } }
        public AutomationEngine Automation { get { return _automation; } }
        public LocalApiService LocalApi { get { return _localApi; } }
        public List<CcdInfo> CpuCcdTopology { get; private set; }

        public HardwareCoordinator(AppConfig config, bool forceSimulationCli)
        {
            _config = config ?? new AppConfig();
            _forceSimByCli = forceSimulationCli;
            _isAdmin = CheckIsAdministrator();
            _coManager = new CurveOptimizerManager(_pawnIo);
            _cleanCreek = new CleanCreekController(_wmi);
            _lighting = new LightingController(_wmi);
            _lighting.FrameRendered += delegate(string[] hex4)
            {
                Action<string[]> h = LightingFrameRendered;
                if (h != null) { try { h(hex4); } catch { } }
            };
            _localApi = new LocalApiService(delegate { return Latest; }, delegate { return _config; });
            CpuCcdTopology = SystemTelemetryClient.QueryDualCcdTopology();
            _procOpt.UpdateTopology(CpuCcdTopology);
        }

        public static bool CheckIsAdministrator()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                if (id == null) return false;
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public void Initialize()
        {
            AppLogger.Info("CORE", string.Format("正在初始化 Omen8F06Hub 协调器 | Admin={0} | 模拟模式={1}",
                _isAdmin, IsSimulationMode));

            // 无论是否管理员，NVML 只读遥测与环境检查均可安全运行
            _nvml.Initialize();
            _cachedEnv = _sys.ReadEnvironmentConflicts();
            BatteryTelemetry bt = _sys.ReadBattery();
            _lastPowerOnline = bt.PowerOnline;
            _lastAppliedHpcmByte = _config.GetActivePreset().ThermalModeByte;
            _forceWmiRefresh = true;

            if (!IsSimulationMode)
            {
                _wmi.Initialize();
                _pawnIo.InitializeAll();
                _biosSettings.TryReadSnapshot(out _cachedBiosSnap);
                GraphicsMode gm;
                if (_wmi.TryGetGraphicsMode(out gm)) _cachedGfxMode = gm;
                HpWmiGpuPowerReadback gpr;
                if (_wmi.TryGetGpuPowerState(out gpr))
                {
                    _cachedDState = gpr.DState;
                    _cachedGpst = gpr.Gpst;
                }
                // 开机 CO 安全检查（若上次异常中断会自动拦截）
                HardwareOpResult coInit = _coManager.ApplyStartupIfAllowed(_config.CurveOptimizer, false);
                if (!coInit.Success) RaiseNotice(coInit.UserMessage, AlertSeverity.Warning);
            }
            else
            {
                SyncSimFromActivePreset();
                AppLogger.Info("CORE", "当前处于安全模拟模式：所有硬件写入将被虚拟化演练，不会改动物理寄存器");
            }

            _hooks.OmenKeyPressed += OnHooksOmenKey;
            _hooks.PowerLineChanged += OnHooksPowerChanged;
            _hooks.SystemResumed += OnHooksResumed;
            _hooks.StartSystemMonitors(!IsSimulationMode);
            if (_config.WinLockEnabled) _hooks.SetWinKeyLock(true);
            if (_config.HttpApiEnabled && !_forceSimByCli) _localApi.Start(_config.HttpApiPort);
            if (!IsSimulationMode && _config.Lighting != null && _config.Lighting.Enabled && _config.Lighting.UseDojoAnimation)
            {
                _lighting.Apply(_config.Lighting, false, _cachedEnv.WdlLightingEnabled);
            }

            // 立即采集首帧遥测
            PollTelemetryTick();

            // 启动 1 秒后台守护定时器
            _loopTimer = new Timer(OnLoopTimer, null, 1000, 1000);
        }

        private void OnLoopTimer(object state)
        {
            if (_disposed) return;
            try
            {
                PollTelemetryTick();
                RunThermalAndFanControlTick();
                if (_tickCounter % 3 == 0)
                {
                    TelemetrySnapshot snap = Latest;
                    _automation.Tick(this, snap);
                    _procOpt.Tick(_config, snap.PowerOnline, IsSimulationMode);
                    if (_config.Lighting != null && _config.Lighting.TempSyncMode)
                    {
                        int hot = Math.Max(snap.CpuTempC, snap.GpuAvailable ? snap.GpuTempC : 0);
                        _lighting.ApplyTemperatureReactive(_config.Lighting, hot, IsSimulationMode);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("LOOP", "1s 守护周期异常", ex.Message);
            }
        }

        public void PollTelemetryTick()
        {
            _tickCounter++;
            bool sim = IsSimulationMode;
            TelemetrySnapshot snap = new TelemetrySnapshot();
            snap.Timestamp = DateTime.Now;
            snap.IsSimulationMode = sim;
            snap.IsAdministrator = _isAdmin;
            snap.CpuUsagePct = _sys.ReadCpuUsagePct();
            double rUsed, rTotal; int rPct;
            _sys.ReadMemoryStatus(out rUsed, out rTotal, out rPct);
            snap.RamUsedGb = rUsed;
            snap.RamTotalGb = rTotal;
            snap.RamUsagePct = rPct;
            snap.CurrentRefreshRateHz = SystemTelemetryClient.GetCurrentRefreshRateHz();
            snap.WinKeyLocked = _hooks.IsWinLocked;
            snap.CleanCreekActive = _cleanCreek.IsActive;
            snap.CleanCreekRemainingSec = _cleanCreek.RemainingSeconds;
            snap.CoEnabled = _coManager.IsActive;
            snap.ActiveAllCoreCo = _coManager.ActiveAllCoreOffset;
            snap.CoCrashGuardTripped = _coManager.CrashGuardTripped;

            // 每 10 秒刷新一次低频环境/BIOS/磁盘/电源计划项
            if (_tickCounter % 10 == 1 || _cachedDrives.Count == 0)
            {
                _cachedEnv = _sys.ReadEnvironmentConflicts();
                _cachedDrives = SystemTelemetryClient.ReadFixedDrives();
                _cachedResolution = SystemTelemetryClient.GetCurrentResolutionText();
                _cachedPowerPlan = SystemTelemetryClient.GetActiveWindowsPowerPlanKey();
                if (!sim) _biosSettings.TryReadSnapshot(out _cachedBiosSnap);
            }
            snap.DiskDrives = _cachedDrives;
            snap.CurrentResolution = _cachedResolution;
            snap.ActivePowerPlanKey = _cachedPowerPlan;
            snap.GpuClockLimitMhz = sim ? _simGpuClockLimitMhz : _config.GetActivePreset().GpuClockLimitMhz;
            snap.ActiveGameProcess = _automation.ActiveGameProcess;
            snap.EcoQoSThrottledCount = _procOpt.ThrottledCount;
            snap.CoreKeepAppliedCount = _procOpt.CoreKeepAppliedCount;
            snap.HttpApiRunning = _localApi.IsRunning;
            snap.OghBackgroundRunning = _cachedEnv.OghBackgroundRunning;
            snap.HpoCapRunning = _cachedEnv.HpoCapRunning;
            snap.WdlLightingEnabled = _cachedEnv.WdlLightingEnabled;

            // 真实电池与 NVML（即使在模拟模式也可读取只读电池状态；模拟模式用于仿真散热功耗动态）
            BatteryTelemetry bt = _sys.ReadBattery();
            snap.BatteryPercent = bt.Percent;
            snap.PowerOnline = bt.PowerOnline;
            snap.BatteryCharging = bt.Charging;
            snap.BatteryChargeRateMw = bt.ChargeRateMw;
            snap.BatteryFullCapMwh = bt.FullCapMwh > 0 ? bt.FullCapMwh : 70881;
            snap.BatteryDesignCapMwh = bt.DesignCapMwh > 0 ? bt.DesignCapMwh : 83028;

            if (sim)
            {
                PopulateSimulatedTelemetry(snap);
            }
            else
            {
                PopulateLiveHardwareTelemetry(snap);
            }

            // 更新通道健康状态
            snap.WmiHealth = _wmi.Breaker.GetHealth(sim, _wmi.IsAvailable);
            snap.EcHealth = _pawnIo.EcBreaker.GetHealth(sim, _pawnIo.EcReady);
            snap.MsrHealth = _pawnIo.MsrBreaker.GetHealth(sim, _pawnIo.MsrReady);
            snap.SmuHealth = _pawnIo.SmuBreaker.GetHealth(sim, _pawnIo.SmuReady);
            snap.NvmlHealth = _nvml.Breaker.GetHealth(sim, _nvml.IsAvailable);
            snap.BiosSettingsHealth = _biosSettings.Breaker.GetHealth(sim, _biosSettings.IsAvailable);

            lock (_stateLock)
            {
                _latest = snap;
            }
            _history.Push(snap);

            Action<TelemetrySnapshot> handler = TelemetryUpdated;
            if (handler != null) { try { handler(snap); } catch { } }
        }

        private void PopulateLiveHardwareTelemetry(TelemetrySnapshot snap)
        {
            // 1. NVML RTX 5060
            NvmlGpuTelemetry nv;
            if (_nvml.TryReadTelemetry(out nv))
            {
                snap.GpuAvailable = true;
                snap.GpuName = nv.Name;
                snap.GpuTempC = nv.TempC;
                snap.GpuPowerWatts = nv.PowerWatts;
                snap.GpuEnforcedLimitW = nv.EnforcedLimitW;
                snap.GpuDefaultLimitW = nv.DefaultLimitW;
                snap.GpuMaxLimitW = nv.MaxLimitW;
                snap.GpuCoreClockMhz = nv.CoreClockMhz;
                snap.GpuMemClockMhz = nv.MemClockMhz;
                snap.GpuUsagePct = nv.GpuUtilPct;
                snap.GpuPState = nv.PState;
                snap.GpuCoreOffsetMhz = nv.CoreOffsetMhz;
                snap.GpuMemOffsetMhz = nv.MemOffsetMhz;
            }

            // 2. WMI hpqBIntM（按变更频率分级节流：风扇 2s、IR/功耗/GPU 策略 3s，写入操作后立即强制刷新，削减 >65% ACPI/EC 流量）
            bool pollFans = _forceWmiRefresh || (_tickCounter % 2 == 1);
            bool pollSlowWmi = _forceWmiRefresh || (_tickCounter % 3 == 1);
            _forceWmiRefresh = false;

            if (pollFans)
            {
                int rpm0, rpm1;
                if (_wmi.TryGetFanRpm(0, out rpm0)) _cachedFanCpuRpm = rpm0;
                if (_wmi.TryGetFanRpm(1, out rpm1)) _cachedFanGpuRpm = rpm1;
            }
            snap.FanCpuRpm = _cachedFanCpuRpm;
            snap.FanGpuRpm = _cachedFanGpuRpm;

            if (pollSlowWmi)
            {
                int ir;
                if (_wmi.TryGetIrTemp(out ir)) _cachedIrTempC = ir;
                bool mf;
                if (_wmi.TryGetMaxFan(out mf)) _cachedMaxFan = mf;

                HpWmiPowerReadback pr;
                if (_wmi.TryGetPowerLimits(out pr)) _cachedPowerReadback = pr;

                HpWmiGpuPowerReadback gpr;
                if (_wmi.TryGetGpuPowerState(out gpr))
                {
                    _cachedCtgp = gpr.Ctgp;
                    _cachedPpab = gpr.Ppab;
                    _cachedDState = gpr.DState;
                    _cachedGpst = gpr.Gpst;
                }
            }
            snap.IrTempC = _cachedIrTempC;
            snap.MaxFanActive = _cachedMaxFan;
            if (_cachedPowerReadback != null)
            {
                snap.ThermalZoneTempC = _cachedPowerReadback.RtmpC;
                snap.ActivePl1W = _cachedPowerReadback.OsplPl1W;
                snap.ActivePl2W = _cachedPowerReadback.OsptPl2W;
                snap.ActiveAtppW = _cachedPowerReadback.AtppW;
            }
            snap.CtgpEnabled = _cachedCtgp;
            snap.PpabEnabled = _cachedPpab;
            snap.CurrentGraphicsMode = _cachedGfxMode;

            // 3. 安全零冲突 CPU 温度通道：AMD Zen 5 SMN (PCI 0x00059800，零 EC 端口访问)，失败自动回退 ACPI RTMP
            int smnCpuTemp;
            if (_pawnIo.TryReadCpuSmnTempC(out smnCpuTemp))
            {
                snap.CpuTempC = smnCpuTemp;
            }
            else
            {
                snap.CpuTempC = snap.ThermalZoneTempC;
            }
            snap.TargetFanCpu100Rpm = (_lastSentFanCpu100 > 0) ? _lastSentFanCpu100 : 0;
            snap.TargetFanGpu100Rpm = (_lastSentFanGpu100 > 0) ? _lastSentFanGpu100 : 0;
            snap.RawHpcmByte = _lastAppliedHpcmByte;
            snap.FamcAutoBit = _lastFamcAuto;
            snap.EbhmBatteryHealthBit = IsBatteryHealthOn(_cachedBiosSnap.BatteryHealthManager);

            // 4. PawnIO MSR (RAPL + APERF/MPERF + CPPC)
            CpuMsrSample msr;
            if (_pawnIo.TrySampleCpuMsr(out msr))
            {
                snap.CpuPackageWatts = msr.PackageWatts;
                snap.CpuEstFreqMhz = msr.EstFreqMhz;
                snap.CppcMaxPerf = msr.CppcMaxPerf;
                snap.CppcMinPerf = msr.CppcMinPerf;
                snap.CppcEpp = msr.CppcEpp;
            }

            snap.SmuVersion = _pawnIo.SmuVersionStr;
            snap.BatteryHealthManagerValue = _cachedBiosSnap.BatteryHealthManager;
            snap.AdaptiveBatteryStatus = _cachedBiosSnap.AdaptiveBatteryStatus;
        }

        private void PopulateSimulatedTelemetry(TelemetrySnapshot snap)
        {
            _simPhase += 0.35;
            double wave = Math.Sin(_simPhase);
            double wave2 = Math.Cos(_simPhase * 0.7);

            // 若本机 NVML 可读则混入真实显卡名，其余数据在安全虚拟物理模型中响应用户调节
            NvmlGpuTelemetry realNv;
            if (_nvml.TryReadTelemetry(out realNv))
            {
                snap.GpuName = realNv.Name;
            }
            snap.GpuAvailable = (_simGfxMode != GraphicsMode.UmaOnly);
            snap.RawHpcmByte = _simHpcm;
            snap.ActivePl1W = Math.Max(HardwareConstants.Pl1MinW, _simPl1 - _irPl1ReductionW);
            snap.ActivePl2W = _simPl2;
            snap.ActiveAtppW = (_simHpcm == (byte)ThermalMode.Balanced_L2) ? 40 : _simTpp;
            snap.CppcMinPerf = _simCppcMin;
            snap.CppcMaxPerf = _simCppcMax;
            snap.CppcEpp = _simCppcEpp;

            double loadFactor = 0.25 + 0.55 * (snap.CpuUsagePct / 100.0) + 0.08 * (wave + 1.0);
            snap.CpuPackageWatts = Math.Round(Math.Min(snap.ActivePl1W, 18.0 + snap.ActivePl1W * loadFactor * 0.72), 1);
            snap.CpuEstFreqMhz = Math.Min(HardwareConstants.EstimateCppcFreqMhz(_simCppcMax),
                (int)Math.Round(2100 + 2200 * loadFactor));
            snap.CpuTempC = (int)Math.Round(Math.Max(42, Math.Min(92, 46 + snap.CpuPackageWatts * 0.42 + wave * 2.5 - _simFanCpu100 * 0.18)));
            snap.ThermalZoneTempC = Math.Max(38, snap.CpuTempC - 2);

            bool gpuBoostAllowed = (_simHpcm == (byte)ThermalMode.Performance_L7 || _simHpcm == (byte)ThermalMode.Unleashed_L8);
            int enforcedTgp = HardwareConstants.GpuBaseTgpW;
            if (gpuBoostAllowed)
            {
                if (_simCtgp) enforcedTgp += 20;
                if (_simPpab) enforcedTgp += 15;
            }
            snap.GpuDefaultLimitW = HardwareConstants.GpuBaseTgpW;
            snap.GpuMaxLimitW = HardwareConstants.GpuMaxTgpW;
            snap.GpuEnforcedLimitW = enforcedTgp;
            snap.CtgpEnabled = _simCtgp;
            snap.PpabEnabled = _simPpab;
            snap.GpuCoreOffsetMhz = _simGpuCoreOff;
            snap.GpuMemOffsetMhz = _simGpuMemOff;
            snap.GpuPowerWatts = snap.GpuAvailable ? Math.Round(18.0 + (enforcedTgp - 20) * (0.2 + 0.15 * (wave2 + 1.0)), 1) : 0;
            snap.GpuTempC = snap.GpuAvailable ? (int)Math.Round(Math.Max(39, 43 + snap.GpuPowerWatts * 0.35 + wave2 * 1.8 - _simFanGpu100 * 0.15)) : 0;
            snap.GpuCoreClockMhz = snap.GpuAvailable ? (1850 + _simGpuCoreOff + (int)(wave * 180)) : 0;
            snap.GpuMemClockMhz = snap.GpuAvailable ? (12001 + _simGpuMemOff) : 0;
            snap.GpuUsagePct = snap.GpuAvailable ? (int)Math.Max(2, Math.Min(99, 12 + 18 * (wave2 + 1.0))) : 0;
            snap.GpuPState = snap.GpuPowerWatts > 30 ? 0 : 8;

            snap.IrTempC = (int)Math.Round(34 + (snap.CpuTempC - 45) * 0.22);
            if (_cleanCreek.IsActive)
            {
                snap.TargetFanCpu100Rpm = HardwareConstants.CleanCreekCpuSpeed;
                snap.TargetFanGpu100Rpm = HardwareConstants.CleanCreekGpuSpeed;
                snap.FanCpuRpm = 3700 + (int)(wave * 35);
                snap.FanGpuRpm = 3900 + (int)(wave2 * 35);
            }
            else
            {
                snap.TargetFanCpu100Rpm = _simFanCpu100;
                snap.TargetFanGpu100Rpm = _simFanGpu100;
                int baseC = _simFanCpu100 == 0 ? (snap.CpuTempC > 55 ? 2100 : 0) : _simFanCpu100 * 100;
                int baseG = _simFanGpu100 == 0 ? (snap.GpuTempC > 52 ? 2300 : 0) : _simFanGpu100 * 100;
                snap.FanCpuRpm = Math.Max(0, baseC + (baseC > 0 ? (int)(wave * 24) : 0));
                snap.FanGpuRpm = Math.Max(0, baseG + (baseG > 0 ? (int)(wave2 * 24) : 0));
            }
            snap.EbhmBatteryHealthBit = _simBhmOn;
            snap.BatteryHealthManagerValue = _simBhmOn ? HpBiosSettingsClient.ValueBhmOn : HpBiosSettingsClient.ValueBhmOff;
            snap.AdaptiveBatteryStatus = "Activated";
            snap.CurrentGraphicsMode = _simGfxMode;
            snap.SmuVersion = "4.98.27.0 (Sim)";
        }

        private void RunThermalAndFanControlTick()
        {
            TelemetrySnapshot snap = Latest;
            if (snap == null) return;

            // 1. 检查 CleanCreek 除尘倒计时与温度/拔电保护
            if (_cleanCreek.IsActive)
            {
                _cleanCreek.TickCheck(snap, RaiseNotice);
                return;
            }

            PresetProfile active = _config.GetActivePreset();
            FanControlMode fanMode = (FanControlMode)active.FanModeInt;

            // 2. 评估风扇策略（含 95°C CPU / 87°C GPU 超温熔断守护）
            FanEvaluationResult eval = _fanEngine.Evaluate(
                fanMode,
                snap.CpuTempC,
                snap.GpuTempC,
                snap.IrTempC,
                snap.GpuAvailable,
                _config,
                active.ManualFanCpu100Rpm,
                active.ManualFanGpu100Rpm);

            lock (_stateLock)
            {
                _latest.ThermalOverrideActive = eval.ThermalOverrideActive;
            }

            if (eval.ThermalOverrideActive && _tickCounter % 10 == 0)
            {
                RaiseNotice(string.Format("高温安全保护已触发（CPU {0}°C / GPU {1}°C），已强制拉升风扇至 {2}/{3} RPM！",
                    snap.CpuTempC, snap.GpuTempC, eval.TargetCpu100Rpm * 100, eval.TargetGpu100Rpm * 100), AlertSeverity.Danger);
            }

            // 3. 写入风扇目标（保活策略：每 25s 刷新一次 GM27(0) + GM2E，或目标转速变化时立即写入）
            _fanKeepaliveTick++;
            bool changed = (eval.TargetCpu100Rpm != _lastSentFanCpu100) || (eval.TargetGpu100Rpm != _lastSentFanGpu100);
            bool needKeepalive = (!eval.ShouldUseBiosAuto && _fanKeepaliveTick >= 25);

            if (changed || needKeepalive)
            {
                _fanKeepaliveTick = 0;
                _lastSentFanCpu100 = eval.TargetCpu100Rpm;
                _lastSentFanGpu100 = eval.TargetGpu100Rpm;

                if (IsSimulationMode)
                {
                    _simFanCpu100 = eval.ShouldUseBiosAuto ? 0 : eval.TargetCpu100Rpm;
                    _simFanGpu100 = eval.ShouldUseBiosAuto ? 0 : eval.TargetGpu100Rpm;
                }
                else
                {
                    if (eval.ShouldUseBiosAuto)
                    {
                        _wmi.SetFanSpeed100Rpm(0, 0);
                        _wmi.SetMaxFanOrKeepalive(false);
                        _lastFamcAuto = true;
                    }
                    else
                    {
                        // 8F06 实测铁律：必须保证 FAMC=0 软件控扇生效
                        if (_lastFamcAuto)
                        {
                            ThermalMode tm = (ThermalMode)active.ThermalModeByte;
                            if (_wmi.SetThermalMode(tm, false).Success)
                            {
                                _lastAppliedHpcmByte = (byte)tm;
                                _lastFamcAuto = false;
                            }
                        }
                        _wmi.SetMaxFanOrKeepalive(false);
                        _wmi.SetFanSpeed100Rpm(eval.TargetCpu100Rpm, eval.TargetGpu100Rpm);
                    }
                }
            }

            // 4. 可选 IR 机身表面温控 PL1 保护（每 30 秒检查一次）
            if (_config.IrPl1ProtectionEnabled && _tickCounter % 30 == 0 && snap.IrTempC > 0)
            {
                if (snap.IrTempC >= _config.IrThrottleThresholdC && _irPl1ReductionW < 25)
                {
                    _irPl1ReductionW += 5;
                    int nextPl1 = Math.Max(HardwareConstants.Pl1MinW, active.CpuPl1W - _irPl1ReductionW);
                    ApplyPowerLimitsOnly(nextPl1, Math.Max(nextPl1, active.CpuPl2W), active.TppW);
                    AppLogger.Warn("THERMAL", string.Format("IR 机身温度 {0}°C >= {1}°C，已安全降低 PL1 至 {2}W",
                        snap.IrTempC, _config.IrThrottleThresholdC, nextPl1));
                }
                else if (snap.IrTempC <= _config.IrThrottleThresholdC - 4 && _irPl1ReductionW > 0)
                {
                    _irPl1ReductionW = Math.Max(0, _irPl1ReductionW - 5);
                    int nextPl1 = Math.Max(HardwareConstants.Pl1MinW, active.CpuPl1W - _irPl1ReductionW);
                    ApplyPowerLimitsOnly(nextPl1, Math.Max(nextPl1, active.CpuPl2W), active.TppW);
                }
            }
        }

        // ─── 原子化预设切换（严格遵循 8F06 GM1A -> 300ms -> GM22 + GM29 三步联动） ───
        public HardwareOpResult ApplyPreset(string presetId)
        {
            return ApplyPreset(presetId, null);
        }

        public HardwareOpResult ApplyPreset(string presetId, string osdTitleOverride)
        {
            PresetProfile p = _config.FindPreset(presetId);
            if (p == null) return HardwareOpResult.Fail("未找到指定预设: " + presetId);

            _config.ActivePresetId = p.Id;
            _irPl1ReductionW = 0;
            _fanEngine.ResetState();
            _lastSentFanCpu100 = -1;
            _lastSentFanGpu100 = -1;

            bool sim = IsSimulationMode;
            List<string> warnings = new List<string>();
            string osdTitle = string.IsNullOrEmpty(osdTitleOverride) ? ("预设 · " + p.Name) : osdTitleOverride;
            string osdSub = string.Format("PL1 {0}W / PL2 {1}W · GPU {2}", p.CpuPl1W, p.CpuPl2W, p.GpuPpab ? "115W 满血" : "80W 标准");

            if (sim)
            {
                SyncSimFromActivePreset();
                SaveConfigQuiet();
                AppLogger.Audit("PRESET", string.Format("[模拟模式] 切换预设 -> {0}", p.Name));
                RaiseNotice(string.Format("[模拟] 已切换至「{0}」预设", p.Name), AlertSeverity.Success);
                RaiseOsd(osdTitle, osdSub + " [模拟]");
                PollTelemetryTick();
                return HardwareOpResult.Ok("已切换预设（模拟模式）: " + p.Name, true);
            }

            // 步骤 1：下发 GM1A (模式字节 + FAMC=0 允许软件控扇)
            ThermalMode tm = (ThermalMode)p.ThermalModeByte;
            bool famcAuto = ((FanControlMode)p.FanModeInt == FanControlMode.AutoBios);
            HardwareOpResult r1 = _wmi.SetThermalMode(tm, famcAuto);
            if (r1.Success)
            {
                _lastAppliedHpcmByte = (byte)tm;
                _lastFamcAuto = famcAuto;
            }
            else warnings.Add("模式切换: " + r1.UserMessage);

            // 等待 EC 稳定再触发 NPCF 联动
            Thread.Sleep(300);

            // 步骤 2：下发 GM22 (CTGP + PPAB，触发 Notify(NPCF, 0xC0))
            HardwareOpResult r2 = _wmi.SetGpuPowerPolicy(p.GpuCtgp, p.GpuPpab, _cachedDState, _cachedGpst);
            if (!r2.Success) warnings.Add("GPU 策略: " + r2.UserMessage);

            // 步骤 3：下发 GM29 (PL1/PL2/TPP，同样触发 Notify(NPCF, 0xC0))
            bool applyTpp = (tm == ThermalMode.Performance_L7 || tm == ThermalMode.Unleashed_L8);
            HardwareOpResult r3 = _wmi.SetPowerLimits(p.CpuPl1W, p.CpuPl2W, p.TppW, applyTpp);
            if (!r3.Success) warnings.Add("功耗墙: " + r3.UserMessage);

            // 步骤 4：9955HX CPPC 限频
            int targetMax = p.CppcLimitEnabled ? p.CppcMaxPerf : HardwareConstants.CppcHighestPerf;
            int targetMin = p.CppcLimitEnabled ? p.CppcMinPerf : HardwareConstants.CppcLowestPerf;
            int targetEpp = p.CppcLimitEnabled ? p.CppcEpp : 0;
            HardwareOpResult r4 = _pawnIo.ApplyCppcLimitAllCores(targetMin, targetMax, targetEpp);
            if (!r4.Success) warnings.Add("CPPC 限频: " + r4.UserMessage);

            // 步骤 5：RTX 5060 NVML 频率偏移 + 可选 GPU 锁频
            if (_nvml.IsAvailable)
            {
                HardwareOpResult r5 = _nvml.SetClockOffsets(p.GpuCoreOffsetMhz, p.GpuMemOffsetMhz);
                if (!r5.Success) warnings.Add("GPU 超频: " + r5.UserMessage);
                _nvml.SetGpuClockLimit(p.GpuClockLimitMhz);
            }

            // 步骤 6：可选刷新率与 Windows 电源计划联动（多屏/外接显示器保护生效时跳过刷新率切换防黑屏）
            if (p.TargetRefreshRateHz > 0 && !AutomationEngine.ShouldSkipRefreshSwitchForExternalMonitor(this))
            {
                SystemTelemetryClient.SetRefreshRateHz(p.TargetRefreshRateHz);
            }
            if (!string.IsNullOrEmpty(p.WindowsPowerPlan))
            {
                SystemTelemetryClient.SetWindowsPowerPlan(p.WindowsPowerPlan);
                _cachedPowerPlan = p.WindowsPowerPlan;
            }

            _forceWmiRefresh = true;
            SaveConfigQuiet();
            PollTelemetryTick();
            RaiseOsd(osdTitle, osdSub);

            if (warnings.Count == 0)
            {
                RaiseNotice(string.Format("已完整应用「{0}」预设（GM1A→GM22→GM29→CPPC→NVML）", p.Name), AlertSeverity.Success);
                return HardwareOpResult.Ok("已切换预设: " + p.Name);
            }
            string wText = string.Join("；", warnings.ToArray());
            RaiseNotice(string.Format("已切换至「{0}」，部分子项受限：{1}", p.Name, wText), AlertSeverity.Warning);
            return HardwareOpResult.Ok("部分生效: " + wText);
        }

        public HardwareOpResult ApplyPowerLimitsOnly(int pl1W, int pl2W, int tppW)
        {
            PresetProfile p = _config.GetActivePreset();
            int s1, s2, st; string w;
            SafetyGuard.ValidatePowerLimits(pl1W, pl2W, tppW, out s1, out s2, out st, out w);
            p.CpuPl1W = s1; p.CpuPl2W = s2; p.TppW = st;
            SaveConfigQuiet();

            if (IsSimulationMode)
            {
                _simPl1 = s1; _simPl2 = s2; _simTpp = st;
                return HardwareOpResult.Ok(string.Format("[模拟] 功耗墙已更新 PL1={0}W / PL2={1}W / TPP={2}W", s1, s2, st), true);
            }
            ThermalMode tm = (ThermalMode)p.ThermalModeByte;
            bool applyTpp = (tm == ThermalMode.Performance_L7 || tm == ThermalMode.Unleashed_L8);
            _forceWmiRefresh = true;
            return _wmi.SetPowerLimits(s1, s2, st, applyTpp);
        }

        public HardwareOpResult ApplyThermalModeOnly(ThermalMode mode)
        {
            PresetProfile p = _config.GetActivePreset();
            p.ThermalModeByte = (byte)mode;
            SaveConfigQuiet();

            if (IsSimulationMode)
            {
                _simHpcm = (byte)mode;
                return HardwareOpResult.Ok("[模拟] 模式已切换为 " + HardwareConstants.GetThermalModeDisplayName(mode), true);
            }

            bool famcAuto = ((FanControlMode)p.FanModeInt == FanControlMode.AutoBios);
            HardwareOpResult r1 = _wmi.SetThermalMode(mode, famcAuto);
            if (!r1.Success) return r1;
            _lastAppliedHpcmByte = (byte)mode;
            _lastFamcAuto = famcAuto;
            Thread.Sleep(300);
            _wmi.SetGpuPowerPolicy(p.GpuCtgp, p.GpuPpab, _cachedDState, _cachedGpst);
            bool applyTpp = (mode == ThermalMode.Performance_L7 || mode == ThermalMode.Unleashed_L8);
            _wmi.SetPowerLimits(p.CpuPl1W, p.CpuPl2W, p.TppW, applyTpp);
            _forceWmiRefresh = true;
            return HardwareOpResult.Ok("已切换模式并联动刷新 NPCF：" + HardwareConstants.GetThermalModeDisplayName(mode));
        }

        public HardwareOpResult ApplyCppcOnly(bool enabled, int minPerf, int maxPerf, int epp)
        {
            PresetProfile p = _config.GetActivePreset();
            p.CppcLimitEnabled = enabled;
            p.CppcMinPerf = minPerf;
            p.CppcMaxPerf = maxPerf;
            p.CppcEpp = epp;
            SaveConfigQuiet();

            int tMin = enabled ? minPerf : HardwareConstants.CppcLowestPerf;
            int tMax = enabled ? maxPerf : HardwareConstants.CppcHighestPerf;
            int tEpp = enabled ? epp : 0;

            if (IsSimulationMode)
            {
                _simCppcMin = tMin; _simCppcMax = tMax; _simCppcEpp = tEpp;
                return HardwareOpResult.Ok(enabled
                    ? string.Format("[模拟] CPPC 限频 ~{0} MHz (EPP={1})", HardwareConstants.EstimateCppcFreqMhz(tMax), tEpp)
                    : "[模拟] CPPC 已恢复无限制满血", true);
            }
            return _pawnIo.ApplyCppcLimitAllCores(tMin, tMax, tEpp);
        }

        public HardwareOpResult ApplyGpuSettings(bool ctgp, bool ppab, int coreMhz, int memMhz)
        {
            PresetProfile p = _config.GetActivePreset();
            int sCore, sMem; string w;
            SafetyGuard.ValidateGpuOffsets(coreMhz, memMhz, out sCore, out sMem, out w);
            p.GpuCtgp = ctgp; p.GpuPpab = ppab;
            p.GpuCoreOffsetMhz = sCore; p.GpuMemOffsetMhz = sMem;
            SaveConfigQuiet();

            if (IsSimulationMode)
            {
                _simCtgp = ctgp; _simPpab = ppab;
                _simGpuCoreOff = sCore; _simGpuMemOff = sMem;
                return HardwareOpResult.Ok(string.Format("[模拟] GPU 策略已更新 (CTGP={0}, PPAB={1}, Core={2:+#;-#;0}, Mem={3:+#;-#;0})",
                    ctgp, ppab, sCore, sMem), true);
            }
            HardwareOpResult r1 = _wmi.SetGpuPowerPolicy(ctgp, ppab, _cachedDState, _cachedGpst);
            HardwareOpResult r2 = _nvml.SetClockOffsets(sCore, sMem);
            _forceWmiRefresh = true;
            if (r1.Success && r2.Success) return HardwareOpResult.Ok("GPU 功耗与频率偏移均已应用");
            return HardwareOpResult.Fail(string.Format("GPU 应用部分异常：{0} / {1}", r1.UserMessage, r2.UserMessage),
                (r1.RawErrorContext ?? "") + " " + (r2.RawErrorContext ?? ""));
        }

        public HardwareOpResult ApplyGpuClockLimit(int maxMhz)
        {
            PresetProfile p = _config.GetActivePreset();
            int safe = (maxMhz <= 0) ? 0 : Math.Max(900, Math.Min(2700, maxMhz));
            p.GpuClockLimitMhz = safe;
            SaveConfigQuiet();
            if (IsSimulationMode)
            {
                _simGpuClockLimitMhz = safe;
                PollTelemetryTick();
                return HardwareOpResult.Ok(safe <= 0 ? "[模拟] GPU 频率上限已恢复无限制" : string.Format("[模拟] GPU 频率上限已锁至 {0} MHz", safe), true);
            }
            HardwareOpResult r = _nvml.SetGpuClockLimit(safe);
            PollTelemetryTick();
            return r;
        }

        public HardwareOpResult ApplyWindowsPowerPlan(string planKey)
        {
            PresetProfile p = _config.GetActivePreset();
            p.WindowsPowerPlan = planKey ?? "";
            SaveConfigQuiet();
            if (IsSimulationMode)
            {
                _cachedPowerPlan = string.IsNullOrEmpty(planKey) ? "balanced" : planKey;
                PollTelemetryTick();
                return HardwareOpResult.Ok("[模拟] Windows 电源计划已切换", true);
            }
            HardwareOpResult r = SystemTelemetryClient.SetWindowsPowerPlan(planKey);
            _cachedPowerPlan = SystemTelemetryClient.GetActiveWindowsPowerPlanKey();
            PollTelemetryTick();
            return r;
        }

        public HardwareOpResult TrimMemoryNow()
        {
            HardwareOpResult r = _sys.TrimMemoryWorkingSets();
            PollTelemetryTick();
            RaiseOsd("内存清理完成", r.UserMessage);
            return r;
        }

        public void SetWinKeyLock(bool locked)
        {
            _config.WinLockEnabled = locked;
            _hooks.SetWinKeyLock(locked);
            SaveConfigQuiet();
            PollTelemetryTick();
        }

        public void SetOverlayEnabled(bool enabled)
        {
            _config.Overlay.Enabled = enabled;
            SaveConfigQuiet();
            NotifyOverlayChanged();
        }

        public void NotifyOverlayChanged()
        {
            Action h = OverlayConfigChanged;
            if (h != null) { try { h(); } catch { } }
        }

        public void SetThemeMode(string themeMode)
        {
            string norm = (themeMode == "Light") ? "Light" : "Dark";
            _config.ThemeMode = norm;
            SaveConfigQuiet();
            Action<string> h = ThemeChanged;
            if (h != null) { try { h(norm); } catch { } }
        }

        public HardwareOpResult SetHttpApiEnabled(bool enabled, int port)
        {
            _config.HttpApiEnabled = enabled;
            _config.HttpApiPort = (port >= 1024 && port <= 65535) ? port : 5055;
            SaveConfigQuiet();
            if (!enabled)
            {
                _localApi.Stop();
                PollTelemetryTick();
                return HardwareOpResult.Ok("本地 HTTP API 服务已停止");
            }
            HardwareOpResult r = _localApi.Start(_config.HttpApiPort);
            if (!r.Success) { _config.HttpApiEnabled = false; SaveConfigQuiet(); }
            PollTelemetryTick();
            return r;
        }

        public HardwareOpResult SaveCurrentAsCustomPreset(string displayName)
        {
            string cleanName = string.IsNullOrWhiteSpace(displayName) ? ("自定义 " + (_config.Presets.Count + 1)) : displayName.Trim();
            PresetProfile cur = _config.GetActivePreset();
            string id = "custom_" + DateTime.Now.ToString("HHmmss");
            PresetProfile copy = new PresetProfile
            {
                Id = id,
                Name = cleanName,
                Subtitle = string.Format("自定义 · {0}/{1}W · TPP {2}W · GPU {3:+#;-#;0}/{4:+#;-#;0}",
                    cur.CpuPl1W, cur.CpuPl2W, cur.TppW, cur.GpuCoreOffsetMhz, cur.GpuMemOffsetMhz),
                AccentHex = "#60CDFF",
                ThermalModeByte = cur.ThermalModeByte,
                CpuPl1W = cur.CpuPl1W,
                CpuPl2W = cur.CpuPl2W,
                TppW = cur.TppW,
                CppcLimitEnabled = cur.CppcLimitEnabled,
                CppcMinPerf = cur.CppcMinPerf,
                CppcMaxPerf = cur.CppcMaxPerf,
                CppcEpp = cur.CppcEpp,
                GpuCtgp = cur.GpuCtgp,
                GpuPpab = cur.GpuPpab,
                GpuCoreOffsetMhz = cur.GpuCoreOffsetMhz,
                GpuMemOffsetMhz = cur.GpuMemOffsetMhz,
                GpuClockLimitMhz = cur.GpuClockLimitMhz,
                FanModeInt = cur.FanModeInt,
                ManualFanCpu100Rpm = cur.ManualFanCpu100Rpm,
                ManualFanGpu100Rpm = cur.ManualFanGpu100Rpm,
                TargetRefreshRateHz = cur.TargetRefreshRateHz,
                WindowsPowerPlan = cur.WindowsPowerPlan
            };
            _config.Presets.Add(copy);
            _config.ActivePresetId = id;
            SaveConfigQuiet();
            Action h = PresetsChanged;
            if (h != null) { try { h(); } catch { } }
            return HardwareOpResult.Ok("已保存自定义预设：「" + cleanName + "」");
        }

        public HardwareOpResult ExecuteQuickAction(string actionKey)
        {
            if (actionKey == "game_ready")
            {
                ApplyPreset("gpu_priority", "一键游戏开黑");
                AutomationEngine.TrySwitchHighestRefreshRate(this);
                SetWinKeyLock(true);
                _sys.TrimMemoryWorkingSets();
                RaiseNotice("一键开黑就绪：GPU 优先 + 最高刷新率 + 锁 Win 键 + 清理内存", AlertSeverity.Success);
                return HardwareOpResult.Ok("一键开黑已就绪");
            }
            if (actionKey == "silent_library")
            {
                ApplyPreset("eco", "一键图书馆静音");
                AutomationEngine.TrySwitchLowestRefreshRate(this);
                _config.Lighting.Enabled = false;
                ApplyLighting();
                _config.EcoQoS.Enabled = true;
                SaveConfigQuiet();
                RaiseNotice("一键静音就绪：超静音续航 + 60Hz + 关键盘灯 + EcoQoS", AlertSeverity.Success);
                return HardwareOpResult.Ok("一键图书馆静音已生效");
            }
            if (actionKey == "cool_purge")
            {
                _sys.TrimMemoryWorkingSets();
                ApplyFanSettings(FanControlMode.ManualFixed, 50, 50);
                RaiseOsd("一键强冷清理", "内存已释放 · 双扇 5000 RPM 强冷");
                RaiseNotice("已释放内存并开启双扇 5000 RPM 强冷（降温后可切回自动）", AlertSeverity.Info);
                return HardwareOpResult.Ok("一键强冷清理已执行");
            }
            return HardwareOpResult.Fail("未知快捷操作");
        }

        private int _preBoostFanMode = -1;
        private int _preBoostManualCpu = 0;
        private int _preBoostManualGpu = 0;

        /// <summary>
        /// 游戏局内/托盘实时步进调整双扇转速（如 +5 / -5 即 +-500 RPM），安全钳位在 1500..5400 RPM 并弹 OSD 提示。
        /// </summary>
        public HardwareOpResult AdjustFanSpeedStep(int delta100Rpm)
        {
            TelemetrySnapshot s = Latest;
            PresetProfile p = _config.GetActivePreset();
            int baseCpu = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed && p.ManualFanCpu100Rpm >= HardwareConstants.FanMinNonZero100Rpm)
                ? p.ManualFanCpu100Rpm
                : Math.Max(HardwareConstants.FanMinNonZero100Rpm, (int)Math.Round((s != null ? s.FanCpuRpm : 2400) / 100.0));
            int baseGpu = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed && p.ManualFanGpu100Rpm >= HardwareConstants.FanMinNonZero100Rpm)
                ? p.ManualFanGpu100Rpm
                : Math.Max(HardwareConstants.FanMinNonZero100Rpm, (int)Math.Round((s != null ? s.FanGpuRpm : 2400) / 100.0));

            int nextCpu = Math.Max(HardwareConstants.FanMinNonZero100Rpm, Math.Min(HardwareConstants.FanMaxSafe100Rpm, baseCpu + delta100Rpm));
            int nextGpu = Math.Max(HardwareConstants.FanMinNonZero100Rpm, Math.Min(HardwareConstants.FanMaxSafe100Rpm, baseGpu + delta100Rpm));

            HardwareOpResult res = ApplyFanSettings(FanControlMode.ManualFixed, nextCpu, nextGpu);
            RaiseOsd(
                string.Format("手动调扇 · {0} / {1} RPM", nextCpu * 100, nextGpu * 100),
                string.Format("CPU {0}°C · GPU {1}°C · 95°C/87°C 高温兜底生效中", s != null ? s.CpuTempC : 0, s != null ? s.GpuTempC : 0));
            return res;
        }

        /// <summary>
        /// 一键在「5000 RPM 双扇强冷」与「恢复智能曲线/原模式」之间快速切换（游戏内热键 Ctrl+Alt+F）。
        /// </summary>
        public HardwareOpResult ToggleMaxCoolFan()
        {
            PresetProfile p = _config.GetActivePreset();
            bool isMaxNow = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed && p.ManualFanCpu100Rpm >= 48);
            if (isMaxNow)
            {
                FanControlMode restore = (_preBoostFanMode >= 0 && _preBoostFanMode != (int)FanControlMode.ManualFixed)
                    ? (FanControlMode)_preBoostFanMode
                    : FanControlMode.OfficialPerformanceCurve;
                HardwareOpResult r = ApplyFanSettings(restore, _preBoostManualCpu, _preBoostManualGpu);
                RaiseOsd("风扇已恢复智能曲线", "已退出强冷模式，按温度自动安静调速");
                return r;
            }
            else
            {
                _preBoostFanMode = p.FanModeInt;
                _preBoostManualCpu = p.ManualFanCpu100Rpm;
                _preBoostManualGpu = p.ManualFanGpu100Rpm;
                HardwareOpResult r = ApplyFanSettings(FanControlMode.ManualFixed, 50, 50);
                RaiseOsd("双扇强冷已开启 · 5000 RPM", "按 Ctrl+Alt+F 可随时恢复智能曲线");
                return r;
            }
        }

        /// <summary>
        /// 温和结束可能抢写功耗墙/风扇/键盘灯光的 OmenCommandCenterBackground 进程。
        /// </summary>
        public HardwareOpResult TryStopOghConflictProcess()
        {
            try
            {
                int killed = 0;
                System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcessesByName("OmenCommandCenterBackground");
                for (int i = 0; i < ps.Length; i++)
                {
                    try { ps[i].Kill(); killed++; }
                    catch { }
                    finally { try { ps[i].Dispose(); } catch { } }
                }
                _cachedEnv = _sys.ReadEnvironmentConflicts();
                PollTelemetryTick();
                if (killed > 0)
                {
                    AppLogger.Audit("CONFLICT", "已结束 OmenCommandCenterBackground 后台进程，消除功耗/风扇/灯效抢写");
                    return HardwareOpResult.Ok("已结束 OmenCommandCenterBackground 抢写进程");
                }
                return HardwareOpResult.Ok("未检测到运行中的 OmenCommandCenterBackground 进程");
            }
            catch (Exception ex)
            {
                return HardwareOpResult.Fail("结束 OGH 后台进程失败（请确保管理员运行）", ex.Message);
            }
        }

        public HardwareOpResult ApplyFanSettings(FanControlMode mode, int manualCpu100, int manualGpu100)
        {
            PresetProfile p = _config.GetActivePreset();
            p.FanModeInt = (int)mode;
            p.ManualFanCpu100Rpm = ConfigStore.SanitizeFanSpeed(manualCpu100);
            p.ManualFanGpu100Rpm = ConfigStore.SanitizeFanSpeed(manualGpu100);
            _fanEngine.ResetState();
            _lastSentFanCpu100 = -1;
            _lastSentFanGpu100 = -1;
            SaveConfigQuiet();
            RunThermalAndFanControlTick();
            return HardwareOpResult.Ok("风扇策略已更新", IsSimulationMode);
        }

        public HardwareOpResult SetBatteryHealthCare(bool enableMaxHealth)
        {
            if (IsSimulationMode)
            {
                _simBhmOn = enableMaxHealth;
                PollTelemetryTick();
                return HardwareOpResult.Ok(string.Format("[模拟] Battery Health Manager 已切换为 {0}",
                    enableMaxHealth ? "开启养护 (约 80% 上限)" : "关闭养护 (100% 满充)"), true);
            }
            HardwareOpResult res = _biosSettings.SetBatteryHealthCare(enableMaxHealth);
            if (res.Success)
            {
                _biosSettings.TryReadSnapshot(out _cachedBiosSnap);
                PollTelemetryTick();
            }
            return res;
        }

        public HardwareOpResult SetGraphicsMode(GraphicsMode target)
        {
            string valErr;
            if (!SafetyGuard.ValidateGraphicsModeTarget(target, out valErr))
                return HardwareOpResult.Fail(valErr);

            if (IsSimulationMode)
            {
                _simGfxMode = target;
                PollTelemetryTick();
                return HardwareOpResult.Ok(string.Format("[模拟] 已写入 BIOS 显卡模式 {0}（实机需重启生效）",
                    HardwareConstants.GetGraphicsModeDisplayName(target)), true);
            }
            HardwareOpResult res = _wmi.SetGraphicsMode(target);
            if (res.Success) _cachedGfxMode = target;
            return res;
        }

        public HardwareOpResult ApplyLighting()
        {
            SaveConfigQuiet();
            return _lighting.Apply(_config.Lighting, IsSimulationMode, Latest.WdlLightingEnabled);
        }

        public HardwareOpResult ApplyCurveOptimizer()
        {
            SaveConfigQuiet();
            return _coManager.ApplyConfig(_config.CurveOptimizer, IsSimulationMode);
        }

        public HardwareOpResult ResetCurveOptimizer()
        {
            _config.CurveOptimizer.Enabled = false;
            _config.CurveOptimizer.AllCoreOffset = 0;
            for (int i = 0; i < _config.CurveOptimizer.PerCoreOffsets.Length; i++)
                _config.CurveOptimizer.PerCoreOffsets[i] = 0;
            SaveConfigQuiet();
            return _coManager.ResetToZero(IsSimulationMode);
        }

        public void SetForceSimulationMode(bool enable)
        {
            _config.ForceSimulationMode = enable;
            SaveConfigQuiet();
            if (enable) SyncSimFromActivePreset();
            else if (_isAdmin)
            {
                if (!_wmi.IsAvailable) _wmi.Initialize();
                if (!_pawnIo.SmuReady || !_pawnIo.MsrReady) _pawnIo.InitializeAll();
                _forceWmiRefresh = true;
                _biosSettings.TryReadSnapshot(out _cachedBiosSnap);
                GraphicsMode gm;
                if (_wmi.TryGetGraphicsMode(out gm)) _cachedGfxMode = gm;
                HpWmiGpuPowerReadback gpr;
                if (_wmi.TryGetGpuPowerState(out gpr))
                {
                    _cachedDState = gpr.DState;
                    _cachedGpst = gpr.Gpst;
                }
                _hooks.StartSystemMonitors(true);
            }
            PollTelemetryTick();
            RaiseNotice(enable ? "已切换至安全模拟模式（暂停硬件写入）"
                : (_isAdmin ? "已恢复实机硬件控制模式" : "当前非管理员权限，仍保持安全模拟模式"), AlertSeverity.Info);
        }

        public void ResetAllCircuitBreakers()
        {
            _wmi.Breaker.Reset();
            _biosSettings.Breaker.Reset();
            _pawnIo.EcBreaker.Reset();
            _pawnIo.MsrBreaker.Reset();
            _pawnIo.SmuBreaker.Reset();
            _nvml.Breaker.Reset();
            AppLogger.Info("BREAKER", "已手动重置所有硬件通道熔断器");
            RaiseNotice("已重置全部硬件通道熔断器", AlertSeverity.Info);
        }

        public void CycleNextPreset()
        {
            if (_config.Presets == null || _config.Presets.Count == 0) return;
            int idx = 0;
            for (int i = 0; i < _config.Presets.Count; i++)
            {
                if (string.Equals(_config.Presets[i].Id, _config.ActivePresetId, StringComparison.OrdinalIgnoreCase))
                {
                    idx = (i + 1) % _config.Presets.Count;
                    break;
                }
            }
            ApplyPreset(_config.Presets[idx].Id);
        }

        private void SyncSimFromActivePreset()
        {
            PresetProfile p = _config.GetActivePreset();
            _simHpcm = p.ThermalModeByte;
            _simPl1 = p.CpuPl1W;
            _simPl2 = p.CpuPl2W;
            _simTpp = p.TppW;
            _simCppcMin = p.CppcLimitEnabled ? p.CppcMinPerf : HardwareConstants.CppcLowestPerf;
            _simCppcMax = p.CppcLimitEnabled ? p.CppcMaxPerf : HardwareConstants.CppcHighestPerf;
            _simCppcEpp = p.CppcLimitEnabled ? p.CppcEpp : 0;
            _simCtgp = p.GpuCtgp;
            _simPpab = p.GpuPpab;
            _simGpuCoreOff = p.GpuCoreOffsetMhz;
            _simGpuMemOff = p.GpuMemOffsetMhz;
            _simGpuClockLimitMhz = p.GpuClockLimitMhz;
            _simFanCpu100 = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed) ? p.ManualFanCpu100Rpm : 22;
            _simFanGpu100 = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed) ? p.ManualFanGpu100Rpm : 24;
        }

        private void OnHooksOmenKey()
        {
            OmenKeyAction act = (OmenKeyAction)_config.OmenKeyActionInt;
            if (act == OmenKeyAction.CyclePreset)
            {
                CycleNextPreset();
            }
            else if (act == OmenKeyAction.ToggleWindow)
            {
                Action h = OmenKeyTriggered;
                if (h != null) { try { h(); } catch { } }
            }
            else if (act == OmenKeyAction.TogglePerformanceOverlay)
            {
                SetOverlayEnabled(!_config.Overlay.Enabled);
                RaiseOsd(_config.Overlay.Enabled ? "游戏监控浮窗已开启" : "游戏监控浮窗已隐藏", "热键 Ctrl+Alt+O 也可随时开关");
            }
        }

        public static bool ShouldCommitPowerChange(bool lastCommittedOnline, bool confirmedOnlineAfterDebounce)
        {
            return lastCommittedOnline != confirmedOnlineAfterDebounce;
        }

        private static bool IsBatteryHealthOn(string bhmValue)
        {
            if (string.IsNullOrEmpty(bhmValue)) return false;
            return bhmValue.IndexOf("On", StringComparison.OrdinalIgnoreCase) >= 0
                || bhmValue.IndexOf("Enable", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OnHooksPowerChanged()
        {
            // 4 秒瞬态电源防抖：彻底拦截 1~2 秒伪交流电闪断，避免误切预设与外接显示器黑屏重握
            lock (_powerDebounceLock)
            {
                if (_disposed) return;
                if (_powerDebounceTimer == null)
                {
                    _powerDebounceTimer = new Timer(OnPowerDebounceElapsed, null, PowerChangeDebounceMs, Timeout.Infinite);
                }
                else
                {
                    _powerDebounceTimer.Change(PowerChangeDebounceMs, Timeout.Infinite);
                }
            }
        }

        private void OnPowerDebounceElapsed(object state)
        {
            if (_disposed) return;
            try
            {
                BatteryTelemetry bt = _sys.ReadBattery();
                if (!ShouldCommitPowerChange(_lastPowerOnline, bt.PowerOnline))
                {
                    AppLogger.Info("POWER", string.Format("检测到 <{0}s 瞬态电源抖动，当前仍为 {1}，已自动忽略",
                        PowerChangeDebounceMs / 1000, bt.PowerOnline ? "AC 交流供电" : "电池供电"));
                    return;
                }
                _lastPowerOnline = bt.PowerOnline;
                if (_config.Automation != null && _config.Automation.Enabled && _config.Automation.AutoAcBatterySwitch)
                {
                    _automation.HandlePowerLineChanged(this, bt.PowerOnline);
                }
                else if (_config.AutoSwitchOnAcChange)
                {
                    string target = bt.PowerOnline ? _config.AcPresetId : _config.BatteryPresetId;
                    AppLogger.Info("POWER", string.Format("电源状态稳定变更为 {0}，自动切换预设 -> {1}",
                        bt.PowerOnline ? "AC 交流供电" : "电池供电", target));
                    ApplyPreset(target);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("POWER", "电源防抖回调处理异常", ex.Message);
            }
        }

        private void OnHooksResumed()
        {
            if (IsSimulationMode) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(2500);
                if (_disposed) return;
                _wmi.Initialize();
                ApplyPreset(_config.ActivePresetId);
            });
        }

        public void SaveConfigQuiet()
        {
            string err;
            if (!ConfigStore.Save(_config, out err))
                AppLogger.Warn("CONFIG", "保存配置失败", err);
        }

        private void RaiseNotice(string msg, AlertSeverity sev)
        {
            Action<string, AlertSeverity> h = NotificationRaised;
            if (h != null) { try { h(msg, sev); } catch { } }
        }

        private void RaiseOsd(string title, string subtitle)
        {
            if (_config != null && _config.Overlay != null && !_config.Overlay.OsdEnabled) return;
            Action<string, string> h = OsdTriggered;
            if (h != null) { try { h(title, subtitle); } catch { } }
        }

        /// <summary>
        /// 退出或未捕获异常时的硬件安全兜底：
        ///   - 若正在除尘则立即发送 127 停机；
        ///   - 若配置开启 RestoreAutoFanOnExit（默认开启）则释放手动风扇锁回退 BIOS 自动；
        ///   - 卸载 WinLock 键盘钩子、清除 CO 看门狗挂起标志。
        /// </summary>
        public void RestoreSafeHardwareState()
        {
            try
            {
                if (_cleanCreek.IsActive) _cleanCreek.Stop();
            }
            catch { }

            try
            {
                if (!IsSimulationMode && _config != null && _config.RestoreAutoFanOnExit && _wmi.IsAvailable)
                {
                    _wmi.SetFanSpeed100Rpm(0, 0);
                    _wmi.SetMaxFanOrKeepalive(false);
                    AppLogger.Audit("SAFE_EXIT", "已安全释放手动控扇并交回 BIOS 自动温控");
                }
            }
            catch { }

            try { _coManager.OnCleanShutdown(); } catch { }
            try { _hooks.SetWinKeyLock(false); } catch { }
            try { _lighting.Dispose(); } catch { }
            try { _procOpt.Dispose(); } catch { }
            try { _localApi.Dispose(); } catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_loopTimer != null)
            {
                try { _loopTimer.Dispose(); } catch { }
                _loopTimer = null;
            }
            lock (_powerDebounceLock)
            {
                if (_powerDebounceTimer != null)
                {
                    try { _powerDebounceTimer.Dispose(); } catch { }
                    _powerDebounceTimer = null;
                }
            }
            RestoreSafeHardwareState();
            try { _hooks.Dispose(); } catch { }
            try { _pawnIo.Dispose(); } catch { }
            try { _nvml.Dispose(); } catch { }
            try { _wmi.Dispose(); } catch { }
        }
    }
}
