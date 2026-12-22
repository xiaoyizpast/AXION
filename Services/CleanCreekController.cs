using System;
using System.Collections.Generic;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    /// <summary>
    /// 8F06 CleanCreek 30 秒双扇逆转除尘控制器。
    /// 严格执行官方 5 项安全前置检查（交流电、CPU <65°C、GPU <80°C、IR <45°C、未运行中），
    /// 除尘期间若温度陡升 (>=75°C) 或拔电则自动急停并恢复自动控扇。
    /// </summary>
    public class CleanCreekController
    {
        private readonly HpBiosWmiClient _wmi;
        private readonly object _lock = new object();

        private bool _active;
        private DateTime _endUtc;
        private bool _simulated;

        public bool IsActive { get { lock (_lock) { return _active; } } }

        public int RemainingSeconds
        {
            get
            {
                lock (_lock)
                {
                    if (!_active) return 0;
                    int rem = (int)Math.Ceiling((_endUtc - DateTime.UtcNow).TotalSeconds);
                    return Math.Max(0, rem);
                }
            }
        }

        public CleanCreekController(HpBiosWmiClient wmi)
        {
            _wmi = wmi;
        }

        public HardwareOpResult Start(TelemetrySnapshot snap, bool simulated)
        {
            List<string> failures;
            if (!SafetyGuard.CheckCleanCreekPreconditions(snap, out failures))
            {
                return HardwareOpResult.Fail("未满足除尘安全前置条件：\n• " + string.Join("\n• ", failures.ToArray()));
            }

            lock (_lock)
            {
                _simulated = simulated;
                if (simulated)
                {
                    _active = true;
                    _endUtc = DateTime.UtcNow.AddSeconds(HardwareConstants.CleanCreekDurationSec);
                    AppLogger.Audit("CLEANCREEK", "[模拟模式] 启动 30 秒双扇逆转除尘 (CPU=37+128, GPU=39+128)");
                    return HardwareOpResult.Ok("[模拟] 已启动 30 秒双扇逆转除尘", true);
                }

                HardwareOpResult res = _wmi.StartCleanCreekReverse();
                if (res.Success)
                {
                    _active = true;
                    _endUtc = DateTime.UtcNow.AddSeconds(HardwareConstants.CleanCreekDurationSec);
                }
                return res;
            }
        }

        public void TickCheck(TelemetrySnapshot snap, Action<string, AlertSeverity> notifyCallback)
        {
            bool shouldStop = false;
            string reason = null;

            lock (_lock)
            {
                if (!_active) return;
                if (DateTime.UtcNow >= _endUtc)
                {
                    shouldStop = true;
                    reason = "30 秒逆转除尘已完成，风扇已恢复自动控制";
                }
                else if (snap != null && !snap.PowerOnline)
                {
                    shouldStop = true;
                    reason = "检测到交流电源断开，已安全中止除尘并恢复自动控扇";
                }
                else if (snap != null && snap.CpuTempC >= 75)
                {
                    shouldStop = true;
                    reason = string.Format("除尘期间 CPU 温度升至 {0}°C，已自动急停并恢复正向散热", snap.CpuTempC);
                }
            }

            if (shouldStop)
            {
                Stop();
                if (notifyCallback != null)
                    notifyCallback(reason, reason.Contains("已完成") ? AlertSeverity.Success : AlertSeverity.Warning);
            }
        }

        public HardwareOpResult Stop()
        {
            lock (_lock)
            {
                if (!_active) return HardwareOpResult.Ok("当前未在除尘状态");
                _active = false;
                if (_simulated)
                {
                    AppLogger.Audit("CLEANCREEK", "[模拟模式] 停止双扇逆转除尘");
                    return HardwareOpResult.Ok("[模拟] 已停止除尘并恢复自动控扇", true);
                }
                return _wmi.StopCleanCreekReverse();
            }
        }
    }
}
