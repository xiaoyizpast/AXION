using System;
using System.Collections.Generic;
using AXION.Models;

namespace AXION.Services
{
    public class FanEvaluationResult
    {
        public int TargetCpu100Rpm { get; set; }
        public int TargetGpu100Rpm { get; set; }
        public double FilteredCpuTemp { get; set; }
        public double FilteredGpuTemp { get; set; }
        public bool ThermalOverrideActive { get; set; }
        public bool ShouldUseBiosAuto { get; set; }
    }

    /// <summary>
    /// 8F06 专属散热与双扇曲线引擎：
    ///   - 支持官方三档迟滞表 (Khalilah_FR_N22RX4X6.json: Default / Performance / Unleashed)
    ///   - 支持自定义双扇曲线 (双 λ EWMA 升快降慢 + 迟滞 + 限速缓降 + 三路 CPU/GPU/IR 融合)
    ///   - 强制 95°C CPU / 87°C GPU 高温安全熔断拉升保护
    /// </summary>
    public class FanCurveEngine
    {
        private readonly object _lock = new object();
        private readonly HysteresisCurveTable _officialDefault = HardwareConstants.CreateOfficialDefaultCurve();
        private readonly HysteresisCurveTable _officialPerf = HardwareConstants.CreateOfficialPerformanceCurve();
        private readonly HysteresisCurveTable _officialUnleashed = HardwareConstants.CreateOfficialUnleashedCurve();

        private double _emaCpu = -1;
        private double _emaGpu = -1;
        private int _cpuLevelIdx = 0;
        private int _gpuLevelIdx = 0;
        private int _lastAppliedCpu100 = 0;
        private int _lastAppliedGpu100 = 0;
        private bool _thermalOverrideActive = false;

        private bool _gpuOverride;
        public bool Protected { get { lock (_lock) return _thermalOverrideActive; } }

        // Reset smoothing on profile changes, but keep thermal hysteresis latched.
        public void ResetState()
        {
            lock (_lock)
            {
                _emaCpu = -1;
                _emaGpu = -1;
                _cpuLevelIdx = 0;
                _gpuLevelIdx = 0;
                _lastAppliedCpu100 = 0;
                _lastAppliedGpu100 = 0;
            }
        }

        public FanEvaluationResult Evaluate(
            FanControlMode mode,
            int rawCpuTemp,
            int rawGpuTemp,
            int rawIrTemp,
            bool gpuAvailable,
            AppConfig cfg,
            int manualCpu100,
            int manualGpu100)
        {
            lock (_lock)
            {
                FanEvaluationResult res = new FanEvaluationResult();

                // 1. 高温熔断安全守护（滞回释放：CPU >= 95°C 或 GPU >= 87°C 触发，降至 88°C/80°C 解除）
                bool hotNow = (rawCpuTemp >= HardwareConstants.ThermalEmergencyCpuC)
                    || (gpuAvailable && rawGpuTemp >= HardwareConstants.ThermalEmergencyGpuC);
                if (gpuAvailable && rawGpuTemp >= HardwareConstants.ThermalEmergencyGpuC) _gpuOverride = true;
                if (gpuAvailable && rawGpuTemp > 0 && rawGpuTemp <= HardwareConstants.ThermalEmergencyClearGpuC) _gpuOverride = false;
                bool cooledNow = !_gpuOverride && rawCpuTemp > 0 && (!gpuAvailable || rawGpuTemp > 0)
                    && (rawCpuTemp <= HardwareConstants.ThermalEmergencyClearCpuC)
                    && (!gpuAvailable || rawGpuTemp <= HardwareConstants.ThermalEmergencyClearGpuC);

                if (hotNow) _thermalOverrideActive = true;
                else if (cooledNow) _thermalOverrideActive = false;

                // 应急转速只作为“下限”使用：熔断期间绝不能把曲线/手动目标压低（最热瞬间降速属于 P0 缺陷）。
                BoardProfile bpEmergency = BoardProfileRegistry.Active;
                int emergencyCpu100 = (bpEmergency != null && bpEmergency.FanEmergencyCpu100Rpm > 0)
                    ? bpEmergency.FanEmergencyCpu100Rpm : HardwareConstants.FanEmergencyCpu100Rpm;
                int emergencyGpu100 = (bpEmergency != null && bpEmergency.FanEmergencyGpu100Rpm > 0)
                    ? bpEmergency.FanEmergencyGpu100Rpm : HardwareConstants.FanEmergencyGpu100Rpm;

                // 仅在 BIOS 自动模式或温度读数失效时由应急转速完全接管；
                // 手动/官方曲线/自定义曲线继续按原逻辑求值，再由 ApplyThermalFloor 抬到不低于应急值。
                bool needsFullTakeover = mode == FanControlMode.AutoBios || rawCpuTemp <= 0 || (gpuAvailable && rawGpuTemp <= 0);
                if (_thermalOverrideActive && needsFullTakeover)
                {
                    res.ThermalOverrideActive = true;
                    res.ShouldUseBiosAuto = false;
                    res.TargetCpu100Rpm = emergencyCpu100;
                    res.TargetGpu100Rpm = emergencyGpu100;
                    res.FilteredCpuTemp = rawCpuTemp;
                    res.FilteredGpuTemp = rawGpuTemp;
                    _lastAppliedCpu100 = emergencyCpu100;
                    _lastAppliedGpu100 = emergencyGpu100;
                    return res;
                }

                // 2. BIOS 自动模式
                if (mode == FanControlMode.AutoBios || rawCpuTemp <= 0 || (gpuAvailable && rawGpuTemp <= 0))
                {
                    res.ShouldUseBiosAuto = true;
                    res.TargetCpu100Rpm = 0;
                    res.TargetGpu100Rpm = 0;
                    res.FilteredCpuTemp = rawCpuTemp;
                    res.FilteredGpuTemp = rawGpuTemp;
                    return res;
                }

                // 3. 手动定速模式
                if (mode == FanControlMode.ManualFixed)
                {
                    res.ShouldUseBiosAuto = false;
                    res.TargetCpu100Rpm = ConfigStore.SanitizeFanSpeed(manualCpu100);
                    res.TargetGpu100Rpm = ConfigStore.SanitizeFanSpeed(manualGpu100);
                    res.FilteredCpuTemp = rawCpuTemp;
                    res.FilteredGpuTemp = rawGpuTemp;
                    _lastAppliedCpu100 = res.TargetCpu100Rpm;
                    _lastAppliedGpu100 = res.TargetGpu100Rpm;
                    ApplyThermalFloor(res, emergencyCpu100, emergencyGpu100);
                    return res;
                }

                // 4. 官方三档迟滞表 (Khalilah_FR_N22RX4X6.json)
                if (mode == FanControlMode.OfficialDefaultCurve
                    || mode == FanControlMode.OfficialPerformanceCurve
                    || mode == FanControlMode.OfficialUnleashedCurve)
                {
                    HysteresisCurveTable tbl = (mode == FanControlMode.OfficialDefaultCurve) ? _officialDefault
                        : (mode == FanControlMode.OfficialPerformanceCurve ? _officialPerf : _officialUnleashed);

                    // 官方 EWMA（升快降慢：注意官方 JSON 中 Lamda_Increase 小代表权重，此处按工程标准升快降慢平滑）
                    double alphaUp = Math.Max(0.25, Math.Min(0.6, tbl.LambdaIncrease * 5.0));
                    double alphaDown = Math.Max(0.08, alphaUp * 0.45);
                    UpdateEma(rawCpuTemp, gpuAvailable ? rawGpuTemp : rawCpuTemp, alphaUp, alphaDown);

                    _cpuLevelIdx = EvaluateHysteresisIndex(_emaCpu, tbl.CpuUpTemps, tbl.CpuDownTemps, _cpuLevelIdx);
                    _gpuLevelIdx = EvaluateHysteresisIndex(_emaGpu, tbl.GpuUpTemps, tbl.GpuDownTemps, _gpuLevelIdx);

                    int cpuSpd = tbl.CpuSpeeds[_cpuLevelIdx];
                    int gpuSpd = gpuAvailable ? tbl.GpuSpeeds[_gpuLevelIdx] : cpuSpd;

                    if (cfg != null && cfg.UseIrForFanCurve && rawIrTemp > 0)
                    {
                        int irSpd = LookupIrSpeed(rawIrTemp, tbl.IrTemps, tbl.IrSpeeds);
                        if (irSpd > cpuSpd) cpuSpd = irSpd;
                        if (irSpd > gpuSpd) gpuSpd = irSpd;
                    }

                    if (cfg != null && cfg.FanSyncDual)
                    {
                        int sync = Math.Max(cpuSpd, gpuSpd);
                        cpuSpd = sync;
                        gpuSpd = sync;
                    }

                    res.TargetCpu100Rpm = ConfigStore.SanitizeFanSpeed(cpuSpd);
                    res.TargetGpu100Rpm = ConfigStore.SanitizeFanSpeed(gpuSpd);
                    res.FilteredCpuTemp = Math.Round(_emaCpu, 1);
                    res.FilteredGpuTemp = Math.Round(_emaGpu, 1);
                    _lastAppliedCpu100 = res.TargetCpu100Rpm;
                    _lastAppliedGpu100 = res.TargetGpu100Rpm;
                    ApplyThermalFloor(res, emergencyCpu100, emergencyGpu100);
                    return res;
                }

                // 5. 自定义双扇曲线 (升快降慢 EWMA + 迟滞 + 缓降保护)
                UpdateEma(rawCpuTemp, gpuAvailable ? rawGpuTemp : rawCpuTemp, 0.35, 0.14);
                List<FanCurvePoint> cpuCurve = (cfg != null && cfg.CustomCpuFanCurve != null)
                    ? cfg.CustomCpuFanCurve : HardwareConstants.CreateDefaultCustomCurve(false);
                List<FanCurvePoint> gpuCurve = (cfg != null && cfg.CustomGpuFanCurve != null)
                    ? cfg.CustomGpuFanCurve : HardwareConstants.CreateDefaultCustomCurve(true);

                int targetC = InterpolateCurve(_emaCpu, cpuCurve);
                int targetG = gpuAvailable ? InterpolateCurve(_emaGpu, gpuCurve) : targetC;

                if (cfg != null && cfg.UseIrForFanCurve && rawIrTemp >= 41)
                {
                    int irSpd = LookupIrSpeed(rawIrTemp, _officialPerf.IrTemps, _officialPerf.IrSpeeds);
                    if (irSpd > targetC) targetC = irSpd;
                    if (irSpd > targetG) targetG = irSpd;
                }

                if (cfg != null && cfg.FanSyncDual)
                {
                    int sync = Math.Max(targetC, targetG);
                    targetC = sync;
                    targetG = sync;
                }

                // 缓降保护：防止降温时转速断崖式拉抽屉
                int maxStepDown100 = Math.Max(1, (cfg != null ? cfg.SmartFanStepDownRpmPerSec : 250) / 100);
                if (_lastAppliedCpu100 > 0 && targetC < _lastAppliedCpu100)
                    targetC = Math.Max(targetC, _lastAppliedCpu100 - maxStepDown100);
                if (_lastAppliedGpu100 > 0 && targetG < _lastAppliedGpu100)
                    targetG = Math.Max(targetG, _lastAppliedGpu100 - maxStepDown100);

                res.TargetCpu100Rpm = ConfigStore.SanitizeFanSpeed(targetC);
                res.TargetGpu100Rpm = ConfigStore.SanitizeFanSpeed(targetG);
                res.FilteredCpuTemp = Math.Round(_emaCpu, 1);
                res.FilteredGpuTemp = Math.Round(_emaGpu, 1);
                _lastAppliedCpu100 = res.TargetCpu100Rpm;
                _lastAppliedGpu100 = res.TargetGpu100Rpm;
                ApplyThermalFloor(res, emergencyCpu100, emergencyGpu100);
                return res;
            }
        }

        /// <summary>
        /// 熔断期间把目标转速抬到不低于应急值（只升不降）。
        /// 调用方必须已持有 _lock；非熔断期间不做任何改动。
        /// </summary>
        private void ApplyThermalFloor(FanEvaluationResult res, int emergencyCpu100, int emergencyGpu100)
        {
            if (res == null || !_thermalOverrideActive) return;
            res.ThermalOverrideActive = true;
            res.ShouldUseBiosAuto = false;
            if (res.TargetCpu100Rpm < emergencyCpu100) res.TargetCpu100Rpm = emergencyCpu100;
            if (res.TargetGpu100Rpm < emergencyGpu100) res.TargetGpu100Rpm = emergencyGpu100;
            _lastAppliedCpu100 = res.TargetCpu100Rpm;
            _lastAppliedGpu100 = res.TargetGpu100Rpm;
        }

        private void UpdateEma(double rawCpu, double rawGpu, double alphaUp, double alphaDown)
        {
            if (_emaCpu < 0)
            {
                _emaCpu = rawCpu;
                _emaGpu = rawGpu;
                return;
            }
            double ac = (rawCpu >= _emaCpu) ? alphaUp : alphaDown;
            double ag = (rawGpu >= _emaGpu) ? alphaUp : alphaDown;
            _emaCpu = ac * rawCpu + (1.0 - ac) * _emaCpu;
            _emaGpu = ag * rawGpu + (1.0 - ag) * _emaGpu;
        }

        public static int EvaluateHysteresisIndex(double temp, int[] upTemps, int[] downTemps, int currentIdx)
        {
            int n = upTemps.Length;
            int idx = Math.Max(0, Math.Min(n - 1, currentIdx));
            while (idx + 1 < n && temp >= upTemps[idx + 1]) idx++;
            while (idx > 0 && temp <= downTemps[idx]) idx--;
            return idx;
        }

        public static int LookupIrSpeed(int irTemp, int[] irTemps, int[] irSpeeds)
        {
            int spd = 0;
            for (int i = 0; i < irTemps.Length && i < irSpeeds.Length; i++)
            {
                if (irTemp >= irTemps[i]) spd = irSpeeds[i];
            }
            return spd;
        }

        public static int InterpolateCurve(double temp, List<FanCurvePoint> pts)
        {
            if (pts == null || pts.Count == 0) return 0;
            if (temp <= pts[0].TempC) return pts[0].Speed100Rpm;
            if (temp >= pts[pts.Count - 1].TempC) return pts[pts.Count - 1].Speed100Rpm;

            for (int i = 0; i < pts.Count - 1; i++)
            {
                FanCurvePoint a = pts[i];
                FanCurvePoint b = pts[i + 1];
                if (temp >= a.TempC && temp <= b.TempC)
                {
                    if (b.TempC == a.TempC) return b.Speed100Rpm;
                    double t = (temp - a.TempC) / (double)(b.TempC - a.TempC);
                    return (int)Math.Round(a.Speed100Rpm + t * (b.Speed100Rpm - a.Speed100Rpm));
                }
            }
            return pts[pts.Count - 1].Speed100Rpm;
        }
    }
}
