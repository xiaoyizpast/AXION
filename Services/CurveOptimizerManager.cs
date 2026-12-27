using System;
using AXION.Hardware;
using AXION.Models;

namespace AXION.Services
{
    /// <summary>
    /// 9955HX Fire Range 易失性 SMU Curve Optimizer 状态机与崩溃防翻车看门狗：
    ///   - 严格只走 PawnIO RyzenSMU 易失邮箱 (MP1 0x36/0x35 + PSMU 0x07/0x06)，重启自动清零；
    ///   - 绝不写 SSD9_AOD (AMD_ACPI) 持久化 CMOS；
    ///   - 启动时检查 co_watchdog.json：若上次非零降压期间未正常退出（疑似 BSOD/异常断电），
    ///     自动跳过启动降压并置 CrashGuardTripped 提醒用户调小负压幅度！
    /// </summary>
    public class CurveOptimizerManager
    {
        private readonly PawnIoHal _pawnIo;
        private CoWatchdogState _watchdog;

        public bool CrashGuardTripped { get; private set; }
        public int ActiveAllCoreOffset { get; private set; }
        public bool IsActive { get; private set; }

        private readonly bool _isolated;

        public CurveOptimizerManager(PawnIoHal pawnIo, bool isolated = false)
        {
            _pawnIo = pawnIo;
            _isolated = isolated;
            _watchdog = isolated ? new CoWatchdogState() : ConfigStore.LoadCoWatchdog();
            if (_watchdog.PendingActive)
            {
                CrashGuardTripped = true;
                _watchdog.ConsecutiveCrashCount++;
                _watchdog.PendingActive = false;
                _watchdog.LastNote = "检测到上次降压会话异常中断，已触发防翻车保护自动跳过启动降压";
                if (!_isolated) ConfigStore.SaveCoWatchdog(_watchdog);
                AppLogger.Warn("SMU_CO", _watchdog.LastNote, "consecutiveCrash=" + _watchdog.ConsecutiveCrashCount);
            }
        }

        public void ClearCrashGuardFlag()
        {
            CrashGuardTripped = false;
            _watchdog.ConsecutiveCrashCount = 0;
            _watchdog.PendingActive = false;
            _watchdog.LastNote = "用户已手动清除崩溃护栏状态";
            if (!_isolated) ConfigStore.SaveCoWatchdog(_watchdog);
        }

        public HardwareOpResult ApplyStartupIfAllowed(CurveOptimizerConfig cfg, bool simulated)
        {
            if (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCurveOptimizer)
                return HardwareOpResult.Ok("当前平台不使用 AMD Curve Optimizer", simulated);
            if (cfg == null || !cfg.Enabled || !cfg.ApplyOnStartup)
                return HardwareOpResult.Ok("开机自动 CO 未启用（安全默认）", simulated);

            if (CrashGuardTripped)
            {
                return HardwareOpResult.Fail("上次降压期间系统异常中断，崩溃看门狗已拦截自动应用，请降低负压后手动应用");
            }
            return ApplyConfig(cfg, simulated);
        }

        public HardwareOpResult ApplyConfig(CurveOptimizerConfig cfg, bool simulated)
        {
            if (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCurveOptimizer)
                return HardwareOpResult.Fail("当前 Intel 平台不支持 AMD Curve Optimizer (SMU 降压)");
            if (cfg == null) return HardwareOpResult.Fail("CO 配置为空");

            if (!cfg.Enabled)
            {
                return ResetToZero(simulated);
            }

            if (simulated)
            {
                ActiveAllCoreOffset = cfg.PerCoreMode ? ComputeAverageOffset(cfg.PerCoreOffsets) : cfg.AllCoreOffset;
                IsActive = (ActiveAllCoreOffset != 0 || cfg.PerCoreMode);
                AppLogger.Audit("SMU_CO", string.Format("[模拟模式] 已应用 CO (PerCore={0}, AllCore={1})", cfg.PerCoreMode, cfg.AllCoreOffset));
                return HardwareOpResult.Ok(string.Format("[模拟] 9955HX CO 已应用 ({0})",
                    cfg.PerCoreMode ? "双 CCD 16 核分核模式" : ("全核 " + cfg.AllCoreOffset)), true);
            }

            // 写入看门狗标志：若接下来发生蓝屏，下次启动会自动拦截
            MarkWatchdogPending(true, "正在应用 9955HX 易失性 CO");

            if (!cfg.PerCoreMode)
            {
                HardwareOpResult r = _pawnIo.SetAllCoreCo(cfg.AllCoreOffset);
                if (r.Success)
                {
                    ActiveAllCoreOffset = cfg.AllCoreOffset;
                    IsActive = (cfg.AllCoreOffset != 0);
                    if (!IsActive) MarkWatchdogPending(false, "全核 CO 已归零");
                }
                else
                {
                    MarkWatchdogPending(false, "应用全核 CO 失败");
                }
                return r;
            }
            else
            {
                int okCount = 0;
                string lastErr = null;
                for (int core = 0; core < HardwareConstants.MaxPhysicalCores; core++)
                {
                    int off = (cfg.PerCoreOffsets != null && core < cfg.PerCoreOffsets.Length) ? cfg.PerCoreOffsets[core] : 0;
                    HardwareOpResult r = _pawnIo.SetPerCoreCo(core, off);
                    if (r.Success) okCount++;
                    else lastErr = r.RawErrorContext ?? r.UserMessage;
                }
                if (okCount == HardwareConstants.MaxPhysicalCores)
                {
                    ActiveAllCoreOffset = ComputeAverageOffset(cfg.PerCoreOffsets);
                    IsActive = true;
                    AppLogger.Audit("SMU_CO", string.Format("双 CCD 16 核分核 CO 全部写入成功 (均偏移 {0})", ActiveAllCoreOffset));
                    return HardwareOpResult.Ok(string.Format("双 CCD 16 核分核 CO 已生效（平均 {0}）", ActiveAllCoreOffset));
                }
                MarkWatchdogPending(okCount > 0, "分核 CO 部分失败");
                return HardwareOpResult.Fail(string.Format("分核 CO 仅 {0}/16 核成功", okCount), lastErr);
            }
        }

        public HardwareOpResult ResetToZero(bool simulated)
        {
            if (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCurveOptimizer)
            {
                ActiveAllCoreOffset = 0;
                IsActive = false;
                return HardwareOpResult.Ok("当前平台不使用 AMD Curve Optimizer", simulated);
            }
            if (simulated)
            {
                ActiveAllCoreOffset = 0;
                IsActive = false;
                return HardwareOpResult.Ok("[模拟] 全核 CO 已归零复位", true);
            }
            HardwareOpResult r = _pawnIo.SetAllCoreCo(0);
            if (r.Success)
            {
                ActiveAllCoreOffset = 0;
                IsActive = false;
                MarkWatchdogPending(false, "CO 已归零复位");
            }
            return r;
        }

        public void OnCleanShutdown()
        {
            MarkWatchdogPending(false, "应用正常退出");
        }

        private void MarkWatchdogPending(bool pending, string note)
        {
            _watchdog.PendingActive = pending;
            _watchdog.LastAppliedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            _watchdog.LastNote = note;
            if (!_isolated) ConfigStore.SaveCoWatchdog(_watchdog);
        }

        private static int ComputeAverageOffset(int[] arr)
        {
            if (arr == null || arr.Length == 0) return 0;
            int sum = 0;
            for (int i = 0; i < arr.Length; i++) sum += arr[i];
            return sum / arr.Length;
        }
    }
}
