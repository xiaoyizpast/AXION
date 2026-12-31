using System;
using System.Runtime.InteropServices;
using System.Text;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    public class NvmlGpuTelemetry
    {
        public string Name { get; set; }
        public int TempC { get; set; }
        public double PowerWatts { get; set; }
        public int EnforcedLimitW { get; set; }
        public int DefaultLimitW { get; set; }
        public int MaxLimitW { get; set; }
        public int CoreClockMhz { get; set; }
        public int MemClockMhz { get; set; }
        public int GpuUtilPct { get; set; }
        public int MemUtilPct { get; set; }
        public int PState { get; set; }
        public int CoreOffsetMhz { get; set; }
        public int MemOffsetMhz { get; set; }
    }

    /// <summary>
    /// 原生 nvml.dll (Driver 621.01 / NVML v12) P/Invoke 封装。
    /// 零子进程开销读取 NVIDIA 独显全量遥测，并通过 nvmlDeviceGet/SetClockOffsets 实现安全区间频率偏移。
    /// </summary>
    public class NvmlGpuClient : IDisposable
    {
        private const string Dll = "nvml.dll";
        private const int NVML_SUCCESS = 0;
        private const uint NVML_CLOCK_GRAPHICS = 0;
        private const uint NVML_CLOCK_MEM = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint gpu;
            public uint memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlClockOffset
        {
            public uint version;
            public uint type;
            public uint pstate;
            public int clockOffsetMHz;
            public int minClockOffsetMHz;
            public int maxClockOffsetMHz;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlInit_v2();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlShutdown();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetCount_v2(out uint count);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint idx, out IntPtr dev);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll, CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetTemperature(IntPtr dev, uint sensor, out uint temp);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr dev, out uint mw);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr dev, out uint mw);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr dev, out uint minMw, out uint maxMw);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetClockInfo(IntPtr dev, uint clockType, out uint mhz);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvmlUtilization util);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetPerformanceState(IntPtr dev, out uint pstate);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceGetClockOffsets(IntPtr dev, ref NvmlClockOffset info);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceSetClockOffsets(IntPtr dev, ref NvmlClockOffset info);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceSetGpuLockedClocks(IntPtr dev, uint minGpuClockMHz, uint maxGpuClockMHz);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport(Dll)] private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr dev);

        private readonly object _lock = new object();
        private readonly ChannelCircuitBreaker _breaker = new ChannelCircuitBreaker("NVIDIA_NVML", 3);
        private bool _inited;
        private IntPtr _device = IntPtr.Zero;
        private string _gpuName = HardwareConstants.GpuModelHint;
        private uint _clockOffsetStructVersion;
        private DateTime _nextReconnectUtc = DateTime.MinValue;
        private bool _initFailureLogged;
        private const double ReconnectIntervalSec = 5;

        public ChannelCircuitBreaker Breaker { get { return _breaker; } }
        public bool IsAvailable { get { lock (_lock) { return _inited && _device != IntPtr.Zero; } } }
        public string GpuName { get { lock (_lock) { return _gpuName; } } }

        public bool Initialize()
        {
            lock (_lock)
            {
                try
                {
                    _clockOffsetStructVersion = (uint)(Marshal.SizeOf(typeof(NvmlClockOffset)) | (1 << 24));
                    CloseSession();
                    int rc = nvmlInit_v2();
                    if (rc != NVML_SUCCESS)
                        return InitFailed("nvmlInit_v2 失败，可能处于纯核显模式或无 NVIDIA 驱动", "rc=" + rc);
                    _inited = true;
                    uint count;
                    rc = nvmlDeviceGetCount_v2(out count);
                    if (rc != NVML_SUCCESS || count == 0)
                        return InitFailed("未检测到可用 NVIDIA 独显", "rc=" + rc);
                    rc = nvmlDeviceGetHandleByIndex_v2(0, out _device);
                    if (rc != NVML_SUCCESS || _device == IntPtr.Zero)
                        return InitFailed("无法打开 NVIDIA 独显", "rc=" + rc);

                    StringBuilder sb = new StringBuilder(128);
                    if (nvmlDeviceGetName(_device, sb, (uint)sb.Capacity) == NVML_SUCCESS)
                        _gpuName = sb.ToString();

                    _breaker.RecordSuccess();
                    _initFailureLogged = false;
                    AppLogger.Info("NVML", "NVML 初始化成功: " + _gpuName);
                    return true;
                }
                catch (Exception ex)
                {
                    return InitFailed("NVML 初始化异常", ex.Message);
                }
            }
        }

        // 同一次失联只记一条日志，避免纯核显模式下每次重试都写盘
        private bool InitFailed(string message, string detail)
        {
            CloseSession();
            if (!_initFailureLogged) AppLogger.Warn("NVML", message, detail);
            _initFailureLogged = true;
            return false;
        }

        private void CloseSession()
        {
            if (_inited) { try { nvmlShutdown(); } catch { } }
            _inited = false;
            _device = IntPtr.Zero;
        }

        private bool EnsureDevice()
        {
            if (_device != IntPtr.Zero) return true;
            if (DateTime.UtcNow < _nextReconnectUtc) return false;
            if (Initialize()) return true;
            _nextReconnectUtc = DateTime.UtcNow.AddSeconds(ReconnectIntervalSec);
            return false;
        }

        /// <summary>
        /// 温度是温控必需项：读不到就不能报告“独显可用”。驱动更新或 GPU 重置会使旧句柄失效，立即重建一次再读。
        /// </summary>
        private bool TryReadTemperature(out uint temp)
        {
            temp = 0;
            if (!EnsureDevice()) return false;
            int rc = nvmlDeviceGetTemperature(_device, 0, out temp);
            if (rc == NVML_SUCCESS && temp > 0) return true;

            AppLogger.Warn("NVML", "独显温度读取失败，正在重建 NVML 会话", "rc=" + rc);
            CloseSession();
            if (EnsureDevice())
            {
                rc = nvmlDeviceGetTemperature(_device, 0, out temp);
                if (rc == NVML_SUCCESS && temp > 0) return true;
                CloseSession();
                _nextReconnectUtc = DateTime.UtcNow.AddSeconds(ReconnectIntervalSec);
            }
            _breaker.RecordFailure("nvmlDeviceGetTemperature rc=" + rc);
            return false;
        }

        public bool TryReadTelemetry(out NvmlGpuTelemetry t)
        {
            t = new NvmlGpuTelemetry { Name = _gpuName };
            string blocked;
            if (!_breaker.AllowAttempt(out blocked)) return false;

            lock (_lock)
            {
                try
                {
                    uint temp, mw, enf, defL, minL, maxL, grClk, memClk, ps;
                    if (!TryReadTemperature(out temp)) return false;
                    t.TempC = (int)temp;
                    t.Name = _gpuName;
                    NvmlUtilization util;

                    if (nvmlDeviceGetPowerUsage(_device, out mw) == NVML_SUCCESS) t.PowerWatts = Math.Round(mw / 1000.0, 1);
                    if (nvmlDeviceGetEnforcedPowerLimit(_device, out enf) == NVML_SUCCESS) t.EnforcedLimitW = (int)Math.Round(enf / 1000.0);
                    if (nvmlDeviceGetPowerManagementDefaultLimit(_device, out defL) == NVML_SUCCESS) t.DefaultLimitW = (int)Math.Round(defL / 1000.0);
                    if (nvmlDeviceGetPowerManagementLimitConstraints(_device, out minL, out maxL) == NVML_SUCCESS) t.MaxLimitW = (int)Math.Round(maxL / 1000.0);
                    if (nvmlDeviceGetClockInfo(_device, NVML_CLOCK_GRAPHICS, out grClk) == NVML_SUCCESS) t.CoreClockMhz = (int)grClk;
                    if (nvmlDeviceGetClockInfo(_device, NVML_CLOCK_MEM, out memClk) == NVML_SUCCESS) t.MemClockMhz = (int)memClk;
                    if (nvmlDeviceGetUtilizationRates(_device, out util) == NVML_SUCCESS)
                    {
                        t.GpuUtilPct = (int)util.gpu;
                        t.MemUtilPct = (int)util.memory;
                    }
                    if (nvmlDeviceGetPerformanceState(_device, out ps) == NVML_SUCCESS) t.PState = (int)ps;

                    NvmlClockOffset co = new NvmlClockOffset { version = _clockOffsetStructVersion, type = NVML_CLOCK_GRAPHICS, pstate = 0 };
                    if (nvmlDeviceGetClockOffsets(_device, ref co) == NVML_SUCCESS) t.CoreOffsetMhz = co.clockOffsetMHz;

                    NvmlClockOffset mo = new NvmlClockOffset { version = _clockOffsetStructVersion, type = NVML_CLOCK_MEM, pstate = 0 };
                    if (nvmlDeviceGetClockOffsets(_device, ref mo) == NVML_SUCCESS) t.MemOffsetMhz = mo.clockOffsetMHz;

                    _breaker.RecordSuccess();
                    return true;
                }
                catch (Exception ex)
                {
                    _breaker.RecordFailure(ex.Message);
                    return false;
                }
            }
        }

        public HardwareOpResult SetClockOffsets(int coreMhz, int memMhz)
        {
            string blocked;
            if (!_breaker.AllowAttempt(out blocked))
                return HardwareOpResult.Fail(blocked);

            int safeCore, safeMem;
            string warn;
            SafetyGuard.ValidateGpuOffsets(coreMhz, memMhz, out safeCore, out safeMem, out warn);
            if (!string.IsNullOrEmpty(warn)) AppLogger.Warn("SAFETY", warn);

            lock (_lock)
            {
                if (_device == IntPtr.Zero && !Initialize())
                    return HardwareOpResult.Fail("未检测到可用 NVIDIA 独显（纯核显模式不支持 GPU 超频）");
                try
                {
                    NvmlClockOffset co = new NvmlClockOffset
                    {
                        version = _clockOffsetStructVersion,
                        type = NVML_CLOCK_GRAPHICS,
                        pstate = 0,
                        clockOffsetMHz = safeCore
                    };
                    int rc1 = nvmlDeviceSetClockOffsets(_device, ref co);

                    NvmlClockOffset mo = new NvmlClockOffset
                    {
                        version = _clockOffsetStructVersion,
                        type = NVML_CLOCK_MEM,
                        pstate = 0,
                        clockOffsetMHz = safeMem
                    };
                    int rc2 = nvmlDeviceSetClockOffsets(_device, ref mo);

                    if (rc1 == NVML_SUCCESS && rc2 == NVML_SUCCESS)
                    {
                        _breaker.RecordSuccess();
                        AppLogger.Audit("NVML", string.Format("{0} 频率偏移已生效: Core {1:+#;-#;0} MHz, Mem {2:+#;-#;0} MHz",
                            HardwareConstants.FormatShortGpuName(_gpuName), safeCore, safeMem));
                        return HardwareOpResult.Ok(string.Format("GPU 超频已应用: 核心 {0:+#;-#;0} MHz / 显存 {1:+#;-#;0} MHz", safeCore, safeMem));
                    }

                    string raw = string.Format("nvmlDeviceSetClockOffsets rcCore={0}, rcMem={1}", rc1, rc2);
                    if (rc1 == 4 || rc2 == 4)
                        return HardwareOpResult.Fail("修改 GPU 频率偏移需要管理员权限 (NVML_ERROR_NO_PERMISSION)", raw);
                    _breaker.RecordFailure(raw);
                    return HardwareOpResult.Fail("设置 " + HardwareConstants.FormatShortGpuName(_gpuName) + " 频率偏移失败", raw);
                }
                catch (Exception ex)
                {
                    _breaker.RecordFailure(ex.Message);
                    return HardwareOpResult.Fail("调用 NVML 超频接口异常", ex.Message);
                }
            }
        }

        public HardwareOpResult SetGpuClockLimit(int maxMhz)
        {
            string blocked;
            if (!_breaker.AllowAttempt(out blocked))
                return HardwareOpResult.Fail(blocked);

            lock (_lock)
            {
                if (_device == IntPtr.Zero && !Initialize())
                    return HardwareOpResult.Fail("未检测到可用 NVIDIA 独显");
                try
                {
                    int rc;
                    if (maxMhz <= 0)
                    {
                        rc = nvmlDeviceResetGpuLockedClocks(_device);
                        if (rc == NVML_SUCCESS)
                        {
                            _breaker.RecordSuccess();
                            AppLogger.Audit("NVML", string.Format("已还原 {0} 频率上限（无限制）", HardwareConstants.FormatShortGpuName(_gpuName)));
                            return HardwareOpResult.Ok("已还原 GPU 频率上限（无限制）");
                        }
                    }
                    else
                    {
                        int clamped = Math.Max(900, Math.Min(2700, maxMhz));
                        rc = nvmlDeviceSetGpuLockedClocks(_device, 210, (uint)clamped);
                        if (rc == NVML_SUCCESS)
                        {
                            _breaker.RecordSuccess();
                            AppLogger.Audit("NVML", string.Format("{0} 频率上限已锁至 {1} MHz", HardwareConstants.FormatShortGpuName(_gpuName), clamped));
                            return HardwareOpResult.Ok(string.Format("GPU 频率上限已限制为 {0} MHz", clamped));
                        }
                    }
                    if (rc == 4)
                        return HardwareOpResult.Fail("修改 GPU 频率限制需要管理员权限", "NVML_ERROR_NO_PERMISSION");
                    return HardwareOpResult.Fail("设置 GPU 频率上限失败", "rc=" + rc);
                }
                catch (Exception ex)
                {
                    return HardwareOpResult.Fail("调用 NVML 锁频接口异常", ex.Message);
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                CloseSession();
            }
        }
    }
}
