using System;
using System.Collections.Generic;

namespace AXION.Models
{
    public class DiskDriveInfo
    {
        public string Name { get; set; }
        public double UsedGb { get; set; }
        public double TotalGb { get; set; }
        public int UsagePct { get; set; }
    }

    public class TelemetrySnapshot
    {
        public DateTime Timestamp { get; set; }
        public bool IsSimulationMode { get; set; }
        public bool IsAdministrator { get; set; }

        // CPU (Ryzen 9 9955HX)
        public int CpuTempC { get; set; }
        public int ThermalZoneTempC { get; set; }       // EC 0x58 RTMP
        public double CpuPackageWatts { get; set; }     // RAPL MSR 0xC001029B
        public int CpuEstFreqMhz { get; set; }          // APERF/MPERF 估算
        public double CpuUsagePct { get; set; }
        public int IrReductionW { get; set; }
        public int ActivePl1W { get; set; }             // EC 0x37 OSPL / GM2A[4]
        public int ActivePl2W { get; set; }             // EC 0x38 OSPT / GM2A[3]
        public int ActiveAtppW { get; set; }            // GM2A[7]
        public string CpuLimitStatus { get; set; }      // Intel：CPU 实际执行的功耗墙核对结果，空 = 无需核对
        public int CppcMaxPerf { get; set; }
        public int CppcMinPerf { get; set; }
        public int CppcEpp { get; set; }

        // GPU (NVIDIA Laptop GPU via NVML)
        public string GpuName { get; set; }
        public bool GpuAvailable { get; set; }
        public int GpuTempC { get; set; }
        public double GpuPowerWatts { get; set; }
        public int GpuEnforcedLimitW { get; set; }
        public int GpuDefaultLimitW { get; set; }
        public int GpuMaxLimitW { get; set; }
        public int GpuCoreClockMhz { get; set; }
        public int GpuMemClockMhz { get; set; }
        public int GpuUsagePct { get; set; }
        public int GpuPState { get; set; }
        public int GpuCoreOffsetMhz { get; set; }
        public int GpuMemOffsetMhz { get; set; }
        public bool CtgpEnabled { get; set; }
        public bool PpabEnabled { get; set; }

        // IR 表面温度与双风扇
        public int IrTempC { get; set; }                // EC 0x48 TNT3 / GM23
        public int FanCpuRpm { get; set; }              // GM11[0]
        public int FanGpuRpm { get; set; }              // GM11[1]
        public int FanThirdRpm { get; set; }            // GM11[2]，仅三风扇机型；-1 = 读不到
        public int TargetFanCpu100Rpm { get; set; }     // EC 0x34 SRP1
        public int TargetFanGpu100Rpm { get; set; }     // EC 0x35 SRP2
        public bool MaxFanActive { get; set; }          // EC 0xEC.2 FFFS
        public bool CleanCreekActive { get; set; }
        public int CleanCreekRemainingSec { get; set; }
        public bool ThermalOverrideActive { get; set; }

        // 模式与 EC 状态
        public byte RawHpcmByte { get; set; }           // EC 0x95
        public bool FamcAutoBit { get; set; }           // EC 0x51.0 (0=软件控扇, 1=EC自动)
        public bool EbhmBatteryHealthBit { get; set; }  // EC 0x51.1
        public byte RawEc62Byte { get; set; }

        // 系统内存与磁盘遥测
        public double RamUsedGb { get; set; }
        public double RamTotalGb { get; set; }
        public int RamUsagePct { get; set; }
        public List<DiskDriveInfo> DiskDrives { get; set; }

        // 扩展性能与懒人自动化状态
        public int GpuClockLimitMhz { get; set; }
        public string CurrentResolution { get; set; }
        public string ActivePowerPlanKey { get; set; }
        public string ActiveGameProcess { get; set; }
        public int EcoQoSThrottledCount { get; set; }
        public int CoreKeepAppliedCount { get; set; }
        public bool HttpApiRunning { get; set; }

        // 显卡与电源/电池
        public GraphicsMode CurrentGraphicsMode { get; set; }
        /// <summary>已写入 BIOS、重启后才生效的显卡模式；没有待生效项时为 null。</summary>
        public GraphicsMode? PendingGraphicsMode { get; set; }
        public int BatteryPercent { get; set; }
        public bool PowerOnline { get; set; }
        public bool BatteryCharging { get; set; }
        public int BatteryChargeRateMw { get; set; }
        public int BatteryFullCapMwh { get; set; }
        public int BatteryDesignCapMwh { get; set; }
        public string BatteryHealthManagerValue { get; set; }
        public string AdaptiveBatteryStatus { get; set; }
        public int CurrentRefreshRateHz { get; set; }

        // SMU / Curve Optimizer
        public string SmuVersion { get; set; }
        public int ActiveAllCoreCo { get; set; }
        public bool CoEnabled { get; set; }
        public bool CoCrashGuardTripped { get; set; }

        // 环境与冲突提示
        public bool OghBackgroundRunning { get; set; }
        public bool HpoCapRunning { get; set; }
        public bool WdlLightingEnabled { get; set; }
        public bool WinKeyLocked { get; set; }

        // 通道健康状态
        public ChannelHealth WmiHealth { get; set; }
        public ChannelHealth EcHealth { get; set; }
        public ChannelHealth MsrHealth { get; set; }
        public ChannelHealth SmuHealth { get; set; }
        public ChannelHealth NvmlHealth { get; set; }
        public ChannelHealth BiosSettingsHealth { get; set; }
        public string LastErrorSummary { get; set; }

        public TelemetrySnapshot()
        {
            Timestamp = DateTime.Now;
            GpuName = HardwareConstants.GpuModelHint;
            SmuVersion = "--";
            BatteryHealthManagerValue = "--";
            AdaptiveBatteryStatus = "--";
            LastErrorSummary = "";
            CurrentGraphicsMode = GraphicsMode.Discrete;
            DiskDrives = new List<DiskDriveInfo>();
            CurrentResolution = "";
            ActivePowerPlanKey = "balanced";
            ActiveGameProcess = "";
        }
    }

    public class TelemetryHistory
    {
        private readonly int _capacity;
        private readonly List<double> _cpuTemp = new List<double>();
        private readonly List<double> _gpuTemp = new List<double>();
        private readonly List<double> _cpuWatts = new List<double>();
        private readonly List<double> _gpuWatts = new List<double>();
        private readonly List<double> _fanCpuRpm = new List<double>();
        private readonly List<double> _fanGpuRpm = new List<double>();
        private readonly object _sync = new object();

        public TelemetryHistory(int capacity)
        {
            _capacity = Math.Max(10, capacity);
        }

        public void Push(TelemetrySnapshot s)
        {
            if (s == null) return;
            lock (_sync)
            {
                AddPoint(_cpuTemp, s.CpuTempC);
                AddPoint(_gpuTemp, s.GpuTempC);
                AddPoint(_cpuWatts, s.CpuPackageWatts);
                AddPoint(_gpuWatts, s.GpuPowerWatts);
                AddPoint(_fanCpuRpm, s.FanCpuRpm);
                AddPoint(_fanGpuRpm, s.FanGpuRpm);
            }
        }

        private void AddPoint(List<double> list, double val)
        {
            list.Add(val);
            if (list.Count > _capacity) list.RemoveAt(0);
        }

        public double[] GetCpuTempSeries() { lock (_sync) { return _cpuTemp.ToArray(); } }
        public double[] GetGpuTempSeries() { lock (_sync) { return _gpuTemp.ToArray(); } }
        public double[] GetCpuWattsSeries() { lock (_sync) { return _cpuWatts.ToArray(); } }
        public double[] GetGpuWattsSeries() { lock (_sync) { return _gpuWatts.ToArray(); } }
        public double[] GetFanCpuSeries() { lock (_sync) { return _fanCpuRpm.ToArray(); } }
        public double[] GetFanGpuSeries() { lock (_sync) { return _fanGpuRpm.ToArray(); } }
    }
}
