using System;
using System.Collections.Generic;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    public class HardwareOpResult
    {
        public bool Success { get; set; }
        public bool WasSimulated { get; set; }
        public string UserMessage { get; set; }
        public string RawErrorContext { get; set; }
        /// <summary>固件拒绝目标档位并已回退到 L2 平衡；此时调用方不得按目标档位下发功耗策略。</summary>
        public bool ThermalModeFellBack { get; set; }
        /// <summary>本次操作实际生效的热策略档位字节（wire byte）；0 表示未涉及档位写入。</summary>
        public byte AppliedThermalModeByte { get; set; }

        public static HardwareOpResult Ok(string msg, bool simulated = false)
        {
            return new HardwareOpResult { Success = true, WasSimulated = simulated, UserMessage = msg };
        }

        public static HardwareOpResult Fail(string userMsg, string rawContext = null)
        {
            return new HardwareOpResult { Success = false, UserMessage = userMsg, RawErrorContext = rawContext };
        }
    }

    /// <summary>
    /// 硬件通道熔断器：防止连续异常触发自动重试风暴冲击 EC / SMU / WMI。
    /// 连续失败 3 次即熔断并进入退避冷却（15s -> 30s -> 60s），允许冷却后单次试探恢复。
    /// </summary>
    public class ChannelCircuitBreaker
    {
        private readonly string _channelName;
        private readonly int _failureThreshold;
        private readonly object _lock = new object();

        private int _consecutiveFailures;
        private int _tripCount;
        private DateTime _openUntilUtc = DateTime.MinValue;
        private string _lastError = "";

        public ChannelCircuitBreaker(string channelName, int failureThreshold = 3)
        {
            _channelName = channelName;
            _failureThreshold = Math.Max(1, failureThreshold);
        }

        public string ChannelName { get { return _channelName; } }
        public string LastError { get { lock (_lock) { return _lastError; } } }
        public int ConsecutiveFailures { get { lock (_lock) { return _consecutiveFailures; } } }

        public ChannelHealth GetHealth(bool simulated, bool available)
        {
            if (simulated) return ChannelHealth.Simulated;
            if (!available) return ChannelHealth.Unavailable;
            lock (_lock)
            {
                if (DateTime.UtcNow < _openUntilUtc) return ChannelHealth.CircuitOpen;
                if (_consecutiveFailures > 0) return ChannelHealth.Degraded;
                return ChannelHealth.Healthy;
            }
        }

        public bool AllowAttempt(out string blockedReason)
        {
            blockedReason = null;
            lock (_lock)
            {
                DateTime now = DateTime.UtcNow;
                if (now < _openUntilUtc)
                {
                    int rem = (int)Math.Ceiling((_openUntilUtc - now).TotalSeconds);
                    blockedReason = string.Format("通道 {0} 已触发熔断保护，{1} 秒后自动试探恢复（上次错误：{2}）",
                        _channelName, Math.Max(1, rem), _lastError);
                    return false;
                }
                return true;
            }
        }

        public void RecordSuccess()
        {
            lock (_lock)
            {
                if (_consecutiveFailures > 0 || _tripCount > 0)
                {
                    AppLogger.Info("BREAKER", string.Format("通道 {0} 已恢复正常", _channelName));
                }
                _consecutiveFailures = 0;
                _tripCount = 0;
                _openUntilUtc = DateTime.MinValue;
                _lastError = "";
            }
        }

        public void RecordFailure(string errorContext)
        {
            lock (_lock)
            {
                _consecutiveFailures++;
                _lastError = errorContext ?? "未知错误";
                if (_consecutiveFailures >= _failureThreshold)
                {
                    _tripCount++;
                    int cooldownSec = _tripCount == 1 ? 15 : (_tripCount == 2 ? 30 : 60);
                    _openUntilUtc = DateTime.UtcNow.AddSeconds(cooldownSec);
                    AppLogger.Warn("BREAKER",
                        string.Format("通道 {0} 连续失败 {1} 次，触发防风暴熔断 ({2}s 冷却)", _channelName, _consecutiveFailures, cooldownSec),
                        _lastError);
                }
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                _consecutiveFailures = 0;
                _tripCount = 0;
                _openUntilUtc = DateTime.MinValue;
                _lastError = "";
            }
        }
    }

    /// <summary>
    /// 8F06 硬件安全总闸：所有写入参数在触达底层驱动前必须经过此处强校验与钳位。
    /// </summary>
    public static class SafetyGuard
    {
        public static bool ValidatePowerLimits(int pl1W, int pl2W, int tppW,
            out int safePl1, out int safePl2, out int safeTpp, out string warning)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            int pl1Min = bp != null ? bp.Pl1MinW : HardwareConstants.Pl1MinW;
            int pl1Max = bp != null ? bp.Pl1MaxW : HardwareConstants.Pl1MaxW;
            int pl2Max = bp != null ? bp.Pl2MaxW : HardwareConstants.Pl2MaxW;
            int tppMin = bp != null ? bp.TppMinW : HardwareConstants.TppMinW;
            int tppMax = bp != null ? bp.TppMaxW : HardwareConstants.TppMaxW;

            List<string> notes = new List<string>();
            safePl1 = Clamp(pl1W, pl1Min, pl1Max);
            if (safePl1 != pl1W) notes.Add(string.Format("PL1({0}W) 超界已钳位至 {1}W", pl1W, safePl1));

            safePl2 = Clamp(pl2W, safePl1, pl2Max);
            if (safePl2 != pl2W) notes.Add(string.Format("PL2({0}W) 已调整至 {1}W (需 >= PL1 且 <= {2}W)", pl2W, safePl2, pl2Max));

            safeTpp = Clamp(tppW, tppMin, tppMax);
            if (safeTpp != tppW) notes.Add(string.Format("TPP({0}W) 超界已钳位至 {1}W", tppW, safeTpp));

            // 严禁将 0xFF 哨兵当作数值下发
            if (safePl1 == 0xFF || safePl2 == 0xFF || safeTpp == 0xFF)
            {
                warning = "拒绝下发保留哨兵值 0xFF";
                return false;
            }
            warning = notes.Count > 0 ? string.Join("；", notes.ToArray()) : null;
            return true;
        }

        public static bool ValidateFanTarget(int cpu100, int gpu100,
            out byte safeCpu, out byte safeGpu, out string warning)
        {
            List<string> notes = new List<string>();
            int c = NormalizeFan(cpu100, "CPU", notes);
            int g = NormalizeFan(gpu100, "GPU", notes);
            safeCpu = (byte)c;
            safeGpu = (byte)g;
            warning = notes.Count > 0 ? string.Join("；", notes.ToArray()) : null;
            return true;
        }

        private static int NormalizeFan(int raw, string label, List<string> notes)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            int minSpd = bp != null ? bp.FanMinNonZero100Rpm : HardwareConstants.FanMinNonZero100Rpm;
            int maxSpd = bp != null ? bp.FanMaxSafe100Rpm : HardwareConstants.FanMaxSafe100Rpm;
            string boardId = bp != null ? bp.BoardId : HardwareConstants.ExpectedBoardId;

            if (raw <= 0)
            {
                if (raw < 0) notes.Add(string.Format("{0} 风扇负值({1})已拦截并归零自动", label, raw));
                return 0;
            }
            if (raw < minSpd)
            {
                notes.Add(string.Format("{0} 风扇({1}00 RPM)低于 {2} 安全起转下限，已提升至 {3}00 RPM",
                    label, raw, boardId, minSpd));
                return minSpd;
            }
            if (raw > maxSpd)
            {
                notes.Add(string.Format("{0} 风扇({1}00 RPM)超出 {2} 上限，已钳位至 {3}00 RPM",
                    label, raw, boardId, maxSpd));
                return maxSpd;
            }
            return raw;
        }

        public static bool ValidateCppc(int minPerf, int maxPerf, int epp,
            out byte safeMin, out byte safeMax, out byte safeEpp, out string warning)
        {
            List<string> notes = new List<string>();
            int mi = Clamp(minPerf, HardwareConstants.CppcLowestPerf, HardwareConstants.CppcHighestPerf);
            int ma = Clamp(maxPerf, mi, HardwareConstants.CppcHighestPerf);
            int ep = Clamp(epp, 0, 255);

            if (mi != minPerf) notes.Add(string.Format("CPPC MinPerf({0})→{1}", minPerf, mi));
            if (ma != maxPerf) notes.Add(string.Format("CPPC MaxPerf({0})→{1}", maxPerf, ma));
            if (ep != epp) notes.Add(string.Format("CPPC EPP({0})→{1}", epp, ep));

            safeMin = (byte)mi;
            safeMax = (byte)ma;
            safeEpp = (byte)ep;
            warning = notes.Count > 0 ? string.Join("；", notes.ToArray()) : null;
            return true;
        }

        public static bool ValidateGpuOffsets(int coreMhz, int memMhz,
            out int safeCore, out int safeMem, out string warning)
        {
            List<string> notes = new List<string>();
            safeCore = Clamp(coreMhz, HardwareConstants.GpuCoreOcMinMhz, HardwareConstants.GpuCoreOcMaxMhz);
            safeMem = Clamp(memMhz, HardwareConstants.GpuMemOcMinMhz, HardwareConstants.GpuMemOcMaxMhz);
            if (safeCore != coreMhz) notes.Add(string.Format("GPU 核心偏移({0}MHz)已钳位至 {1}MHz", coreMhz, safeCore));
            if (safeMem != memMhz) notes.Add(string.Format("GPU 显存偏移({0}MHz)已钳位至 {1}MHz", memMhz, safeMem));
            warning = notes.Count > 0 ? string.Join("；", notes.ToArray()) : null;
            return true;
        }

        public static bool ValidateCurveOptimizer(int offset, out int safeOffset, out bool requiresExtraConfirm, out string warning)
        {
            safeOffset = Clamp(offset, HardwareConstants.CoMinSafeOffset, HardwareConstants.CoMaxSafeOffset);
            requiresExtraConfirm = (safeOffset < HardwareConstants.CoWarnThreshold);
            if (safeOffset != offset)
            {
                warning = string.Format("CO 偏移({0})超出安全区间 [{1}, {2}]，已强制钳位至 {3}",
                    offset, HardwareConstants.CoMinSafeOffset, HardwareConstants.CoMaxSafeOffset, safeOffset);
            }
            else
            {
                warning = null;
            }
            return true;
        }

        public static bool ValidateThermalMode(byte modeByte)
        {
            return modeByte == (byte)ThermalMode.Balanced_L2
                || modeByte == (byte)ThermalMode.Performance_L7
                || modeByte == (byte)ThermalMode.Unleashed_L8;
        }

        public static bool ValidateGraphicsModeTarget(GraphicsMode mode, out string error)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            if (mode == GraphicsMode.Hybrid || mode == GraphicsMode.Discrete || mode == GraphicsMode.UmaOnly)
            {
                error = null;
                return true;
            }
            if (mode == GraphicsMode.Optimus_UnsupportedOn8F06 && bp != null && bp.SupportsAdvancedOptimus)
            {
                error = null;
                return true;
            }
            string boardId = bp != null ? bp.BoardId : HardwareConstants.ExpectedBoardId;
            error = boardId + " BIOS 仅支持 Hybrid(0)、Discrete(1) 与 UMAMode(3)，不支持 Advanced Optimus(2) 热切换";
            return false;
        }

        public static bool HasFreshTemperatures(TelemetrySnapshot snap)
        {
            if (snap == null) return false;
            double age = (DateTime.Now - snap.Timestamp).TotalSeconds;
            return age >= -1 && age <= 5 && snap.CpuTempC > 0 && snap.IrTempC > 0
                && (snap.GpuAvailable ? snap.GpuTempC > 0 : snap.CurrentGraphicsMode == GraphicsMode.UmaOnly);
        }

        public static bool CheckCleanCreekPreconditions(TelemetrySnapshot snap, out List<string> failures)
        {
            failures = new List<string>();
            BoardProfile bp = BoardProfileRegistry.Active;
            if (bp != null && !bp.CleanCreekWriteAllowed)
            {
                failures.Add(string.Format("{0} 逆转除尘写入参数尚未完成实机验证，当前版本已锁定禁止写入", bp.BoardId));
                return false;
            }
            if (snap == null)
            {
                failures.Add("未获取到实时遥测数据");
                return false;
            }
            if (!HasFreshTemperatures(snap))
                failures.Add("等待最新有效的 CPU、GPU 与机身温度");
            if (snap.ThermalOverrideActive) failures.Add("高温保护尚未解除");
            if (!snap.PowerOnline)
                failures.Add("需连接交流电源适配器（当前为电池供电）");
            if (snap.CpuTempC >= HardwareConstants.CleanCreekMaxCpuTempC)
                failures.Add(string.Format("CPU 温度过高（当前 {0}°C，需 < {1}°C）", snap.CpuTempC, HardwareConstants.CleanCreekMaxCpuTempC));
            if (snap.GpuAvailable && snap.GpuTempC >= HardwareConstants.CleanCreekMaxGpuTempC)
                failures.Add(string.Format("GPU 温度过高（当前 {0}°C，需 < {1}°C）", snap.GpuTempC, HardwareConstants.CleanCreekMaxGpuTempC));
            if (snap.IrTempC >= HardwareConstants.CleanCreekMaxIrTempC)
                failures.Add(string.Format("机身 IR 温度过高（当前 {0}°C，需 < {1}°C）", snap.IrTempC, HardwareConstants.CleanCreekMaxIrTempC));
            if (snap.CleanCreekActive)
                failures.Add("逆转除尘正在进行中");
            return failures.Count == 0;
        }

        public static uint EncodeSmuCoValue(int offset)
        {
            int safe = Clamp(offset, HardwareConstants.CoMinSafeOffset, HardwareConstants.CoMaxSafeOffset);
            if (safe < 0) return (uint)(0x100000 - (-safe));
            return (uint)safe;
        }

        public static uint EncodePerCoreSmuCoArg(int physicalCoreIndex, int offset)
        {
            int core = Clamp(physicalCoreIndex, 0, HardwareConstants.MaxPhysicalCores - 1);
            int ccd = core / 8;
            int coreInCcd = core % 8;
            uint encodedVal = EncodeSmuCoValue(offset) & 0xFFFFFu;
            return ((uint)((ccd << 8) | coreInCcd) << 20) | encodedVal;
        }

        public static byte MapBrightnessPctToWmiByte(int pct)
        {
            int p = Clamp(pct, 0, 100);
            if (p == 0) return 0x64;
            if (p >= 100) return 0xE4;
            return (byte)(100 + (p * 128 / 100));
        }

        private static int Clamp(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
