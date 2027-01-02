using System;
using System.Collections.Generic;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using AXION.Hardware;
using AXION.Models;

namespace AXION.Services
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
        private readonly IntelPowerLimitGuard _cpuLimit;
        private readonly NvmlGpuClient _nvml = new NvmlGpuClient();
        private readonly SystemTelemetryClient _sys = new SystemTelemetryClient();
        private volatile bool _boost;
        public bool IsBoostActive { get { return _boost; } }
        private ThermalWatchdog _guard;
        private volatile bool _suspended;
        private bool _liveReady;
        private bool _guardFailed;
        private int _failedFanCycles;
        private int _gpuLostCycles;
        // 固件拒绝目标档位并回退 L2 平衡后置位；置位期间禁止单独下发高功耗墙，直到档位写入成功。
        private bool _thermalFallbackLatched;
        private int _healthyCycles;
        public event Action<string> SessionAborted;
        public bool GuardHealthy { get { return !_guardFailed && _guard != null && _guard.Healthy; } }
        internal bool ThermalFallbackLatched { get { return _thermalFallbackLatched; } }
        public string GuardStatus
        {
            get
            {
                if (IsSimulationMode) return "模拟模式 · 未接管";
                if (_guardFailed || !GuardHealthy) return "保护暂停";
                if (_suspended) return "等待唤醒校验";
                if (Latest.CpuTempC <= 0 || !string.IsNullOrEmpty(_fanError)) return "读数或控制异常";
                return "守护中 · 每秒检测";
            }
        }

        private readonly FanReadback _readback = new FanReadback();
        private int _freshCpu, _freshGpu;
        private int _suspendedTicks;
        private int _resumeEpoch;
        private volatile bool _resuming;
        private volatile bool _sessionEnding;
        private readonly System.Diagnostics.Stopwatch _fanAge = new System.Diagnostics.Stopwatch();
        internal static bool FanSampleCurrent(long elapsedMs)
        {
            return elapsedMs>=0 && elapsedMs<=5000;
        }
        private bool _sensorHold;
        private int _fanRevision;
        public int FanRevision { get { return _fanRevision; } }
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
        private readonly AppConfig _storage;
        public bool Advanced { get; private set; }
        /// <summary>曾开启高级模式，但条款已修订，需重新同意；高级配置仍保留。</summary>
        internal bool ConsentNeedsReview { get { return !Advanced && _storage.AdvancedModeEnabled; } }

        /// <summary>条款修订后的提示只弹一次；设置页说明会一直保留到重新同意。</summary>
        internal bool TakeConsentNotice()
        {
            if (!ConsentNeedsReview || _storage.AcceptedWarningVersion == 0) return false;
            _storage.AcceptedWarningVersion = 0;
            SaveConfigQuiet();
            return true;
        }

        private static HardwareOpResult AdvancedOnly()
        {
            return HardwareOpResult.Fail("请先在设置中阅读警告并启用高级模式");
        }

        // The active session keeps its current permissions until the replacement starts.
        internal bool RestartForAccess(bool enabled, bool agreed, Action launch)
        {
            if (_isolated || enabled == Advanced || (enabled && !agreed)) return false;
            return TryRestart(delegate
            {
                bool old = _storage.AdvancedModeEnabled;
                int version = _storage.AcceptedWarningVersion;
                if (!Advanced) _storage.MergeStandard(_config);
                _storage.AdvancedModeEnabled = enabled;
                _storage.AcceptedWarningVersion = enabled ? AppConfig.ConsentRevision : 0;
                string error;
                try
                {
                    if (!ConfigStore.Save(_storage, out error, IsSimulationMode))
                        throw new InvalidOperationException("未能保存模式设置。" + error);
                    launch();
                }
                catch
                {
                    _storage.AdvancedModeEnabled = old;
                    _storage.AcceptedWarningVersion = version;
                    ConfigStore.Save(_storage, out error, IsSimulationMode);
                    throw;
                }
            });
        }
        private TelemetrySnapshot _latest = new TelemetrySnapshot();
        private List<DiskDriveInfo> _cachedDrives = new List<DiskDriveInfo>();
        private string _cachedResolution = "";
        private string _cachedPowerPlan = "balanced";
        private int _simGpuClockLimitMhz = 0;
        private Timer _loopTimer;
        private int _tickCounter;
        private volatile bool _disposed;
        private readonly object _commands = new object();
        private readonly bool _isolated;
        private readonly bool _boardVerified;
        private bool _simWinLock;
        public System.Windows.Threading.Dispatcher UiDispatcher { private get; set; }
        private bool _fanReleasedForRestart;
        public bool TryRestart(Action launch)
        {
            lock (_commands)
            {
                if (_cleanCreek.IsActive)
                {
                    RaiseNotice("请先停止除尘，再切换模式",AlertSeverity.Warning);
                    return false;
                }
                if (_disposed) return false;
                // Serialize the handoff with telemetry, automation and preset writes.
                if (!IsSimulationMode && ((_guard!=null && _guard.OwnsFan) || !_lastFamcAuto || _lastSentFanCpu100 > 0 ||
                    _lastSentFanGpu100 > 0 || !string.IsNullOrEmpty(_fanError)))
                {
                    var result = ReleaseFan();
                    _lastSentFanCpu100 = _lastSentFanGpu100 = -1;
                    if (!result.Success)
                    {
                        RaiseNotice("风扇控制未能交还 BIOS，已取消切换。" + result.UserMessage, AlertSeverity.Danger);
                        return false;
                    }
                    _lastFamcAuto = true;
                }
                launch(); // On cancellation the current coordinator is still usable.
                _fanReleasedForRestart = true;
                Dispose();
                return true;
            }
        }
        private string _fanError = "";
        private int _queued;
        private DateTime _lastIrCheck = DateTime.MinValue;
        private DateTime _lastSlowSample = DateTime.MinValue;
        private int _loopBusy;
        private int _lastHistorySecond = -1;
        public string ModeDescription
        {
            get
            {
                BoardProfile bp = BoardProfileRegistry.Active;
                string id = bp != null ? bp.BoardId : HardwareConstants.ExpectedBoardId;
                string statusSuffix = (bp != null && bp.IsExperimental) ? " · 实验性" : "";
                string detectedBoard = (_cachedEnv != null && !string.IsNullOrWhiteSpace(_cachedEnv.BoardProduct)) ? _cachedEnv.BoardProduct.Trim() : "未知";
                return _isolated || _forceSimByCli ? "模拟预览，硬件写入已禁用" :
                    !_boardVerified ? ("当前主板 " + detectedBoard + " 未在支持列表（" + BoardProfileRegistry.GetSupportedBoardsSummary() + "），已锁定模拟模式") :
                    !_isAdmin ? "标准权限，当前使用模拟配置" :
                    IsSimulationMode ? "模拟模式，配置独立保存" : (id + " · 实机模式" + statusSuffix);
            }
        }
        public static bool IsSupportedBoard(string value)
        {
            return BoardProfileRegistry.IsSupportedBoard(value);
        }
        public bool BoardVerified { get { return _boardVerified; } }
        public bool Isolated { get { return _isolated; } }
        public bool PawnIoDriverInstalled { get { return _pawnIo.IsDriverInstalled; } }
        public bool PawnIoSmuReady { get { return _pawnIo.SmuReady; } }
        public bool PawnIoMsrReady { get { return _pawnIo.MsrReady; } }
        public string PawnIoDiagnosticSummary { get { return IsSimulationMode ? "模拟模式 · 未加载真实 PawnIO 驱动" : _pawnIo.DiagnosticSummary; } }
        public string DetectedBoardProduct { get { return (_cachedEnv != null && !string.IsNullOrWhiteSpace(_cachedEnv.BoardProduct)) ? _cachedEnv.BoardProduct.Trim() : ""; } }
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
        private volatile EnvironmentConflictInfo _cachedEnv = new EnvironmentConflictInfo();
        private int _lowFreqRefreshBusy;
        private int _auxTickBusy;
        // 本次开机实际生效的模式。写入新模式只记入 _pendingGfxMode，重启前不得改变温控与功耗判断。
        private GraphicsMode _cachedGfxMode = GraphicsMode.Discrete;
        private GraphicsMode? _pendingGfxMode;
        private byte _cachedDState = 0;
        private byte _cachedGpst = 87;
        private bool _cachedCtgp = false;
        private bool _cachedPpab = false;
        private readonly PowerReadbackCache _powerReadback = new PowerReadbackCache();
        private readonly System.Diagnostics.Stopwatch _sessionClock = System.Diagnostics.Stopwatch.StartNew();
        private int _cachedIrTempC = 0;
        private bool _cachedMaxFan = false;
        private int _cachedFanCpuRpm = 0;
        private int _cachedFanGpuRpm = 0;
        private int _cachedFanThirdRpm = 0;
        private byte _lastAppliedHpcmByte = (byte)ThermalMode.Balanced_L2;
        private bool _lastFamcAuto = true;
        private bool _forceWmiRefresh = true;
        private int _irPl1ReductionW = 0;
        private int _lastSentFanCpu100 = -1;
        private int _lastSentFanGpu100 = -1;
        private int _fanKeepaliveTick = 0;
        private DateTime _lastModeWriteUtc = DateTime.MinValue;
        private bool _forceModeReassert = false;
        internal const double ModeLeaseRefreshSeconds = 90.0;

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
        public string LightingStatus { get { return _lighting.Status; } }
        public bool LightingWriteFault { get { return _lighting.WriteFault; } }
        public bool IsAdministrator { get { return _isAdmin; } }
        public bool IsSimulationMode { get { return _forceSimByCli || _isolated || !_boardVerified || !_isAdmin || (_config != null && _config.ForceSimulationMode); } }
        public CurveOptimizerManager CoManager { get { return _coManager; } }
        public CleanCreekController CleanCreek { get { return _cleanCreek; } }
        public OmenKeyAndHooks Hooks { get { return _hooks; } }
        public ProcessOptimizerService ProcessOptimizer { get { return _procOpt; } }
        public AutomationEngine Automation { get { return _automation; } }
        public LocalApiService LocalApi { get { return _localApi; } }
        public List<CcdInfo> CpuCcdTopology { get; private set; }

        public HardwareCoordinator(AppConfig config, bool forceSimulationCli, bool isolated = false, bool loadSimulationProfile = false)
        {
            _config = config ?? new AppConfig();
            _forceSimByCli = forceSimulationCli;
            _isAdmin = CheckIsAdministrator();
            _isolated = isolated;
            if (!isolated)
            {
                _cachedEnv = _sys.ReadEnvironmentConflicts();
                _boardVerified = IsSupportedBoard(_cachedEnv.BoardProduct);
                if (_boardVerified) BoardProfileRegistry.SelectBoard(_cachedEnv.BoardProduct);
            }
            if (IsSimulationMode && loadSimulationProfile)
            {
                _config = ConfigStore.Load(true);
                _config.ForceSimulationMode = true;
            }
            _config.WinLockEnabled = false;
            _config.RestoreAutoFanOnExit = true;
            _storage = _config;
            Advanced = _storage.HasAdvancedAccess();
            if (!Advanced) _config = _storage.StandardCopy();
            _simWinLock = _config.WinLockEnabled;
            _coManager = new CurveOptimizerManager(_pawnIo, IsSimulationMode);
            _cpuLimit = new IntelPowerLimitGuard(_pawnIo, IsSimulationMode ? null : ConfigStore.DataDir, IntelPowerLimitGuard.ReadBootId);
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
            AppLogger.Info("CORE", string.Format("正在初始化 AXION 协调器 | Admin={0} | 模拟模式={1}",
                _isAdmin, IsSimulationMode));

            if (!IsSimulationMode) _nvml.Initialize();
            _lastPowerOnline = _isolated || _sys.ReadBattery().PowerOnline;
            _lastAppliedHpcmByte = _config.GetActivePreset().ThermalModeByte;
            _forceWmiRefresh = true;

            if (!IsSimulationMode)
            {
                if (!_wmi.Initialize()) throw new InvalidOperationException("无法连接 HP BIOS WMI，未启用设备控制。");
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
                // First read is strictly observational. Do not start auto actions before preflight.
                PollCore(false);
                if (!ValidPreflight(Latest,_freshCpu,_freshGpu))
                {
                    Thread.Sleep(350);
                    _forceWmiRefresh=true;
                    PollCore(false);
                }
                if (!ValidPreflight(Latest,_freshCpu,_freshGpu))
                {
                    AppLogger.Warn("GUARD",string.Format("实机预检未通过 · CPU {0}°C GPU {1}°C · {2} · 风扇 {3}/{4} RPM",
                        Latest.CpuTempC,Latest.GpuTempC,Latest.CurrentGraphicsMode,_freshCpu,_freshGpu));
                    throw new InvalidOperationException("温度或双风扇读数无效，实机接管已取消。请检查传感器和 HP WMI。" +
                        (!Latest.GpuAvailable && Latest.CurrentGraphicsMode == GraphicsMode.Discrete
                            ? "\n当前为独显直连但读不到独显；若刚切换过显卡模式，请先重启电脑。" : ""));
                }
                _guard=ThermalWatchdog.Start(false);
                _wmi.SessionRevoked=delegate { return _guard.Tripped || (_disposed && _fanReleasedForRestart); };
                _liveReady=true;
                _guard.Pulse();
                BoardProfile activeBp = BoardProfileRegistry.Active;
                AppLogger.Audit("GUARD",string.Format("实机预检通过 · {0} ({1}) · 守护 PID {2} · CPU {3}°C GPU {4}°C IR {5}°C · 风扇 {6}/{7} RPM · WinLock={8} · Advanced={9}",
                    activeBp.BoardId,activeBp.Status,
                    _guard.WorkerId,Latest.CpuTempC,Latest.GpuTempC,Latest.IrTempC,_freshCpu,_freshGpu,_hooks.IsWinLocked,Advanced));
                // 开机 CO 安全检查（若上次异常中断会自动拦截）
                if (Advanced)
                {
                    HardwareOpResult coInit = _coManager.ApplyStartupIfAllowed(_config.CurveOptimizer, false);
                    if (!coInit.Success) RaiseNotice(coInit.UserMessage, AlertSeverity.Warning);
                }
            }
            else
            {
                SyncSimFromActivePreset();
                AppLogger.Info("CORE", "当前处于安全模拟模式：所有硬件写入将被虚拟化演练，不会改动物理寄存器");
            }

            if (_isolated)
            {
                PollTelemetryTick();
                return;
            }
            _hooks.OmenKeyPressed += OnHooksOmenKey;
            _hooks.PowerLineChanged += OnHooksPowerChanged;
            _hooks.SystemResumed += OnHooksResumed;
            _hooks.SystemSuspending += OnSuspending;
            _hooks.StartSystemMonitors(!IsSimulationMode);
            if (_config.HttpApiEnabled && !IsSimulationMode) _localApi.Start(_config.HttpApiPort);
            if (_config.Lighting != null && _config.Lighting.Enabled && _config.Lighting.UseDojoAnimation)
            {
                _lighting.Apply(_config.Lighting, IsSimulationMode, _cachedEnv.WdlLightingEnabled);
            }

            // The firmware state at session start is unknown. Require an explicit FAMC acknowledgement.
            if (_cachedGfxMode == GraphicsMode.UmaOnly)
                _lastAppliedHpcmByte = (byte)ThermalMode.Balanced_L2;
            if (_liveReady) _guard.Arm();
            PollCore(!IsSimulationMode);
            if (_liveReady)
            {
                if (!GuardHealthy || (!string.IsNullOrEmpty(_fanError) && _cachedGfxMode != GraphicsMode.UmaOnly))
                    throw new InvalidOperationException("温控初始化失败。" + _fanError);
                if (!string.IsNullOrEmpty(_fanError) && _cachedGfxMode == GraphicsMode.UmaOnly)
                {
                    AppLogger.Warn("GUARD", "纯核显模式 (UMAMode) 启动阶段 GM1A 受限，已回退 BIOS 自动控扇并继续启动", _fanError);
                    _fanError = "";
                    ReleaseFan();
                }
                SyncActivePresetPowerOnStartup();
                _guard.Pulse();
            }

            // 上次在电池下退出、这次插着电启动：恢复拔电前的档位，避免一直停在节能。
            if (!Advanced && _lastPowerOnline && !string.IsNullOrEmpty(_config.StandardPresetBeforeBattery))
                ApplyStandardPowerPreset(true);

            // 启动 1 秒后台守护定时器
            _loopTimer = new Timer(OnLoopTimer, null, 1000, 1000);
        }

        private void SyncActivePresetPowerOnStartup()
        {
            if (IsSimulationMode || !_liveReady || _cachedGfxMode == GraphicsMode.UmaOnly) return;
            PresetProfile p = _config.GetActivePreset();
            if (!ShouldRestorePowerAfterModeWrite(true, Advanced, p.Id)) return;
            try
            {
                ThermalMode tm = (ThermalMode)p.ThermalModeByte;
                bool famcAuto = ((FanControlMode)p.FanModeInt == FanControlMode.AutoBios) && !_fanEngine.Protected;
                ThermalMode wireTm = famcAuto ? tm : ResolveFanControlThermalMode(p);
                HardwareOpResult rMode = _wmi.SetThermalMode(wireTm, famcAuto);
                if (!rMode.Success || rMode.ThermalModeFellBack)
                {
                    // 档位未按预设生效（失败或已回退 L2）：不得按预设下发高功耗墙与 GPU 策略
                    _thermalFallbackLatched = rMode.ThermalModeFellBack;
                    if (rMode.ThermalModeFellBack && rMode.AppliedThermalModeByte != 0) _lastAppliedHpcmByte = rMode.AppliedThermalModeByte;
                    _lastFamcAuto = true;
                    _lastModeWriteUtc = DateTime.MinValue;
                    _lastSentFanCpu100 = -1;
                    _lastSentFanGpu100 = -1;
                    _forceWmiRefresh = true;
                    AppLogger.Warn("CORE", "启动同步：档位未按预设生效，已跳过功耗墙与 GPU 策略下发", rMode.UserMessage);
                    return;
                }
                _thermalFallbackLatched = false;
                if (rMode.Success)
                {
                    _lastAppliedHpcmByte = (byte)wireTm;
                    _lastFamcAuto = famcAuto;
                    _lastModeWriteUtc = famcAuto ? DateTime.MinValue : DateTime.UtcNow;
                }
                int settleMs = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.PostModeSwitchDelayMs : 300;
                Thread.Sleep(settleMs);
                _wmi.SetGpuPowerPolicy(Advanced ? p.GpuCtgp : true, p.GpuPpab, _cachedDState, _cachedGpst);
                bool applyTpp = !Advanced || tm == ThermalMode.Performance_L7 || tm == ThermalMode.Unleashed_L8;
                int pl1Min = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
                HardwareOpResult rPwr = _wmi.SetPowerLimits(Math.Max(pl1Min, p.CpuPl1W - _irPl1ReductionW), p.CpuPl2W, p.TppW, applyTpp);
                if (rPwr.Success)
                    AppLogger.Audit("CORE", string.Format("启动同步当前预设「{0}」功耗墙成功 (PL1={1}W / PL2={2}W / TPP={3}W)", p.Name, p.CpuPl1W, p.CpuPl2W, p.TppW));
                else
                    AppLogger.Warn("CORE", "启动同步预设功耗墙未完全生效", rPwr.UserMessage);
                _lastSentFanCpu100 = -1;
                _lastSentFanGpu100 = -1;
                _forceWmiRefresh = true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CORE", "启动同步预设功耗墙异常", ex.Message);
            }
        }

        // 独显直连时驱动更新/重置会让 NVML 短暂失联。仅当风扇已交还 BIOS、CPU 与风扇读数都有效时等待其恢复。
        internal const int GpuSensorGraceCycles = 120;
        internal static bool CanWaitForGpuSensor(TelemetrySnapshot s, int fanCpu, int fanGpu, bool firmwareOwnsFans, int lostCycles)
        {
            return firmwareOwnsFans && lostCycles <= GpuSensorGraceCycles && s != null && !s.GpuAvailable
                && ValidPreflight(s, fanCpu, fanGpu, false);
        }

        internal static bool ValidPreflight(TelemetrySnapshot s, int fanCpu, int fanGpu)
        {
            return ValidPreflight(s, fanCpu, fanGpu, true);
        }

        private static bool ValidPreflight(TelemetrySnapshot s, int fanCpu, int fanGpu, bool requireGpu)
        {
            if (s == null || s.IsSimulationMode || !s.IsAdministrator) return false;
            double age = (DateTime.Now-s.Timestamp).TotalSeconds;
            return age>=-1 && age<=5 && s.CpuTempC>0 && s.CpuTempC<130 &&
                (s.GpuAvailable ? (s.GpuTempC>0 && s.GpuTempC<130) : (!requireGpu || s.CurrentGraphicsMode!=GraphicsMode.Discrete)) &&
                fanCpu>=0 && fanGpu>=0 && fanCpu<12000 && fanGpu<12000;
        }

        /// <summary>
        /// 档位写入与回退拦截。返回 true 表示档位已按目标生效，调用方可继续下发 GM22/GM29；
        /// 返回 false 表示写入失败或固件已回退 L2，调用方必须立即停止，不得下发任何功耗/GPU 设置。
        /// bypassGuard 仅供内置自检在无守护进程的模拟会话中演练该分支。
        /// </summary>
        private bool TryCommitThermalMode(ThermalMode wireTm, bool famcAuto, string label, bool isPreset, bool bypassGuard, out HardwareOpResult failure)
        {
            failure = null;
            if (!bypassGuard && (!GuardHealthy || _suspended))
            {
                failure = HardwareOpResult.Fail("守护未就绪，暂不能切换模式");
                return false;
            }
            if (!famcAuto && _guard != null) _guard.Arm();

            HardwareOpResult r1 = _wmi.SetThermalMode(wireTm, famcAuto);
            if (!r1.Success)
            {
                failure = isPreset ? HardwareOpResult.Fail("未切换预设，模式写入失败。" + r1.UserMessage) : r1;
                return false;
            }
            if (r1.ThermalModeFellBack)
            {
                // 固件已回退 L2 平衡：不得记录目标档位，也不得让调用方继续下发该档位的功耗墙与 GPU 策略
                _thermalFallbackLatched = true;
                _lastAppliedHpcmByte = r1.AppliedThermalModeByte != 0 ? r1.AppliedThermalModeByte : (byte)ThermalMode.Balanced_L2;
                _lastFamcAuto = true;
                _lastModeWriteUtc = DateTime.MinValue;
                _forceWmiRefresh = true;
                string fbText;
                if (isPreset)
                {
                    _boost = false;
                    _fanRevision++;
                    PollCore(true);
                    RaiseOsd(label, "已回退 L2 平衡");
                    fbText = "固件拒绝「" + label + "」档位，已回退 L2 平衡并交还 BIOS 自动控扇，未下发该档位的功耗设置。";
                }
                else
                {
                    fbText = "固件拒绝该档位，已回退 L2 平衡并交还 BIOS 自动控扇，未联动下发功耗设置。";
                }
                RaiseNotice(fbText, AlertSeverity.Warning);
                failure = HardwareOpResult.Fail(fbText);
                return false;
            }

            _thermalFallbackLatched = false;
            _lastAppliedHpcmByte = (byte)wireTm;
            _lastFamcAuto = famcAuto;
            _lastModeWriteUtc = famcAuto ? DateTime.MinValue : DateTime.UtcNow;
            return true;
        }

        /// <summary>仅供内置自检：在 WMI 测试替身打开时演练档位写入与回退拦截分支。</summary>
        internal bool RehearseThermalModeWrite(ThermalMode wireTm, bool famcAuto, out HardwareOpResult failure)
        {
            lock (_commands)
            {
                failure = null;
                if (_disposed) { failure = HardwareOpResult.Fail("程序已退出"); return false; }
                return TryCommitThermalMode(wireTm, famcAuto, "自检演练", false, true, out failure);
            }
        }

        /// <summary>收到关机/注销通知时立即调用（不取锁），之后守护进程先退出不算故障。</summary>
        internal void NotifySessionEnding() { _sessionEnding=true; }
        private bool _endingReleased;

        private static class NativeShutdown
        {
            private const int SM_SHUTTINGDOWN=0x2000;
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern int GetSystemMetrics(int index);
            internal static bool InProgress { get { return GetSystemMetrics(SM_SHUTTINGDOWN)!=0; } }
        }

        private void AbortGuard(string reason)
        {
            if (_guardFailed || _disposed) return;
            _guardFailed=true; _boost=false;
            AppLogger.Error("GUARD",reason);
            try { _cpuLimit.Release(); } catch (Exception ex) { AppLogger.Warn("GUARD","恢复 CPU 功耗墙出现异常",ex.Message); }
            _lighting.StopAnimation();
            if (_guard!=null && _guard.Healthy) _guard.Rescue();
            else if (_guard!=null && !_guard.Tripped) RestoreSafeHardwareState();
            Action<string> handler=SessionAborted;
            if (handler!=null) handler(reason);
        }

        private void OnLoopTimer(object state)
        {
            if (_disposed || Interlocked.Exchange(ref _loopBusy,1) != 0) return;
            bool runAuxTick = false;
            bool runLowFreqRefresh = false;
            TelemetrySnapshot auxSnap = null;
            try
            {
                lock (_commands)
                {
                    if (_disposed || _guardFailed) return;
                    if (_liveReady && !GuardHealthy)
                    {
                        // 关机/注销时 Windows 可能先结束守护进程：属正常收尾，不报错、不弹窗。
                        if (_sessionEnding || NativeShutdown.InProgress)
                        {
                            if (!_endingReleased)
                            {
                                _endingReleased=true;
                                AppLogger.Info("GUARD","系统正在关机或注销，守护进程已先退出，正在把风扇交还 BIOS");
                                if (!ReleaseFan().Success) AppLogger.Warn("GUARD","关机时未能确认风扇已交还 BIOS");
                            }
                            return;
                        }
                        AbortGuard("守护进程离线或温控心跳超时，已停止软件控制。"); return;
                    }
                    if (_suspended)
                    {
                        if (++_suspendedTicks>=(_resuming ? ResumeTickLimit : 10)) AbortGuard("未收到有效唤醒通知，已暂停软件控制。");
                        else if (_guard!=null) _guard.Pulse();
                        return;
                    }
                    PollCore(true);
                    if (_guard!=null)
                    {
                        int fanCpu = _freshCpu<0 ? Latest.FanCpuRpm : _freshCpu;
                        int fanGpu = _freshGpu<0 ? Latest.FanGpuRpm : _freshGpu;
                        bool fansReadable = _fanAge.IsRunning && FanSampleCurrent(_fanAge.ElapsedMilliseconds) && string.IsNullOrEmpty(_fanError);
                        if (!fansReadable || !ValidPreflight(Latest, fanCpu, fanGpu))
                        {
                            _healthyCycles=0;
                            if (fansReadable && CanWaitForGpuSensor(Latest, fanCpu, fanGpu, _lastFamcAuto && !_guard.OwnsFan, _gpuLostCycles + 1))
                            {
                                _failedFanCycles=0;
                                if (++_gpuLostCycles==1)
                                {
                                    AppLogger.Warn("GUARD","独显直连下读不到独显温度，风扇已交还 BIOS，等待驱动恢复");
                                    RaiseNotice("暂时读不到独显温度，风扇已交还 BIOS，正在等待驱动恢复",AlertSeverity.Warning);
                                }
                            }
                            else if (++_failedFanCycles>=3)
                            {
                                AbortGuard(_gpuLostCycles>=GpuSensorGraceCycles
                                    ? "独显温度超过两分钟不可用，已由 BIOS 接管。若刚更新显卡驱动，请重新启动 AXION。"
                                    : "连续三个周期温度或风扇控制异常，已请求 BIOS 接管。");
                                return;
                            }
                        }
                        else
                        {
                            _failedFanCycles=0;
                            _gpuLostCycles=0;
                            if (++_healthyCycles==5)
                                AppLogger.Audit("GUARD",string.Format("温控循环已验证 · CPU {0}°C GPU {1}°C · 双扇 {2}/{3} RPM · BIOS自动={4} · WinLock={5}",
                                    Latest.CpuTempC,Latest.GpuTempC,Latest.FanCpuRpm,Latest.FanGpuRpm,_lastFamcAuto,Latest.WinKeyLocked));
                        }
                        _guard.Pulse();
                    }
                    if (!_isolated && (_tickCounter % 15 == 1 || _cachedDrives.Count == 0))
                        runLowFreqRefresh = true;
                    if (_tickCounter % 3 == 0)
                    {
                        runAuxTick = true;
                        auxSnap = Latest;
                    }
                }

                // 将低频磁盘/环境/电源计划查询与自动化进程扫描移出 _commands 锁，防止慢 IO 阻塞 1s 温控心跳
                if (runLowFreqRefresh && Interlocked.CompareExchange(ref _lowFreqRefreshBusy, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            if (_disposed) return;
                            EnvironmentConflictInfo env = _sys.ReadEnvironmentConflicts();
                            List<DiskDriveInfo> drives = SystemTelemetryClient.ReadFixedDrives();
                            string resText = SystemTelemetryClient.GetCurrentResolutionText();
                            string planKey = SystemTelemetryClient.GetActiveWindowsPowerPlanKey();
                            lock (_stateLock)
                            {
                                _cachedEnv = env;
                                _cachedDrives = drives;
                                _cachedResolution = resText;
                                _cachedPowerPlan = planKey;
                            }
                        }
                        catch { }
                        finally { Interlocked.Exchange(ref _lowFreqRefreshBusy, 0); }
                    });
                }

                if (runAuxTick && auxSnap != null && Interlocked.CompareExchange(ref _auxTickBusy, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            if (_disposed || _guardFailed) return;
                            if (Advanced)
                            {
                                _automation.Tick(this, auxSnap);
                                _procOpt.Tick(_config, auxSnap.PowerOnline, IsSimulationMode);
                            }
                            if (_config.Lighting != null && _config.Lighting.TempSyncMode)
                            {
                                int hot = Math.Max(auxSnap.CpuTempC, auxSnap.GpuAvailable ? auxSnap.GpuTempC : 0);
                                _lighting.ApplyTemperatureReactive(_config.Lighting, hot, IsSimulationMode);
                            }
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn("LOOP", "后台辅助周期异常", ex.Message);
                        }
                        finally { Interlocked.Exchange(ref _auxTickBusy, 0); }
                    });
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("LOOP", "1s 守护周期异常", ex.Message);
            }
            finally { Interlocked.Exchange(ref _loopBusy,0); }
        }

        public void PollTelemetryTick()
        {
            lock (_commands) { if (!_disposed) PollCore(false); }
        }

        private void PollCore(bool control)
        {
            _tickCounter++;
            bool sim = IsSimulationMode;
            TelemetrySnapshot snap = new TelemetrySnapshot();
            snap.Timestamp = DateTime.Now;
            snap.IsSimulationMode = sim;
            snap.IsAdministrator = _isAdmin;
            if (_isolated)
            {
                snap.CpuUsagePct = 38+13*Math.Sin(_tickCounter*.39);
                snap.RamTotalGb = 32; snap.RamUsedGb = 13.6; snap.RamUsagePct = 43;
                snap.DiskDrives.Add(new DiskDriveInfo {Name="C:",UsedGb=608,TotalGb=953,UsagePct=64});
                snap.PowerOnline = true; snap.BatteryPercent = 80;
                snap.BatteryFullCapMwh=70881; snap.BatteryDesignCapMwh=83028;
                snap.CurrentRefreshRateHz = 165; snap.CurrentResolution = "2560 x 1600";
                snap.GpuClockLimitMhz = _simGpuClockLimitMhz;
                snap.WinKeyLocked = _simWinLock;
            }
            else
            {
                snap.CpuUsagePct = _sys.ReadCpuUsagePct();
                double rUsed, rTotal; int rPct;
                _sys.ReadMemoryStatus(out rUsed, out rTotal, out rPct);
                snap.RamUsedGb = rUsed;
                snap.RamTotalGb = rTotal;
                snap.RamUsagePct = rPct;
                snap.CurrentRefreshRateHz = SystemTelemetryClient.GetCurrentRefreshRateHz();
                snap.WinKeyLocked = sim ? _simWinLock : _hooks.IsWinLocked;

                // 启动首帧同步填充一次磁盘/分辨率/电源计划，之后由 OnLoopTimer 在锁外异步低频刷新；
                // HP_BIOSSetting (213项全表 WMI 耗时 >1.3s) 仅在启动和修改电池养护时读取，绝不进入 1s 温控循环。
                if (_cachedDrives.Count == 0 && !control)
                {
                    _cachedDrives = SystemTelemetryClient.ReadFixedDrives();
                    _cachedResolution = SystemTelemetryClient.GetCurrentResolutionText();
                    _cachedPowerPlan = SystemTelemetryClient.GetActiveWindowsPowerPlanKey();
                }
                EnvironmentConflictInfo envSnap;
                List<DiskDriveInfo> drivesSnap;
                string resSnap;
                string planSnap;
                lock (_stateLock)
                {
                    envSnap = _cachedEnv;
                    drivesSnap = _cachedDrives;
                    resSnap = _cachedResolution;
                    planSnap = _cachedPowerPlan;
                }
                snap.DiskDrives = drivesSnap;
                snap.CurrentResolution = resSnap;
                snap.ActivePowerPlanKey = planSnap;
                snap.GpuClockLimitMhz = sim ? _simGpuClockLimitMhz : _config.GetActivePreset().GpuClockLimitMhz;
                snap.ActiveGameProcess = _automation.ActiveGameProcess;
                snap.EcoQoSThrottledCount = _procOpt.ThrottledCount;
                snap.CoreKeepAppliedCount = _procOpt.CoreKeepAppliedCount;
                snap.HttpApiRunning = _localApi.IsRunning;
                snap.OghBackgroundRunning = envSnap.OghBackgroundRunning;
                snap.HpoCapRunning = envSnap.HpoCapRunning;
                snap.WdlLightingEnabled = envSnap.WdlLightingEnabled;

                // 真实电池与 NVML（即使在模拟模式也可读取只读电池状态；模拟模式用于仿真散热功耗动态）
                BatteryTelemetry bt = _sys.ReadBattery();
                snap.BatteryPercent = bt.Percent;
                snap.PowerOnline = bt.PowerOnline;
                snap.BatteryCharging = bt.Charging;
                snap.BatteryChargeRateMw = bt.ChargeRateMw;
                snap.BatteryFullCapMwh = bt.FullCapMwh;
                snap.BatteryDesignCapMwh = bt.DesignCapMwh;

            }
            snap.CleanCreekActive = _cleanCreek.IsActive;
            snap.CleanCreekRemainingSec = _cleanCreek.RemainingSeconds;
            snap.CoEnabled = _coManager.IsActive;
            snap.ActiveAllCoreCo = _coManager.ActiveAllCoreOffset;
            snap.CoCrashGuardTripped = _coManager.CrashGuardTripped;
            snap.ThermalOverrideActive = _fanEngine.Protected;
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

            if (control) RunThermalAndFanControlTick(snap);
            snap.IrReductionW = _irPl1ReductionW;
            snap.LastErrorSummary = !string.IsNullOrEmpty(_fanError) ? _fanError :
                _sensorHold ? "测温暂不可用，暂由 BIOS 控扇" :
                _readback.Mismatch ? "风扇实测转速偏离目标，检查是否有其他控扇程序" : "";
            if (!snap.CleanCreekActive && _lastSentFanCpu100 >= 0)
            {
                snap.TargetFanCpu100Rpm = _lastSentFanCpu100;
                snap.TargetFanGpu100Rpm = _lastSentFanGpu100;
                snap.FamcAutoBit = _lastFamcAuto;
            }
            snap.CleanCreekActive = _cleanCreek.IsActive;
            snap.CleanCreekRemainingSec = _cleanCreek.RemainingSeconds;
            int sampleSecond = (int)(DateTime.UtcNow.Ticks/TimeSpan.TicksPerSecond);
            if (_isolated || sampleSecond != _lastHistorySecond)
            {
                _history.Push(snap);
                _lastHistorySecond = sampleSecond;
            }
            lock (_stateLock) _latest = snap;

            Action<TelemetrySnapshot> handler = TelemetryUpdated;
            if (handler != null) { try { handler(snap); } catch { } }
        }

        private void PopulateLiveHardwareTelemetry(TelemetrySnapshot snap)
        {
            // 1. NVML NVIDIA 独显（动态识别型号与 TGP 上下限）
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
            else
            {
                snap.GpuAvailable = false;
                snap.GpuName = "未检测到可用独显";
            }

            // 2. WMI hpqBIntM（按变更频率分级节流：风扇 2s、IR/功耗/GPU 策略 3s，写入操作后立即强制刷新，削减 >65% ACPI/EC 流量）
            bool pollFans = _forceWmiRefresh || (_tickCounter % 2 == 1) || !_fanAge.IsRunning || _fanAge.ElapsedMilliseconds>=2000;
            bool pollSlowWmi = _forceWmiRefresh || _cleanCreek.IsActive || (_tickCounter % 3 == 1) || (DateTime.UtcNow-_lastSlowSample).TotalSeconds >= 3;
            _forceWmiRefresh = false;

            _freshCpu = _freshGpu = -1;
            if (pollFans)
            {
                int rpm0, rpm1;
                if (_wmi.TryGetFanRpm(0, out rpm0)) _cachedFanCpuRpm = _freshCpu = rpm0;
                if (_wmi.TryGetFanRpm(1, out rpm1)) _cachedFanGpuRpm = _freshGpu = rpm1;
                if (_freshCpu>=0 && _freshGpu>=0 && _freshCpu<12000 && _freshGpu<12000) _fanAge.Restart();
                // 第三风扇只供显示，读不到不影响主风扇的健康判断
                int rpm2;
                if (BoardProfileRegistry.Active.HasThirdFan)
                    _cachedFanThirdRpm = _wmi.TryGetFanRpm(2, out rpm2) && rpm2 < 12000 ? rpm2 : -1;
            }
            snap.FanCpuRpm = _cachedFanCpuRpm;
            snap.FanGpuRpm = _cachedFanGpuRpm;
            snap.FanThirdRpm = _cachedFanThirdRpm;

            if (pollSlowWmi)
            {
                int ir;
                _lastSlowSample = DateTime.UtcNow;
                _cachedIrTempC = _wmi.TryGetIrTemp(out ir) && ir < 255 ? ir : 0;
                bool mf;
                if (_wmi.TryGetMaxFan(out mf)) _cachedMaxFan = mf;
                if (_tickCounter % 30 == 1)
                {
                    int fc; bool ocp, otp;
                    _wmi.TryGetFanCountAndProtection(out fc, out ocp, out otp);
                }

                HpWmiGpuPowerReadback gpr;
                if (_wmi.TryGetGpuPowerState(out gpr))
                {
                    _cachedCtgp = gpr.Ctgp;
                    _cachedPpab = gpr.Ppab;
                    _cachedDState = gpr.DState;
                    _cachedGpst = gpr.Gpst;
                }
            }
            if (pollSlowWmi || _powerReadback.NeedsRetry)
            {
                HpWmiPowerReadback pr;
                bool readOk = _wmi.TryGetPowerLimits(out pr);
                _powerReadback.Store(readOk, pr, _sessionClock.ElapsedMilliseconds);
            }
            snap.IrTempC = _cachedIrTempC;
            snap.MaxFanActive = _cachedMaxFan;
            HpWmiPowerReadback power = _powerReadback.Get(_sessionClock.ElapsedMilliseconds);
            if (power != null)
            {
                snap.ThermalZoneTempC = power.RtmpC;
                snap.ActivePl1W = power.OsplPl1W;
                snap.ActivePl2W = power.OsptPl2W;
                snap.ActiveAtppW = power.AtppW;
            }
            snap.CtgpEnabled = _cachedCtgp;
            snap.PpabEnabled = _cachedPpab;
            snap.CurrentGraphicsMode = _cachedGfxMode;
            snap.PendingGraphicsMode = _pendingGfxMode;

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

            // 4. PawnIO MSR (RAPL + APERF/MPERF + CPPC) + Windows 原生无驱回退 (Energy Meter + % Processor Performance)
            CpuMsrSample msr;
            if (_pawnIo.TrySampleCpuMsr(out msr))
            {
                snap.CpuPackageWatts = msr.PackageWatts;
                snap.CpuEstFreqMhz = msr.EstFreqMhz;
                snap.CppcMaxPerf = msr.CppcMaxPerf;
                snap.CppcMinPerf = msr.CppcMinPerf;
                snap.CppcEpp = msr.CppcEpp;
            }
            if (snap.CpuPackageWatts <= 0.1 || snap.CpuEstFreqMhz <= 0)
            {
                int fbFreq;
                double fbWatts;
                _sys.ReadCpuFreqAndPowerFallback(out fbFreq, out fbWatts);
                if (snap.CpuEstFreqMhz <= 0 && fbFreq > 0) snap.CpuEstFreqMhz = fbFreq;
                if (snap.CpuPackageWatts <= 0.1 && fbWatts > 0.1) snap.CpuPackageWatts = fbWatts;
            }
            SyncCpuLimit(snap.CpuPackageWatts);
            snap.CpuLimitStatus = _cpuLimit.Describe();

            snap.SmuVersion = _pawnIo.SmuVersionStr;
            snap.BatteryHealthManagerValue = _cachedBiosSnap.BatteryHealthManager;
            snap.AdaptiveBatteryStatus = _cachedBiosSnap.AdaptiveBatteryStatus;
        }

        private void PopulateSimulatedTelemetry(TelemetrySnapshot snap)
        {
            _simPhase += 0.35;
            double wave = .72*Math.Sin(_simPhase)+.19*Math.Cos(_simPhase*2.68)+.09*Math.Sin(_simPhase*5.73);
            double wave2 = .7*Math.Cos(_simPhase*.7)+.2*Math.Sin(_simPhase*1.85)+.1*Math.Cos(_simPhase*4.4);

            BoardProfile bp = BoardProfileRegistry.Active;
            int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
            int baseTgp = bp != null ? bp.GpuDefaultTgpW : HardwareConstants.GpuBaseTgpW;
            int maxTgp = bp != null ? bp.GpuMaxTgpW : HardwareConstants.GpuMaxTgpW;
            int boostDelta = Math.Max(0, maxTgp - baseTgp);

            snap.GpuAvailable = (_simGfxMode != GraphicsMode.UmaOnly);
            snap.GpuName = snap.GpuAvailable
                ? (bp != null ? bp.GpuModelHint : HardwareConstants.GpuModelHint)
                : "未检测到可用独显";
            snap.RawHpcmByte = _simHpcm;
            snap.ActivePl1W = Math.Max(pl1Min, _simPl1 - _irPl1ReductionW);
            snap.ActivePl2W = _simPl2;
            snap.ActiveAtppW = (_simHpcm == (byte)ThermalMode.Balanced_L2) ? 40 : _simTpp;
            snap.CppcMinPerf = _simCppcMin;
            snap.CppcMaxPerf = _simCppcMax;
            snap.CppcEpp = _simCppcEpp;

            double loadFactor = 0.25 + 0.55 * (snap.CpuUsagePct / 100.0) + 0.08 * (wave + 1.0);
            snap.CpuPackageWatts = Math.Round(Math.Min(snap.ActivePl1W, 18.0 + snap.ActivePl1W * loadFactor * 0.72), 1);
            int maxSimFreq = (bp != null && bp.IsIntel) ? 5400 : HardwareConstants.EstimateCppcFreqMhz(_simCppcMax);
            snap.CpuEstFreqMhz = Math.Min(maxSimFreq, (int)Math.Round(2100 + 2200 * loadFactor));
            snap.CpuTempC = (int)Math.Round(Math.Max(42, Math.Min(92, 46 + snap.CpuPackageWatts * 0.42 + wave * 2.5 - _simFanCpu100 * 0.18)));
            snap.ThermalZoneTempC = Math.Max(38, snap.CpuTempC - 2);

            bool gpuBoostAllowed = (_simHpcm == (byte)ThermalMode.Performance_L7 || _simHpcm == (byte)ThermalMode.Unleashed_L8);
            int enforcedTgp = baseTgp;
            if (gpuBoostAllowed)
            {
                if (_simCtgp) enforcedTgp += (int)Math.Round(boostDelta * 0.6);
                if (_simPpab) enforcedTgp = maxTgp;
            }
            snap.GpuDefaultLimitW = baseTgp;
            snap.GpuMaxLimitW = maxTgp;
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
                snap.FanThirdRpm = bp != null ? bp.ResolveThirdFan100Rpm(_simFanCpu100, _simFanGpu100) * 100 : 0;
            }
            snap.EbhmBatteryHealthBit = _simBhmOn;
            snap.BatteryHealthManagerValue = _simBhmOn ? HpBiosSettingsClient.ValueBhmOn : HpBiosSettingsClient.ValueBhmOff;
            snap.AdaptiveBatteryStatus = "Activated";
            snap.CurrentGraphicsMode = _simGfxMode;
            snap.SmuVersion = (bp != null && bp.IsIntel) ? "Intel MSR (Sim)" : "4.98.27.0 (Sim)";
        }

        private void RunThermalAndFanControlTick(TelemetrySnapshot snap)
        {

            // 1. 检查 CleanCreek 除尘倒计时与温度/拔电保护
            if (_cleanCreek.IsActive)
            {
                _cleanCreek.TickCheck(snap, RaiseNotice);
                if (_cleanCreek.IsActive)
                {
                    if (_cleanCreek.StopFailures >= 3)
                    {
                        // 停止命令连续失败：温控回路不能继续停摆，交由守护进程救援并中止会话
                        AbortGuard("除尘停止连续失败，已请求固件恢复自动控扇。");
                    }
                    return;
                }
                if (_guard!=null) _guard.EndCleaning();
                _lastSentFanCpu100 = _lastSentFanGpu100 = -1;
            }

            PresetProfile active = _config.GetActivePreset();
            FanControlMode fanMode = _boost ? FanControlMode.ManualFixed : (FanControlMode)active.FanModeInt;

            // 2. 评估风扇策略（含 95°C CPU / 87°C GPU 超温熔断守护）
            bool gpuRequired = snap.GpuAvailable || snap.CurrentGraphicsMode==GraphicsMode.Discrete;
            if (!IsSimulationMode && (!_fanAge.IsRunning || !FanSampleCurrent(_fanAge.ElapsedMilliseconds)))
                fanMode=FanControlMode.AutoBios;
            int boostTarget100 = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.FanBoostTarget100Rpm : 50;
            FanEvaluationResult eval = _fanEngine.Evaluate(
                fanMode,
                snap.CpuTempC,
                snap.GpuTempC,
                snap.IrTempC,
                gpuRequired,
                _config,
                _boost ? boostTarget100 : active.ManualFanCpu100Rpm,
                _boost ? boostTarget100 : active.ManualFanGpu100Rpm);
            _sensorHold = eval.ShouldUseBiosAuto && fanMode != FanControlMode.AutoBios &&
                (snap.CpuTempC <= 0 || (gpuRequired && snap.GpuTempC <= 0));

            snap.ThermalOverrideActive = eval.ThermalOverrideActive;

            // 3. 写入风扇目标（保活策略：每 25s 刷新一次 GM27(0) + GM2E，或目标转速变化时立即写入）
            _fanKeepaliveTick++;
            bool changed = (eval.TargetCpu100Rpm != _lastSentFanCpu100) || (eval.TargetGpu100Rpm != _lastSentFanGpu100);
            bool needKeepalive = (!eval.ShouldUseBiosAuto && _fanKeepaliveTick >= 25);

            DateTime now = DateTime.UtcNow;
            bool modeLeaseExpiring = ShouldRefreshModeLease(eval.ShouldUseBiosAuto, _lastFamcAuto, _lastModeWriteUtc, now);
            bool readjust = !IsSimulationMode && !changed && !eval.ShouldUseBiosAuto &&
                _readback.ShouldReassert(now, eval.TargetCpu100Rpm, eval.TargetGpu100Rpm, _freshCpu, _freshGpu);
            if (changed || readjust || needKeepalive || modeLeaseExpiring || _forceModeReassert || !string.IsNullOrEmpty(_fanError) || _lastFamcAuto != eval.ShouldUseBiosAuto)
            {
                bool forceMode = _forceModeReassert || modeLeaseExpiring;
                HardwareOpResult result = SendFanTargets(eval, active, readjust, forceMode, modeLeaseExpiring);
                if (result.Success)
                {
                    if (changed || _forceModeReassert || eval.ShouldUseBiosAuto) _readback.Reset(now);
                    _fanKeepaliveTick = 0;
                    _forceModeReassert = false;
                    _lastSentFanCpu100 = eval.TargetCpu100Rpm;
                    _lastSentFanGpu100 = eval.TargetGpu100Rpm;
                    _lastFamcAuto = eval.ShouldUseBiosAuto;
                    _fanError = "";
                }
                else
                {
                    if (_fanError != result.UserMessage) RaiseNotice(result.UserMessage,AlertSeverity.Danger);
                    _fanError = result.UserMessage;
                }
            }
            if (eval.ThermalOverrideActive && _tickCounter % 10 == 0 && _fanError.Length == 0)
                RaiseNotice("高温保护中，已请求提高风扇转速",AlertSeverity.Danger);

            bool irCheckDue = (DateTime.UtcNow - _lastIrCheck).TotalSeconds >= 30
                || (!_config.IrPl1ProtectionEnabled && _irPl1ReductionW > 0);
            if (irCheckDue && MayAdjustIrLimit(Advanced, active.Id, _thermalFallbackLatched))
            {
                _lastIrCheck = DateTime.UtcNow;
                int prev = _irPl1ReductionW;
                int next = NextReduction(prev, snap.IrTempC, _config);
                if (next != prev && ApplyTemporaryLimit(active, next).Success)
                {
                    _irPl1ReductionW = next;
                    int pl1Min = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
                    int targetPl1 = Math.Max(pl1Min, active.CpuPl1W - next);
                    if (next > prev)
                    {
                        AppLogger.Audit("IR_LIMIT", string.Format("机身 IR {0}°C ≥ {1}°C，临时降功耗 -{2}W (PL1 目标 {3}W)",
                            snap.IrTempC, _config.IrThrottleThresholdC, next, targetPl1));
                        RaiseNotice(string.Format("机身 IR 偏热 ({0}°C)，已临时下调 PL1 至 {1}W (-{2}W)",
                            snap.IrTempC, targetPl1, next), AlertSeverity.Warning);
                    }
                    else if (next == 0)
                    {
                        AppLogger.Audit("IR_LIMIT", string.Format("已解除 IR 临时降功耗，恢复 PL1 目标 {0}W (IR {1}°C)",
                            targetPl1, snap.IrTempC));
                        RaiseNotice(string.Format("已解除机身温度限额，PL1 恢复至 {0}W", targetPl1), AlertSeverity.Info);
                    }
                    else
                    {
                        AppLogger.Audit("IR_LIMIT", string.Format("机身 IR 回落至 {0}°C，临时降功耗减轻至 -{1}W (PL1 目标 {2}W)",
                            snap.IrTempC, next, targetPl1));
                    }
                }
            }
        }

        // 固件已回退 L2 平衡时，预设里的功耗墙高于实际档位；此时“降功耗”反而会写高，必须跳过。
        internal static bool MayAdjustIrLimit(bool advanced, string presetId, bool fallbackLatched)
        {
            return !fallbackLatched && (advanced || string.Equals(presetId, "unleashed", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// CPU 侧应执行的功耗墙；0 = 不限制。滑块在机型上限时表示“交给固件”，不额外压低。
        /// 普通模式的非大师档由固件管理，与 GM29 的下发条件保持一致。
        /// </summary>
        internal static void ResolveCpuLimitTarget(bool controlled, BoardProfile bp, int pl1W, int pl2W, int reductionW, out int target1, out int target2)
        {
            target1 = target2 = 0;
            if (!controlled || bp == null || !bp.IsIntel) return;
            int pl1 = Math.Max(bp.Pl1MinW, Math.Min(bp.Pl1MaxW, pl1W) - Math.Max(0, reductionW));
            int pl2 = Math.Max(pl1, Math.Min(bp.Pl2MaxW, pl2W));
            if (pl1 < bp.Pl1MaxW) target1 = pl1;
            if (pl2 < bp.Pl2MaxW) target2 = pl2;
        }

        // GM29 的“成功”不代表 CPU 已执行（固件无条件返回成功），Intel 机型每秒核对一次 CPU 自身的功耗墙。
        private void SyncCpuLimit(double packageWatts)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            if (IsSimulationMode || _disposed || !_liveReady || _suspended || _guardFailed || bp == null || !bp.IsIntel) return;
            PresetProfile p = _config.GetActivePreset();
            int target1, target2;
            ResolveCpuLimitTarget(MayAdjustIrLimit(Advanced, p.Id, _thermalFallbackLatched), bp,
                p.CpuPl1W, p.CpuPl2W, _irPl1ReductionW, out target1, out target2);
            string warning = _cpuLimit.Reconcile(target1, target2, packageWatts);
            if (warning != null) RaiseNotice(warning, AlertSeverity.Warning);
        }

        private string CpuLimitSuffix()
        {
            string text = _cpuLimit.Describe();
            return string.IsNullOrEmpty(text) ? "" : " · " + text;
        }

        internal static int NextReduction(int current, int ir, AppConfig cfg)
        {
            if (!cfg.IrPl1ProtectionEnabled) return 0;
            if (ir <= 0) return current;
            if (ir >= cfg.IrThrottleThresholdC) return Math.Min(25,current+5);
            if (ir <= cfg.IrThrottleThresholdC - 4) return Math.Max(0,current-5);
            return current;
        }

        private HardwareOpResult ApplyTemporaryLimit(PresetProfile p,int reduction)
        {
            int pl1Min = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
            int target = Math.Max(pl1Min,p.CpuPl1W-reduction);
            if (IsSimulationMode) return HardwareOpResult.Ok("模拟临时功耗限制",true);
            _forceWmiRefresh=true;
            return _wmi.SetPowerLimits(target,p.CpuPl2W,p.TppW,p.ThermalModeByte != (byte)ThermalMode.Balanced_L2);
        }

        internal static bool ShouldRefreshModeLease(bool shouldUseBiosAuto, bool lastFamcAuto, DateTime lastModeWriteUtc, DateTime nowUtc)
        {
            if (shouldUseBiosAuto || lastFamcAuto) return false;
            if (BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UseTwoByteThermalMode) return false;
            return lastModeWriteUtc == DateTime.MinValue || (nowUtc - lastModeWriteUtc).TotalSeconds >= ModeLeaseRefreshSeconds;
        }

        internal static bool ShouldWriteModeForFan(bool lastFamcAuto, bool readjust, int retryCount, bool forceModeRefresh = false)
        {
            // 2-byte GM1A boards (e.g., 8D41) control fans directly via GM27/GM2E without spamming GM1A.
            if (BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UseTwoByteThermalMode)
                return false;
            // Leave BIOS auto mode via GM1A, renew before the 8F06 EC's ~120s failsafe expires,
            // force on immediate boost entry, or re-assert on the final readback retry.
            return lastFamcAuto || forceModeRefresh || (readjust && retryCount >= 2);
        }

        internal static bool ShouldRestorePowerAfterModeWrite(bool modeWritten, bool advanced, string presetId)
        {
            if (!modeWritten) return false;
            return advanced || string.Equals(presetId, "unleashed", StringComparison.OrdinalIgnoreCase);
        }

        internal static ThermalMode ResolveFanControlThermalMode(PresetProfile profile)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            if (bp != null && bp.RequiresUnleashedModeForManualFan)
                return ThermalMode.Unleashed_L8;
            return profile != null ? (ThermalMode)profile.ThermalModeByte : ThermalMode.Balanced_L2;
        }

        private HardwareOpResult SendFanTargets(FanEvaluationResult eval, PresetProfile profile, bool readjust, bool forceModeRefresh, bool isLeaseRenewal)
        {
            if (IsSimulationMode)
            {
                _simFanCpu100=eval.TargetCpu100Rpm; _simFanGpu100=eval.TargetGpu100Rpm;
                if (ShouldWriteModeForFan(_lastFamcAuto, readjust, _readback.Retries, forceModeRefresh))
                    _lastModeWriteUtc = DateTime.UtcNow;
                return HardwareOpResult.Ok("模拟风扇策略",true);
            }
            // 温度读数失效时交还 BIOS，不在此刻补写高功耗墙；读数恢复后重新接管会一并补写。
            if (eval.ShouldUseBiosAuto) return ReleaseFanAndRestorePower(profile, !_sensorHold);
            if (!GuardHealthy || _suspended) return HardwareOpResult.Fail("守护未就绪，已拒绝软件定速");
            _guard.Arm();

            BoardProfile bp = BoardProfileRegistry.Active;
            bool twoByteBoard = bp != null && bp.UseTwoByteThermalMode;
            if (twoByteBoard)
            {
                // 8D41 (2字节 GM1A) 实机验证路径：
                // 强冷直走原生 GM27(1) 瞬间拉满 5800-6000 RPM；手动/曲线走 GM10 保活 + GM27(0) + GM2E，绝不重复刷 GM1A！
                int fc; bool ocp, otp;
                _wmi.TryGetFanCountAndProtection(out fc, out ocp, out otp);
                if (bp.UseNativeMaxFanForBoost && (_boost || eval.ThermalOverrideActive))
                {
                    HardwareOpResult maxRes = _wmi.SetMaxFanOrKeepalive(true);
                    if (maxRes.Success) _lastFamcAuto = false;
                    return maxRes;
                }
                HardwareOpResult keep2 = _wmi.SetMaxFanOrKeepalive(false);
                HardwareOpResult speed2 = _wmi.SetFanSpeed100Rpm(eval.TargetCpu100Rpm, eval.TargetGpu100Rpm);
                if (speed2.Success) _lastFamcAuto = false;
                return speed2.Success ? keep2 : speed2;
            }

            bool needModeWrite = ShouldWriteModeForFan(_lastFamcAuto, readjust, _readback.Retries, forceModeRefresh);
            bool reassertedWhileManual = needModeWrite && !_lastFamcAuto;
            ThermalMode fanThermalMode = ResolveFanControlThermalMode(profile);
            if (!needModeWrite && _lastAppliedHpcmByte != (byte)fanThermalMode)
                needModeWrite = true;
            HardwareOpResult mode = null;
            if (needModeWrite)
            {
                if (reassertedWhileManual && readjust && !forceModeRefresh)
                    AppLogger.Audit("FAN", string.Format("风扇连续偏离目标（第 {0} 次重试），重申 GM1A 接管并同步功耗策略", _readback.Retries));
                else if (isLeaseRenewal)
                    AppLogger.Info("FAN", "主动续期 GM1A (FAMC=0) 以防固件 120s 看门狗收回控扇");
                mode=_wmi.SetThermalMode(fanThermalMode,false);
                if (mode.Success)
                {
                    // famcAuto=false 时固件不会走 L2 回退，仍防御性地以“实际生效档位”为准记账
                    _lastAppliedHpcmByte = (mode.ThermalModeFellBack && mode.AppliedThermalModeByte != 0)
                        ? mode.AppliedThermalModeByte : (byte)fanThermalMode;
                    _thermalFallbackLatched = mode.ThermalModeFellBack;
                    _lastFamcAuto=false;
                    _lastModeWriteUtc=DateTime.UtcNow;
                    // 等待 EC 完成 GM1A 异步模式切换后再下发 GM27+GM2E 与功耗策略，防止 EC 吞掉紧随其后的控扇指令或回落 55W
                    int boardSettleMs = bp != null ? bp.PostModeSwitchDelayMs : 300;
                    int waitMs = eval.ThermalOverrideActive ? Math.Min(200, boardSettleMs) : boardSettleMs;
                    if (waitMs > 0) Thread.Sleep(waitMs);
                }
                else if (!eval.ThermalOverrideActive) return mode;
            }
            HardwareOpResult keep=_wmi.SetMaxFanOrKeepalive(false);
            HardwareOpResult speed=_wmi.SetFanSpeed100Rpm(eval.TargetCpu100Rpm,eval.TargetGpu100Rpm);
            if (ShouldRestorePowerAfterModeWrite(mode != null && mode.Success, Advanced, profile.Id))
            {
                // 无论初次切出 BIOS 自动控扇、强冷还是 90s 租约续期，GM1A 都可能把固件 OSPL/NPCF 重置为默认 55W，必须立即补写回当前预设功耗墙！
                RestorePresetPower(profile);
            }
            if (!speed.Success) return speed;
            if (mode != null && !mode.Success) return mode;
            return keep;
        }

        private void RestorePresetPower(PresetProfile profile)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            bool umaOnly = (_cachedGfxMode == GraphicsMode.UmaOnly);
            if (!umaOnly)
                _wmi.SetGpuPowerPolicy(Advanced ? profile.GpuCtgp : true, profile.GpuPpab, _cachedDState, _cachedGpst);
            bool applyTpp = !umaOnly && (!Advanced || profile.ThermalModeByte == (byte)ThermalMode.Performance_L7
                || profile.ThermalModeByte == (byte)ThermalMode.Unleashed_L8);
            int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
            _wmi.SetPowerLimits(Math.Max(pl1Min, profile.CpuPl1W - _irPl1ReductionW),
                profile.CpuPl2W, profile.TppW, applyTpp);
            _forceWmiRefresh = true;
        }

        /// <summary>
        /// 会话内把风扇交还 BIOS（退出强冷、高温保护解除、切回自动）。交还动作本身会发 GM1A 并重置功耗墙，
        /// 因此必须补写当前预设。休眠、退出与重启交接只需交还风扇，直接调用 ReleaseFan。
        /// </summary>
        private HardwareOpResult ReleaseFanAndRestorePower(PresetProfile profile, bool restorePower)
        {
            bool modeWritten;
            HardwareOpResult released = ReleaseFan(out modeWritten);
            if (released.Success && restorePower && !_thermalFallbackLatched
                && ShouldRestorePowerAfterModeWrite(modeWritten, Advanced, profile.Id))
            {
                BoardProfile bp = BoardProfileRegistry.Active;
                int settleMs = bp != null ? bp.PostModeSwitchDelayMs : 300;
                if (settleMs > 0) Thread.Sleep(settleMs);
                RestorePresetPower(profile);
            }
            return released;
        }

        /// <summary>仅供内置自检：在 WMI 测试替身打开时演练会话内交还风扇。</summary>
        internal HardwareOpResult RehearseFanRelease(bool restorePower)
        {
            lock (_commands)
            {
                _lastFamcAuto = false;
                return ReleaseFanAndRestorePower(_config.GetActivePreset(), restorePower);
            }
        }

        private HardwareOpResult ReleaseFan()
        {
            bool modeWritten;
            return ReleaseFan(out modeWritten);
        }

        private HardwareOpResult ReleaseFan(out bool modeWritten)
        {
            modeWritten = false;
            bool twoByteBoard = BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UseTwoByteThermalMode;
            if (twoByteBoard)
            {
                HardwareOpResult keep2 = _wmi.SetMaxFanOrKeepalive(false);
                HardwareOpResult speed2 = _wmi.SetFanSpeed100Rpm(0, 0);
                if (speed2.Success && keep2.Success)
                {
                    _lastFamcAuto = true;
                    _lastModeWriteUtc = DateTime.MinValue;
                    if (_guard != null) _guard.Released();
                }
                return speed2.Success ? keep2 : speed2;
            }
            HardwareOpResult automatic = _lastFamcAuto && (_guard==null || !_guard.OwnsFan) ? null :
                _wmi.SetThermalMode((ThermalMode)_lastAppliedHpcmByte, true);
            modeWritten = automatic != null && automatic.Success;
            if (automatic != null)
            {
                if (automatic.ThermalModeFellBack)
                {
                    // 交还 BIOS 控扇时固件拒绝了目标档位并回退 L2：必须记录实际档位并锁存，
                    // 否则后续会按未生效的目标档位单独下发高功耗墙。
                    if (automatic.AppliedThermalModeByte != 0) _lastAppliedHpcmByte = automatic.AppliedThermalModeByte;
                    _thermalFallbackLatched = true;
                }
                else if (automatic.Success)
                {
                    _thermalFallbackLatched = false;
                }
            }
            HardwareOpResult speed=_wmi.SetFanSpeed100Rpm(0,0);
            HardwareOpResult keep=_wmi.SetMaxFanOrKeepalive(false);
            if (automatic != null && !automatic.Success)
            {
                // 纯核显模式 (UMAMode) 下独显 ACPI (NPCF) 未加载，部分 BIOS 的 GM1A (GC1A) 会在 Notify(NPCF) 处返回异常；
                // 若 GM2E(0,0) + GM27(0) 均已成功交还 BIOS 自动控扇，不应阻断启动或锁死用户切换回独显！
                if (_cachedGfxMode == GraphicsMode.UmaOnly && speed.Success && keep.Success)
                {
                    AppLogger.Warn("FAN", "纯核显模式下 GM1A 返回受限，但 GM2E(0,0)+GM27(0) 已交还 BIOS 自动控扇，继续运行", automatic.RawErrorContext ?? automatic.UserMessage);
                    _lastFamcAuto = true;
                    _lastModeWriteUtc = DateTime.MinValue;
                    if (_guard != null) _guard.Released();
                    return HardwareOpResult.Ok("纯核显模式已交还 BIOS 自动控扇");
                }
                return automatic;
            }
            if (speed.Success && keep.Success)
            {
                _lastFamcAuto=true;
                _lastModeWriteUtc=DateTime.MinValue;
                if (_guard!=null) _guard.Released();
            }
            return speed.Success ? keep : speed;
        }

        public HardwareOpResult StartCleaning()
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed || _cleanCreek.IsActive) return HardwareOpResult.Fail("暂时无法开始除尘");
                _forceWmiRefresh=true;
                PollCore(false);
                if (!IsSimulationMode)
                {
                    if (!GuardHealthy || _suspended) return HardwareOpResult.Fail("守护未就绪，暂不除尘");
                    List<string> failures;
                    if (!SafetyGuard.CheckCleanCreekPreconditions(Latest,out failures))
                        return HardwareOpResult.Fail(string.Join(" · ",failures.ToArray()));
                    _guard.ArmCleaning();
                }
                var result=_cleanCreek.Start(Latest,IsSimulationMode);
                if (!result.Success && _guard!=null)
                {
                    // A failed transport does not prove that the reverse command was ignored.
                    if (_wmi.StopCleanCreekReverse().Success) _guard.EndCleaning();
                    else AbortGuard("无法确认除尘已停止，正在请求固件恢复。");
                }
                return result;
            }
        }
        public HardwareOpResult StopCleaning()
        {
            lock (_commands)
            {
                var r=_cleanCreek.Stop();
                if (r.Success && _guard!=null) _guard.EndCleaning();
                _lastSentFanCpu100=_lastSentFanGpu100=-1;
                return r;
            }
        }

        public void QueuePreset(string id) { QueueCommand(delegate { return ApplyPreset(id); }); }
        public void QueueDeletePreset(string id)
        {
            QueueCommand(delegate
            {
                HardwareOpResult r = DeleteCustomPreset(id);
                if (r.Success) RaiseNotice(r.UserMessage, AlertSeverity.Success);
                return r;
            });
        }
        public void QueueQuickAction(string key) { QueueCommand(delegate { return ExecuteQuickAction(key); }); }
        private void QueueCommand(Func<HardwareOpResult> action)
        {
            if (Interlocked.CompareExchange(ref _queued,1,0)!=0)
            {
                RaiseNotice("正在应用上一次设置，请稍候",AlertSeverity.Info);
                return;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    lock (_commands)
                    {
                        if (_disposed) return;
                        HardwareOpResult r=action();
                        if (!r.Success) RaiseNotice(r.UserMessage,AlertSeverity.Warning);
                    }
                }
                catch (Exception ex) { RaiseNotice(ex.Message,AlertSeverity.Danger); }
                finally { Interlocked.Exchange(ref _queued,0); }
            });
        }

        // ─── 原子化预设切换（严格遵循 8F06 GM1A -> 300ms -> GM22 + GM29 三步联动） ───
        internal static bool NeedsCppcWrite(bool limitEnabled, bool msrReady) { return limitEnabled || msrReady; }

        public HardwareOpResult ApplyPreset(string presetId)
        {
            return ApplyPreset(presetId, null);
        }

        public HardwareOpResult ApplyPreset(string presetId, string osdTitleOverride)
        {
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.FindPreset(presetId);
                if (p == null) return HardwareOpResult.Fail("未找到指定预设: " + presetId);

                if (_cleanCreek.IsActive) return HardwareOpResult.Fail("请先停止除尘");
                bool sim = IsSimulationMode;
                ThermalMode tm = (ThermalMode)p.ThermalModeByte;
                bool famcAuto = ((FanControlMode)p.FanModeInt == FanControlMode.AutoBios) && !_fanEngine.Protected;
                ThermalMode wireTm = famcAuto ? tm : ResolveFanControlThermalMode(p);
                if (!sim)
                {
                    HardwareOpResult modeFail;
                    if (!TryCommitThermalMode(wireTm, famcAuto, p.Name, true, false, out modeFail)) return modeFail;
                }
                _boost = false;
                _fanRevision++;
                _config.ActivePresetId = p.Id;
                _fanEngine.ResetState();
                _lastSentFanCpu100 = -1;
                _lastSentFanGpu100 = -1;

                if (!Advanced)
                {
                    // Standard mode lets firmware manage eco/office/balanced, while Master Mode ("unleashed")
                    // honors the user's safe PL1/PL2/TPP/PPAB controls just like OGH Master Mode.
                    HardwareOpResult plan = HardwareOpResult.Ok("模拟", true);
                    string masterWarn = null;
                    if (sim)
                    {
                        SyncSimFromActivePreset();
                    }
                    else
                    {
                        if (string.Equals(p.Id, "unleashed", StringComparison.OrdinalIgnoreCase))
                        {
                            int settleMs = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.PostModeSwitchDelayMs : 300;
                            Thread.Sleep(settleMs);
                            bool umaOnly = (_cachedGfxMode == GraphicsMode.UmaOnly);
                            int pl1Min = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
                            HardwareOpResult rg = umaOnly ? HardwareOpResult.Ok("核显模式跳过独显策略") : _wmi.SetGpuPowerPolicy(true, p.GpuPpab, _cachedDState, _cachedGpst);
                            HardwareOpResult rp = _wmi.SetPowerLimits(Math.Max(pl1Min, p.CpuPl1W - _irPl1ReductionW), p.CpuPl2W, p.TppW, !umaOnly);
                            if (!rg.Success) masterWarn = rg.UserMessage;
                            else if (!rp.Success) masterWarn = rp.UserMessage;
                        }
                        plan = SystemTelemetryClient.SetWindowsPowerPlan(p.WindowsPowerPlan);
                    }
                    if (plan.Success) _cachedPowerPlan = p.WindowsPowerPlan;
                    _forceWmiRefresh = true;
                    SaveConfigQuiet();
                    PollCore(true);
                    string feedback = !string.IsNullOrEmpty(masterWarn) ? ("已切换大师模式，功耗设置受限：" + masterWarn) :
                        !plan.Success ? "已切换固件模式，但 Windows 电源模式未生效" :
                        !string.IsNullOrEmpty(_fanError) ? _fanError : "已切换至" + p.Name + "模式";
                    RaiseOsd(p.Name, feedback);
                    if (!string.IsNullOrEmpty(masterWarn) || !plan.Success || !string.IsNullOrEmpty(_fanError)) return HardwareOpResult.Fail(feedback);
                    RaiseNotice(feedback, AlertSeverity.Success);
                    return HardwareOpResult.Ok(feedback,sim);
                }
                List<string> warnings = new List<string>();
                string osdTitle = string.IsNullOrEmpty(osdTitleOverride) ? ("预设 · " + p.Name) : osdTitleOverride;
                TelemetrySnapshot curSnap = Latest;
                string gpuLimitLabel = HardwareConstants.ResolveGpuTgpSummary(
                    p.GpuPpab,
                    curSnap != null ? curSnap.GpuDefaultLimitW : 0,
                    curSnap != null ? curSnap.GpuMaxLimitW : 0);
                string osdSub = string.Format("PL1 {0}W / PL2 {1}W · GPU {2}", p.CpuPl1W, p.CpuPl2W, gpuLimitLabel);

                if (sim)
                {
                    SyncSimFromActivePreset();
                    SaveConfigQuiet();
                    AppLogger.Audit("PRESET", string.Format("[模拟模式] 切换预设 -> {0}", p.Name));
                    RaiseNotice(string.Format("[模拟] 已切换至「{0}」预设", p.Name), AlertSeverity.Success);
                    RaiseOsd(osdTitle, osdSub);
                    PollTelemetryTick();
                    return HardwareOpResult.Ok("已切换预设（模拟模式）: " + p.Name, true);
                }

                // 等待 EC 完成异步模式切换再触发 GM22 + GM29（8F06=300ms，8D41 Intel=1000ms 对齐 OSH/OXH 防回写 45W）
                int postModeDelayMs = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.PostModeSwitchDelayMs : 300;
                Thread.Sleep(postModeDelayMs);

                // 步骤 2：下发 GM22 (CTGP + PPAB，纯核显模式下独显关闭自动跳过)
                bool isUmaOnly = (_cachedGfxMode == GraphicsMode.UmaOnly);
                if (!isUmaOnly)
                {
                    HardwareOpResult r2 = _wmi.SetGpuPowerPolicy(p.GpuCtgp, p.GpuPpab, _cachedDState, _cachedGpst);
                    if (!r2.Success) warnings.Add("GPU 策略: " + r2.UserMessage);
                }

                // 步骤 3：下发 GM29 (PL1/PL2/TPP，纯核显模式下跳过 NPCF TPP 通知)
                int pl1MinW = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
                bool applyTpp = !isUmaOnly && (tm == ThermalMode.Performance_L7 || tm == ThermalMode.Unleashed_L8);
                HardwareOpResult r3 = _wmi.SetPowerLimits(Math.Max(pl1MinW, p.CpuPl1W - _irPl1ReductionW), p.CpuPl2W, p.TppW, applyTpp);
                if (!r3.Success) warnings.Add("功耗墙: " + r3.UserMessage);

                // 步骤 4：AMD CPPC 限频（Intel 平台自动跳过）
                // 没装 PawnIO 且预设没开限频时无需写入，也不算“部分生效”。
                if ((BoardProfileRegistry.Active == null || BoardProfileRegistry.Active.SupportsAmdCppc)
                    && NeedsCppcWrite(p.CppcLimitEnabled, _pawnIo.MsrReady))
                {
                    int targetMax = p.CppcLimitEnabled ? p.CppcMaxPerf : HardwareConstants.CppcHighestPerf;
                    int targetMin = p.CppcLimitEnabled ? p.CppcMinPerf : HardwareConstants.CppcLowestPerf;
                    int targetEpp = p.CppcLimitEnabled ? p.CppcEpp : 0;
                    HardwareOpResult r4 = _pawnIo.ApplyCppcLimitAllCores(targetMin, targetMax, targetEpp);
                    if (!r4.Success) warnings.Add("CPPC 限频: " + r4.UserMessage);
                }

                // 步骤 5：NVIDIA 独显 NVML 频率偏移 + 可选 GPU 锁频
                if (_nvml.IsAvailable)
                {
                    HardwareOpResult r5 = _nvml.SetClockOffsets(p.GpuCoreOffsetMhz, p.GpuMemOffsetMhz);
                    if (!r5.Success) warnings.Add("GPU 超频: " + r5.UserMessage);
                    var clock = _nvml.SetGpuClockLimit(p.GpuClockLimitMhz);
                    if (!clock.Success) warnings.Add(clock.UserMessage);
                }
                else if (p.GpuClockLimitMhz>0 || p.GpuCoreOffsetMhz!=0 || p.GpuMemOffsetMhz!=0) warnings.Add("独显不可用");

                // 步骤 6：可选刷新率与 Windows 电源计划联动（多屏/外接显示器保护生效时跳过刷新率切换防黑屏）
                if (p.TargetRefreshRateHz > 0 && !AutomationEngine.ShouldSkipRefreshSwitchForExternalMonitor(this))
                {
                    var hz = SystemTelemetryClient.SetRefreshRateHz(p.TargetRefreshRateHz);
                    if (!hz.Success) warnings.Add(hz.UserMessage);
                }
                if (!string.IsNullOrEmpty(p.WindowsPowerPlan))
                {
                    var plan = SystemTelemetryClient.SetWindowsPowerPlan(p.WindowsPowerPlan);
                    if (plan.Success) _cachedPowerPlan=p.WindowsPowerPlan;
                    else warnings.Add(plan.UserMessage);
                }

                _forceWmiRefresh = true;
                SaveConfigQuiet();
                PollTelemetryTick();
                RaiseOsd(osdTitle, warnings.Count==0 ? osdSub : "部分设置未生效，详见通知");

                if (warnings.Count == 0)
                {
                    RaiseNotice(string.Format("已应用「{0}」预设", p.Name), AlertSeverity.Success);
                    return HardwareOpResult.Ok("已切换预设: " + p.Name);
                }
                string wText = string.Join("；", warnings.ToArray());
                RaiseNotice(string.Format("已切换至「{0}」，部分子项受限：{1}", p.Name, wText), AlertSeverity.Warning);
                return HardwareOpResult.Fail("部分生效: " + wText);
            }
        }

        /// <summary>
        /// 基础模式「大师模式」专用安全功耗调节接口（对照官方 OGH 大师模式电源设置：PL1 / PL2 / TPP / GPU 动态增强 / 机身 IR 温限）。
        /// </summary>
        public HardwareOpResult ApplyMasterModePowerControls(int pl1W, int pl2W, int tppW, bool gpuPpab, bool irEnabled, int irThresholdC)
        {
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.GetActivePreset();
                if (!Advanced && !string.Equals(p.Id, "unleashed", StringComparison.OrdinalIgnoreCase))
                    return HardwareOpResult.Fail("请先切换至「大师模式」再调整功耗限制");

                int s1, s2, st; string w;
                SafetyGuard.ValidatePowerLimits(pl1W, pl2W, tppW, out s1, out s2, out st, out w);
                BoardProfile bp = BoardProfileRegistry.Active;
                int irMin = bp != null ? bp.IrThrottleMinC : HardwareConstants.IrThrottleMinC;
                int irMax = bp != null ? bp.IrThrottleMaxC : HardwareConstants.IrThrottleMaxC;
                int safeIr = Math.Max(irMin, Math.Min(irMax, irThresholdC));

                _config.IrPl1ProtectionEnabled = irEnabled;
                _config.IrThrottleThresholdC = safeIr;
                if (!irEnabled) _irPl1ReductionW = 0;

                if (IsSimulationMode)
                {
                    _simPl1 = s1; _simPl2 = s2; _simTpp = st;
                    _simCtgp = true; _simPpab = gpuPpab;
                    p.CpuPl1W = s1; p.CpuPl2W = s2; p.TppW = st; p.GpuCtgp = true; p.GpuPpab = gpuPpab;
                    SaveConfigQuiet();
                    PollTelemetryTick();
                    return HardwareOpResult.Ok(string.Format("[模拟] 大师模式已更新：PL1 {0}W / PL2 {1}W / TPP {2}W · 机身温限 {3}",
                        s1, s2, st, irEnabled ? (safeIr + "°C") : "关"), true);
                }

                if (!GuardHealthy || _suspended) return HardwareOpResult.Fail("守护未就绪，暂不能写入功耗限制");
                if (_thermalFallbackLatched) return HardwareOpResult.Fail("当前固件档位已被回退至 L2 平衡，请先重新切换档位成功后再调整功耗限制。");
                bool isUmaOnly = (_cachedGfxMode == GraphicsMode.UmaOnly);
                int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
                HardwareOpResult rg = isUmaOnly ? HardwareOpResult.Ok("核显模式跳过独显策略") : _wmi.SetGpuPowerPolicy(true, gpuPpab, _cachedDState, _cachedGpst);
                HardwareOpResult rp = _wmi.SetPowerLimits(Math.Max(pl1Min, s1 - _irPl1ReductionW), s2, st, !isUmaOnly);
                if (!rg.Success) return rg;
                if (!rp.Success) return rp;

                p.CpuPl1W = s1; p.CpuPl2W = s2; p.TppW = st; p.GpuCtgp = true; p.GpuPpab = gpuPpab;
                _forceWmiRefresh = true;
                SaveConfigQuiet();
                PollTelemetryTick();
                return HardwareOpResult.Ok(string.Format("大师模式已生效：PL1 {0}W / PL2 {1}W / TPP {2}W · 动态增强 {3} · 机身温限 {4}",
                    s1, s2, st, gpuPpab ? "开" : "关", irEnabled ? (safeIr + "°C") : "关") + CpuLimitSuffix());
            }
        }

        public HardwareOpResult ResetMasterModePowerDefaults()
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            int pl1Max = bp != null ? bp.Pl1MaxW : HardwareConstants.Pl1MaxW;
            int pl2Max = bp != null ? bp.Pl2MaxW : HardwareConstants.Pl2MaxW;
            int tppMax = bp != null ? bp.TppMaxW : HardwareConstants.TppMaxW;
            int irDef = bp != null ? bp.IrDefaultThresholdC : 52;
            return ApplyMasterModePowerControls(pl1Max, pl2Max, tppMax, true, true, irDef);
        }

        public HardwareOpResult ApplyPowerLimitsOnly(int pl1W, int pl2W, int tppW)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                if (_thermalFallbackLatched) return HardwareOpResult.Fail("当前固件档位已被回退至 L2 平衡，请先重新切换档位成功后再调整功耗限制。");
                PresetProfile p = _config.GetActivePreset();
                int s1, s2, st; string w;
                SafetyGuard.ValidatePowerLimits(pl1W, pl2W, tppW, out s1, out s2, out st, out w);
                HardwareOpResult result;
                if (IsSimulationMode)
                {
                    _simPl1 = s1; _simPl2 = s2; _simTpp = st;
                    result = HardwareOpResult.Ok(string.Format("[模拟] 功耗墙已更新 PL1={0}W / PL2={1}W / TPP={2}W", s1, s2, st), true);
                }
                else
                {
                    ThermalMode tm = (ThermalMode)p.ThermalModeByte;
                    bool applyTpp = tm == ThermalMode.Performance_L7 || tm == ThermalMode.Unleashed_L8;
                    _forceWmiRefresh = true;
                    int pl1Min = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
                    result = _wmi.SetPowerLimits(Math.Max(pl1Min, s1 - _irPl1ReductionW), s2, st, applyTpp);
                    if (!result.Success) return result;
                }
                p.CpuPl1W = s1; p.CpuPl2W = s2; p.TppW = st;
                SaveConfigQuiet();
                if (IsSimulationMode) return result;
                SyncCpuLimit(0);
                return HardwareOpResult.Ok(result.UserMessage + CpuLimitSuffix());
            }
        }

        public HardwareOpResult ApplyThermalModeOnly(ThermalMode mode)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                if (_cleanCreek.IsActive) return HardwareOpResult.Fail("请先停止除尘");
                PresetProfile p = _config.GetActivePreset();
                if (!SafetyGuard.ValidateThermalMode((byte)mode)) return HardwareOpResult.Fail("不支持的模式");
                bool famcAuto = ((FanControlMode)p.FanModeInt == FanControlMode.AutoBios) && !_fanEngine.Protected;
                if (!IsSimulationMode)
                {
                    HardwareOpResult modeFail;
                    if (!TryCommitThermalMode(mode, famcAuto, "", false, false, out modeFail)) return modeFail;
                }
                p.ThermalModeByte = (byte)mode;
                SaveConfigQuiet();
                if (IsSimulationMode)
                {
                    _simHpcm = (byte)mode;
                    return HardwareOpResult.Ok("[模拟] 模式已切换为 " + HardwareConstants.GetThermalModeDisplayName(mode), true);
                }
                _lastAppliedHpcmByte = (byte)mode;
                _lastFamcAuto = famcAuto;
                _lastModeWriteUtc = famcAuto ? DateTime.MinValue : DateTime.UtcNow;
                int postModeDelayMs = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.PostModeSwitchDelayMs : 300;
                Thread.Sleep(postModeDelayMs);
                var gpu = _wmi.SetGpuPowerPolicy(p.GpuCtgp, p.GpuPpab, _cachedDState, _cachedGpst);
                bool applyTpp = mode == ThermalMode.Performance_L7 || mode == ThermalMode.Unleashed_L8;
                int pl1Min = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.Pl1MinW : HardwareConstants.Pl1MinW;
                var power = _wmi.SetPowerLimits(Math.Max(pl1Min, p.CpuPl1W - _irPl1ReductionW), p.CpuPl2W, p.TppW, applyTpp);
                _forceWmiRefresh = true;
                if (!gpu.Success || !power.Success)
                    return HardwareOpResult.Fail("模式已切换，部分设置未生效。" +
                        (gpu.Success ? "" : gpu.UserMessage) + (power.Success ? "" : power.UserMessage));
                return HardwareOpResult.Ok("已切换模式并联动刷新 NPCF：" + HardwareConstants.GetThermalModeDisplayName(mode));
            }
        }

        public HardwareOpResult ApplyCppcOnly(bool enabled, int minPerf, int maxPerf, int epp)
        {
            if (!Advanced) return AdvancedOnly();
            if (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCppc)
                return HardwareOpResult.Fail("当前 Intel 平台不使用 AMD CPPC 限频");
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.GetActivePreset();
                byte min, max, energy;
                string warning;
                SafetyGuard.ValidateCppc(minPerf, maxPerf, epp, out min, out max, out energy, out warning);
                int tMin = enabled ? min : HardwareConstants.CppcLowestPerf;
                int tMax = enabled ? max : HardwareConstants.CppcHighestPerf;
                int tEpp = enabled ? energy : 0;
                HardwareOpResult result;
                if (IsSimulationMode)
                {
                    _simCppcMin = tMin; _simCppcMax = tMax; _simCppcEpp = tEpp;
                    result = HardwareOpResult.Ok(enabled
                        ? string.Format("[模拟] CPPC 限频 ~{0} MHz (EPP={1})", HardwareConstants.EstimateCppcFreqMhz(tMax), tEpp)
                        : "[模拟] CPPC 已恢复默认", true);
                }
                else
                {
                    result = _pawnIo.ApplyCppcLimitAllCores(tMin, tMax, tEpp);
                    if (!result.Success) return result;
                }
                p.CppcLimitEnabled = enabled;
                p.CppcMinPerf = min; p.CppcMaxPerf = max; p.CppcEpp = energy;
                SaveConfigQuiet();
                return result;
            }
        }

        public HardwareOpResult ApplyGpuSettings(bool ctgp, bool ppab, int coreMhz, int memMhz)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.GetActivePreset();
                int sCore, sMem; string w;
                SafetyGuard.ValidateGpuOffsets(coreMhz, memMhz, out sCore, out sMem, out w);
                if (IsSimulationMode)
                {
                    p.GpuCtgp = ctgp; p.GpuPpab = ppab;
                    p.GpuCoreOffsetMhz = sCore; p.GpuMemOffsetMhz = sMem;
                    SaveConfigQuiet();
                    _simCtgp = ctgp; _simPpab = ppab;
                    _simGpuCoreOff = sCore; _simGpuMemOff = sMem;
                    return HardwareOpResult.Ok(string.Format("[模拟] GPU 策略已更新 (CTGP={0}, PPAB={1}, Core={2:+#;-#;0}, Mem={3:+#;-#;0})",
                        ctgp, ppab, sCore, sMem), true);
                }
                HardwareOpResult r1 = _wmi.SetGpuPowerPolicy(ctgp, ppab, _cachedDState, _cachedGpst);
                HardwareOpResult r2 = _nvml.SetClockOffsets(sCore, sMem);
                _forceWmiRefresh = true;
                if (r1.Success) { p.GpuCtgp = ctgp; p.GpuPpab = ppab; }
                if (r2.Success) { p.GpuCoreOffsetMhz = sCore; p.GpuMemOffsetMhz = sMem; }
                if (r1.Success || r2.Success) SaveConfigQuiet();
                if (r1.Success && r2.Success) return HardwareOpResult.Ok("GPU 功耗与频率偏移均已应用");
                return HardwareOpResult.Fail(string.Format("GPU 应用部分异常：{0} / {1}", r1.UserMessage, r2.UserMessage),
                    (r1.RawErrorContext ?? "") + " " + (r2.RawErrorContext ?? ""));
            }
        }

        public HardwareOpResult ApplyGpuClockLimit(int maxMhz)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.GetActivePreset();
                int safe = (maxMhz <= 0) ? 0 : Math.Max(900, Math.Min(2700, maxMhz));
                if (IsSimulationMode)
                {
                    p.GpuClockLimitMhz = safe;
                    SaveConfigQuiet();
                    _simGpuClockLimitMhz = safe;
                    PollTelemetryTick();
                    return HardwareOpResult.Ok(safe <= 0 ? "[模拟] GPU 频率上限已恢复无限制" : string.Format("[模拟] GPU 频率上限已锁至 {0} MHz", safe), true);
                }
                HardwareOpResult r = _nvml.SetGpuClockLimit(safe);
                if (r.Success) { p.GpuClockLimitMhz = safe; SaveConfigQuiet(); }
                PollTelemetryTick();
                return r;
            }
        }

        public HardwareOpResult ApplyWindowsPowerPlan(string planKey)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.GetActivePreset();
                if (IsSimulationMode)
                {
                    p.WindowsPowerPlan = planKey ?? "";
                    SaveConfigQuiet();
                    _cachedPowerPlan = string.IsNullOrEmpty(planKey) ? "balanced" : planKey;
                    PollTelemetryTick();
                    return HardwareOpResult.Ok("[模拟] Windows 电源计划已切换", true);
                }
                HardwareOpResult r = SystemTelemetryClient.SetWindowsPowerPlan(planKey);
                if (r.Success) { p.WindowsPowerPlan = planKey ?? ""; SaveConfigQuiet(); }
                _cachedPowerPlan = SystemTelemetryClient.GetActiveWindowsPowerPlanKey();
                PollTelemetryTick();
                return r;
            }
        }

        public HardwareOpResult TrimMemoryNow()
        {
            if (IsSimulationMode) return HardwareOpResult.Ok("[模拟] 未清理真实进程内存",true);
            HardwareOpResult r = _sys.TrimMemoryWorkingSets();
            PollTelemetryTick();
            RaiseOsd("内存清理完成", r.UserMessage);
            return r;
        }

        public bool SetWinKeyLock(bool locked)
        {
            if (_disposed) return false;
            if (!IsSimulationMode && UiDispatcher != null && !UiDispatcher.CheckAccess())
            {
                // The low-level keyboard hook requires a thread that pumps Windows messages.
                UiDispatcher.BeginInvoke(new Action(delegate
                {
                    if (!_disposed && !SetWinKeyLock(locked)) RaiseNotice("无法切换 Win 键锁",AlertSeverity.Warning);
                }));
                return true;
            }
            if (!IsSimulationMode && !_hooks.SetWinKeyLock(locked)) return false;
            _simWinLock=locked;
            _config.WinLockEnabled = locked; // Session-only. Never re-install a hook on startup.
            PollTelemetryTick();
            return true;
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
            if (!Advanced) return AdvancedOnly();
            if (IsSimulationMode) return HardwareOpResult.Fail("模拟模式不启动本地服务");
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
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                string cleanName = string.IsNullOrWhiteSpace(displayName) ? ("自定义 " + (_config.Presets.Count + 1)) : displayName.Trim();
                PresetProfile cur = _config.GetActivePreset();
                string id = "custom_" + Guid.NewGuid().ToString("N");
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
        }

        public static bool IsBuiltInPresetId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            return string.Equals(id, "eco", StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, "office", StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, "balanced", StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, "gpu_priority", StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, "unleashed", StringComparison.OrdinalIgnoreCase);
        }

        public HardwareOpResult DeleteCustomPreset(string presetId)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                if (string.IsNullOrWhiteSpace(presetId)) return HardwareOpResult.Fail("未指定要删除的预设");
                if (IsBuiltInPresetId(presetId)) return HardwareOpResult.Fail("内置预设受保护，不可删除");

                PresetProfile target = _config.FindPreset(presetId);
                if (target == null) return HardwareOpResult.Fail("未找到该自定义预设");

                string removedName = target.Name;
                bool wasActive = string.Equals(_config.ActivePresetId, target.Id, StringComparison.OrdinalIgnoreCase);
                if (wasActive)
                {
                    // 先让硬件真正切到内置预设，再删除；切换没成功就保留原预设。
                    PresetProfile fallback = _config.FindPreset("balanced") ?? _config.FindPreset("office");
                    if (fallback == null) return HardwareOpResult.Fail("没有可用的内置预设，未删除");
                    HardwareOpResult switched = ApplyPreset(fallback.Id);
                    if (!string.Equals(_config.ActivePresetId, fallback.Id, StringComparison.OrdinalIgnoreCase))
                        return HardwareOpResult.Fail("未删除：无法先切换到「" + fallback.Name + "」。" + switched.UserMessage);
                }
                _config.Presets.Remove(target);
                if (string.Equals(_config.AcPresetId, presetId, StringComparison.OrdinalIgnoreCase)) _config.AcPresetId = "balanced";
                if (string.Equals(_config.BatteryPresetId, presetId, StringComparison.OrdinalIgnoreCase)) _config.BatteryPresetId = "eco";
                if (_config.Automation != null)
                {
                    if (string.Equals(_config.Automation.GamePresetId, presetId, StringComparison.OrdinalIgnoreCase)) _config.Automation.GamePresetId = "gpu_priority";
                }

                SaveConfigQuiet();
                AppLogger.Audit("PRESET", "已删除自定义预设: " + removedName);
                Action h = PresetsChanged;
                if (h != null) { try { h(); } catch { } }
                return HardwareOpResult.Ok("已删除自定义预设：「" + removedName + "」");
            }
        }

        public HardwareOpResult ExecuteQuickAction(string actionKey)
        {
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                if (_cleanCreek.IsActive) return HardwareOpResult.Fail("请先停止除尘");
                if (!Advanced && actionKey != "cool_purge" && actionKey != "fan_auto") return AdvancedOnly();
                if (actionKey == "game_ready")
                {
                    string configuredId = (_config.Automation != null) ? _config.Automation.GamePresetId : null;
                    string targetId = (!string.IsNullOrEmpty(configuredId) && _config.FindPreset(configuredId) != null)
                        ? configuredId
                        : "gpu_priority";
                    PresetProfile targetPreset = _config.FindPreset(targetId);
                    string osdLabel = targetPreset != null ? ("游戏加速 · " + targetPreset.Name) : "游戏加速";
                    HardwareOpResult apply = ApplyPreset(targetId, osdLabel);
                    if (!apply.Success) return apply;
                    AutomationEngine.TrySwitchHighestRefreshRate(this);
                    if (!IsSimulationMode) _sys.TrimMemoryWorkingSets();
                    if (!IsSimulationMode) RaiseNotice("游戏加速设置已提交 · " + (targetPreset != null ? targetPreset.Name : targetId), AlertSeverity.Info);
                    return HardwareOpResult.Ok("一键开黑已就绪 · " + (targetPreset != null ? targetPreset.Name : targetId));
                }
                if (actionKey == "silent_library")
                {
                    HardwareOpResult apply=ApplyPreset("eco","静音模式");
                    if (!apply.Success) return apply;
                    AutomationEngine.TrySwitchLowestRefreshRate(this);
                    _config.Lighting.Enabled = false;
                    ApplyLighting();
                    _config.EcoQoS.Enabled = true;
                    SaveConfigQuiet();
                    if (!IsSimulationMode) RaiseNotice("静音设置已提交", AlertSeverity.Info);
                    return HardwareOpResult.Ok("一键图书馆静音已生效");
                }
                if (actionKey == "cool_purge") return ToggleMaxCoolFan();
                if (actionKey == "fan_auto") return ApplyFanSettings(FanControlMode.AutoBios,0,0);
                return HardwareOpResult.Fail("未知快捷操作");
            }
        }

        public HardwareOpResult AdjustFanSpeedStep(int delta100Rpm)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands) return AdjustFanSpeedLocked(delta100Rpm);
        }

        private HardwareOpResult AdjustFanSpeedLocked(int delta100Rpm)
        {
            TelemetrySnapshot s = Latest;
            PresetProfile p = _config.GetActivePreset();
            BoardProfile bp = BoardProfileRegistry.Active;
            int min = bp.FanMinNonZero100Rpm;
            int baseCpu = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed && p.ManualFanCpu100Rpm >= min)
                ? p.ManualFanCpu100Rpm
                : Math.Max(min, (int)Math.Round((s != null ? s.FanCpuRpm : 2400) / 100.0));
            int baseGpu = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed && p.ManualFanGpu100Rpm >= min)
                ? p.ManualFanGpu100Rpm
                : Math.Max(min, (int)Math.Round((s != null ? s.FanGpuRpm : 2400) / 100.0));

            if (_boost) baseCpu = baseGpu = bp.FanBoostTarget100Rpm;
            int nextCpu = Math.Max(min, Math.Min(bp.FanMaxSafe100Rpm, baseCpu + delta100Rpm));
            int nextGpu = Math.Max(min, Math.Min(bp.FanMaxSafe100Rpm, baseGpu + delta100Rpm));

            HardwareOpResult res = ApplyFanSettings(FanControlMode.ManualFixed, nextCpu, nextGpu);
            if (!res.Success) { RaiseNotice(res.UserMessage,AlertSeverity.Warning); return res; }
            RaiseOsd("手动调速", res.UserMessage);
            return res;
        }

        // Boost is a temporary override. Never replace a saved curve or a user's fixed RPM.
        public HardwareOpResult ToggleMaxCoolFan()
        {
            lock (_commands)
            {
                if (_disposed || _cleanCreek.IsActive) return HardwareOpResult.Fail("当前不能切换强冷");
                _boost = !_boost;
                _forceModeReassert = _boost;
                _fanRevision++;
                _forceWmiRefresh = true;
                PollCore(true);
                if (!string.IsNullOrEmpty(_fanError))
                {
                    _boost = !_boost;
                    _forceModeReassert = false;
                    _lastSentFanCpu100 = _lastSentFanGpu100 = -1;
                    return HardwareOpResult.Fail(_fanError);
                }
                int boostRpm = (BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.FanBoostTarget100Rpm : 50) * 100;
                string message = _sensorHold ? "正在等待有效温度，暂由 BIOS 控扇" :
                    _fanEngine.Protected ? "高温保护正在接管风扇" :
                    _boost ? ("双扇目标 " + boostRpm + " RPM，再点一次恢复") : "已恢复原有风扇策略";
                RaiseOsd(_boost ? "强冷" : "退出强冷", message);
                if (Advanced || _sensorHold) RaiseNotice(message, _sensorHold ? AlertSeverity.Warning : AlertSeverity.Info);
                return HardwareOpResult.Ok(message, IsSimulationMode);
            }
        }

        /// <summary>
        /// 温和停止可能抢写功耗墙/风扇/键盘灯光的 OGH 后台进程与 HPOmenCap 服务（均为临时停止，重启电脑即可恢复，不卸载原版 OGH）。
        /// </summary>
        public HardwareOpResult TryStopOghConflictProcess()
        {
            try
            {
                if (IsSimulationMode) return HardwareOpResult.Fail("模拟模式不会结束真实进程");
                List<string> stopped = new List<string>();
                try
                {
                    using (ServiceController sc = new ServiceController("HPOmenCap"))
                    {
                        if (sc.Status == ServiceControllerStatus.Running || sc.Status == ServiceControllerStatus.StartPending)
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(4));
                            stopped.Add("HPOmenCap 服务");
                        }
                    }
                }
                catch { }

                string[] targets = new string[] { "OmenCommandCenterBackground", "HP.Omen.OmenCommandCenter", "OmenOverlay" };
                int killed = 0;
                for (int t = 0; t < targets.Length; t++)
                {
                    System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcessesByName(targets[t]);
                    for (int i = 0; i < ps.Length; i++)
                    {
                        try { ps[i].Kill(); killed++; }
                        catch { }
                        finally { try { ps[i].Dispose(); } catch { } }
                    }
                }
                if (killed > 0) stopped.Add(string.Format("OGH 后台进程 ({0} 个)", killed));

                _cachedEnv = _sys.ReadEnvironmentConflicts();
                PollTelemetryTick();
                if (stopped.Count > 0)
                {
                    string summary = string.Join("、", stopped.ToArray());
                    AppLogger.Audit("CONFLICT", "已临时停用 OGH 冲突组件：" + summary);
                    return HardwareOpResult.Ok("已临时停用：" + summary + "（可消除风扇与 55W 功耗墙抢写）");
                }
                return HardwareOpResult.Ok("未检测到运行中的 OGH 后台进程或 HPOmenCap 服务");
            }
            catch (Exception ex)
            {
                return HardwareOpResult.Fail("停止 OGH 冲突组件失败（请确保管理员运行）", ex.Message);
            }
        }

        public HardwareOpResult ReconnectPawnIo()
        {
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                if (IsSimulationMode) return HardwareOpResult.Fail("模拟模式无需连接真实 PawnIO 驱动");
                _pawnIo.Reinitialize();
                _forceWmiRefresh = true;
                PollTelemetryTick();
                bool ok = _pawnIo.IsIntelPlatform ? _pawnIo.MsrReady : (_pawnIo.MsrReady && _pawnIo.SmuReady);
                if (ok) return HardwareOpResult.Ok("PawnIO 已重新连接：" + _pawnIo.DiagnosticSummary);
                return HardwareOpResult.Fail(_pawnIo.DiagnosticSummary);
            }
        }

        public HardwareOpResult ApplyFanSettings(FanControlMode mode, int manualCpu100, int manualGpu100)
        {
            if (!Advanced && mode != FanControlMode.AutoBios) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                PresetProfile p = _config.GetActivePreset();
                if (_cleanCreek.IsActive) return HardwareOpResult.Fail("请先停止除尘");
                bool wasBoost = _boost;
                int oldMode = p.FanModeInt, oldCpu = p.ManualFanCpu100Rpm, oldGpu = p.ManualFanGpu100Rpm;
                _boost = false;
                p.FanModeInt = (int)mode;
                p.ManualFanCpu100Rpm = ConfigStore.SanitizeFanSpeed(manualCpu100);
                p.ManualFanGpu100Rpm = ConfigStore.SanitizeFanSpeed(manualGpu100);
                _fanEngine.ResetState();
                _lastSentFanCpu100 = _lastSentFanGpu100 = -1;
                _forceWmiRefresh = true;
                _fanRevision++;
                PollCore(true);
                if (!string.IsNullOrEmpty(_fanError))
                {
                    _boost = wasBoost;
                    p.FanModeInt = oldMode; p.ManualFanCpu100Rpm = oldCpu; p.ManualFanGpu100Rpm = oldGpu;
                    _lastSentFanCpu100 = _lastSentFanGpu100 = -1;
                    return HardwareOpResult.Fail(_fanError);
                }
                SaveConfigQuiet();
                if (_sensorHold) return HardwareOpResult.Ok("测温暂不可用，已交给 BIOS，读数恢复后重试", IsSimulationMode);
                if (_fanEngine.Protected) return HardwareOpResult.Ok("策略已保存，当前仍由高温保护接管", IsSimulationMode);
                if (mode == FanControlMode.ManualFixed)
                    return HardwareOpResult.Ok(string.Format("目标 CPU {0} / GPU {1}",
                        p.ManualFanCpu100Rpm == 0 ? "自动" : (p.ManualFanCpu100Rpm*100)+" RPM",
                        p.ManualFanGpu100Rpm == 0 ? "自动" : (p.ManualFanGpu100Rpm*100)+" RPM"), IsSimulationMode);
                return HardwareOpResult.Ok("风扇策略已更新", IsSimulationMode);
            }
        }

        public HardwareOpResult SetBatteryHealthCare(bool enableMaxHealth)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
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
        }

        public HardwareOpResult SetGraphicsMode(GraphicsMode target)
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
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
                if (res.Success) RecordGraphicsModeWrite(target);
                return res;
            }
        }

        internal GraphicsMode ActiveGraphicsMode { get { return _cachedGfxMode; } }
        internal GraphicsMode? PendingGraphicsMode { get { return _pendingGfxMode; } }
        internal void RecordGraphicsModeWrite(GraphicsMode target)
        {
            _pendingGfxMode = target == _cachedGfxMode ? (GraphicsMode?)null : target;
        }

        public HardwareOpResult ApplyLighting()
        {
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                SaveConfigQuiet();
                return _lighting.Apply(_config.Lighting, IsSimulationMode, Latest.WdlLightingEnabled);
            }
        }

        public HardwareOpResult ApplyCurveOptimizer()
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                SaveConfigQuiet();
                return _coManager.ApplyConfig(_config.CurveOptimizer, IsSimulationMode);
            }
        }

        public HardwareOpResult ResetCurveOptimizer()
        {
            if (!Advanced) return AdvancedOnly();
            lock (_commands)
            {
                if (_disposed) return HardwareOpResult.Fail("程序已退出");
                _config.CurveOptimizer.Enabled = false;
                _config.CurveOptimizer.AllCoreOffset = 0;
                for (int i = 0; i < _config.CurveOptimizer.PerCoreOffsets.Length; i++)
                    _config.CurveOptimizer.PerCoreOffsets[i] = 0;
                SaveConfigQuiet();
                return _coManager.ResetToZero(IsSimulationMode);
            }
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
            QueuePreset(_config.Presets[idx].Id);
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

        /// <summary>
        /// 普通模式插拔电：拔电切到节能，插电恢复拔电前的档位。用户在电池下手动换过档位时不再干预。
        /// 返回需要切换到的预设，无需切换时返回 null。
        /// </summary>
        internal static string ResolveStandardPowerPreset(AppConfig cfg, bool online)
        {
            string before = cfg.StandardPresetBeforeBattery;
            bool eco = string.Equals(cfg.ActivePresetId, "eco", StringComparison.OrdinalIgnoreCase);
            cfg.StandardPresetBeforeBattery = null;
            if (!cfg.StandardAutoPowerSwitch) return null;
            if (!online)
            {
                if (eco) return null;
                cfg.StandardPresetBeforeBattery = cfg.ActivePresetId;
                return "eco";
            }
            return eco && !string.IsNullOrEmpty(before) && cfg.FindPreset(before) != null ? before : null;
        }

        private void ApplyStandardPowerPreset(bool online)
        {
            string target = ResolveStandardPowerPreset(_config, online);
            if (target == null) return;
            AppLogger.Info("POWER", (online ? "已接入电源，恢复档位 -> " : "已切换电池，自动切到 -> ") + target);
            HardwareOpResult r = ApplyPreset(target);
            if (!r.Success) RaiseNotice(r.UserMessage, AlertSeverity.Warning);
        }

        private void OnPowerDebounceElapsed(object state)
        {
            lock (_commands)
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
                    if (!Advanced)
                    {
                        ApplyStandardPowerPreset(bt.PowerOnline);
                        return;
                    }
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
        }

        private void OnSuspending()
        {
            if (IsSimulationMode || _disposed) return;
            lock (_commands)
            {
                if (_disposed || _guardFailed) return;
                Interlocked.Increment(ref _resumeEpoch); // 又要休眠：作废仍在重试的唤醒流程
                _resuming=false;
                _suspendedTicks=0;
                _suspended=true;
                _lighting.StopAnimation();
                if (_cleanCreek.IsActive && !StopCleaning().Success)
                {
                    AbortGuard("休眠前除尘未能停止"); return;
                }
                if (_guard.OwnsFan && !ReleaseFan().Success)
                {
                    AbortGuard("休眠前未能恢复 BIOS 控扇"); return;
                }
                _boost=false;
                _lastSentFanCpu100=_lastSentFanGpu100=-1;
                _guard.Pulse();
            }
        }

        private void OnHooksResumed()
        {
            if (IsSimulationMode || _disposed) return;
            int epoch=Interlocked.Increment(ref _resumeEpoch);
            _resuming=true;
            _suspendedTicks=0;
            _suspended=true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string reason=RunResumeAttempts(TryResumeOnce, Thread.Sleep,
                    delegate { return _disposed || _guardFailed || epoch!=Volatile.Read(ref _resumeEpoch); });
                if (reason==null) return;
                lock(_commands)
                {
                    if (_disposed || _guardFailed || epoch!=Volatile.Read(ref _resumeEpoch)) return;
                    AbortGuard(reason);
                }
            });
        }

        internal const int ResumeAttempts=6;
        private const int ResumeDelayMs=2000;
        private const int ResumeTickLimit=45;

        /// <summary>
        /// 唤醒后主板接口、独显驱动和传感器可能晚几秒才就绪，逐次重试；全部失败才返回原因。
        /// 成功或已被取消（再次休眠、退出）时返回 null。
        /// </summary>
        internal static string RunResumeAttempts(Func<bool,string> attempt, Action<int> wait, Func<bool> cancelled)
        {
            string reason=null;
            for (int i=1;i<=ResumeAttempts;i++)
            {
                wait(ResumeDelayMs);
                if (cancelled()) return null;
                reason=attempt(i==ResumeAttempts);
                if (reason==null) return null;
                AppLogger.Info("POWER",string.Format("唤醒恢复第 {0}/{1} 次未就绪：{2}",i,ResumeAttempts,reason));
            }
            return reason;
        }

        private string TryResumeOnce(bool last)
        {
            lock(_commands)
            {
                if (_disposed || _guardFailed || !_resuming) return null;
                try
                {
                    if (!GuardHealthy) return "唤醒后守护进程不可用。";
                    if (!IsSupportedBoard(_sys.ReadEnvironmentConflicts().BoardProduct) || !_wmi.Initialize())
                        return "唤醒后主板或控制通道校验失败。";
                    // 没收到休眠通知时风扇可能仍是手动转速：重试期间先交还 BIOS。
                    if (_guard.OwnsFan) ReleaseFan();
                    _forceWmiRefresh=true;
                    PollCore(false);
                    if (!ValidPreflight(Latest,_freshCpu,_freshGpu)
                        && !(last && CanWaitForGpuSensor(Latest,_freshCpu,_freshGpu,!_guard.OwnsFan,1)))
                        return "唤醒后测温或风扇读数不可用。";
                    _lastSentFanCpu100=_lastSentFanGpu100=-1;
                    _lastFamcAuto=true;
                    _suspendedTicks=0;
                    _resuming=false;
                    _suspended=false;
                    _guard.Arm();
                    PollCore(true);
                    _guard.Pulse();
                    AppLogger.Audit("POWER","唤醒后温控已恢复");
                    if (_config.Lighting.Enabled && _config.Lighting.UseDojoAnimation)
                        _lighting.Apply(_config.Lighting,false,Latest.WdlLightingEnabled);
                    return null;
                }
                catch(Exception ex)
                {
                    // 已恢复温控后的异常（如灯效）交给 1 秒循环处理，不再重试。
                    if (!_resuming) { AppLogger.Warn("POWER","唤醒后部分功能恢复异常",ex.Message); return null; }
                    return "恢复温控失败。" + ex.Message;
                }
            }
        }

        public void SaveConfigQuiet()
        {
            string err;
            if (!Advanced) _storage.MergeStandard(_config);
            if (_isolated) { ConfigStore.Sanitize(_storage); return; }
            if (!ConfigStore.Save(_storage, out err, IsSimulationMode))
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
            if (IsSimulationMode && !title.StartsWith("[模拟]")) title="[模拟] "+title;
            Action<string, string> h = OsdTriggered;
            if (h != null) { try { h(title, subtitle); } catch { } }
        }

        /// <summary>
        /// Clean shutdown disarms the companion only after a successful return to firmware control.
        /// </summary>
        public void RestoreSafeHardwareState()
        {
            try { _lighting.Dispose(); } catch { }
            try { _cpuLimit.Release(); } catch (Exception ex) { AppLogger.Warn("SAFE_EXIT","恢复 CPU 功耗墙出现异常",ex.Message); }
            bool safe=true;
            try
            {
                if (_cleanCreek.IsActive) safe=StopCleaning().Success;
                if (!_fanReleasedForRestart && _liveReady && _guard!=null && !_guard.Tripped)
                {
                    var released=ReleaseFan();
                    safe &= released.Success;
                    if (released.Success) AppLogger.Audit("SAFE_EXIT","固件接受自动风扇恢复请求");
                    else AppLogger.Warn("SAFE_EXIT",released.UserMessage);
                }
            }
            catch(Exception ex) { safe=false; AppLogger.Warn("SAFE_EXIT","恢复请求出现异常",ex.Message); }
            if (!safe && _guard!=null) _guard.Rescue();

            try { if (Advanced && _liveReady) _coManager.OnCleanShutdown(); } catch { }
            _config.WinLockEnabled = false;
            try { _hooks.SetWinKeyLock(false); } catch { }
            try { _procOpt.Dispose(); } catch { }
            try { _localApi.Dispose(); } catch { }
        }

        public void Dispose()
        {
            lock (_commands)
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
                if (_guard!=null) _guard.Dispose();
            }
        }
    }
}
