using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    public class BatteryTelemetry
    {
        public int Percent { get; set; }
        public bool PowerOnline { get; set; }
        public bool Charging { get; set; }
        public int ChargeRateMw { get; set; }
        public int FullCapMwh { get; set; }
        public int DesignCapMwh { get; set; }
    }

    public class CcdInfo
    {
        public int CcdIndex { get; set; }
        public double L3SizeMb { get; set; }
        public string MaskHex { get; set; }
        public List<int> PhysicalCores { get; set; }
    }

    public class EnvironmentConflictInfo
    {
        public bool OghBackgroundRunning { get; set; }
        public double OghBackgroundMemMb { get; set; }
        public bool HpoCapRunning { get; set; }
        public bool WdlLightingEnabled { get; set; }
        public string BoardProduct { get; set; }
        public string BiosVersion { get; set; }
    }

    public class SystemTelemetryClient
    {
        private static readonly object StaticBoardLock = new object();
        private static bool _staticBoardLoaded;
        private static string _cachedBoardProduct = "";

        /// <summary>仅供 --selftest：让本进程按指定主板识别，验证自检在每个机型上都成立。</summary>
        internal static void OverrideBoardForSelfTest(string boardId)
        {
            lock (StaticBoardLock)
            {
                _cachedBoardProduct = boardId;
                _staticBoardLoaded = true;
            }
        }
        private static string _cachedBiosVersion = "";
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int rel, IntPtr buf, ref uint len);

        [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
        private static extern uint PowerSetActiveOverlayScheme(ref Guid overlaySchemeGuid);

        [DllImport("powrprof.dll", EntryPoint = "PowerGetEffectiveOverlayScheme")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

        private static readonly Guid OVERLAY_POWER_SAVER = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid OVERLAY_BALANCED = Guid.Empty;
        private static readonly Guid OVERLAY_BEST_PERF = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ChangeDisplaySettingsEx(string deviceName, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr lParam);

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const int DM_PELSWIDTH = 0x00080000;
        private const int DM_PELSHEIGHT = 0x00100000;
        private const int DM_DISPLAYFREQUENCY = 0x00400000;
        private const uint CDS_UPDATEREGISTRY = 0x00000001;
        private const int DISP_CHANGE_SUCCESSFUL = 0;

        public const int VK_CAPITAL = 0x14;
        public const int VK_NUMLOCK = 0x90;

        private const string GUID_POWER_SAVER = "a1841308-3541-4fab-bc81-f71556f20b4a";
        private const string GUID_BALANCED = "381b4222-f694-41f0-9685-ff5bb260df2e";
        private const string GUID_HIGH_PERF = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

        private bool _hasPrevTimes;
        private ulong _prevIdle;
        private ulong _prevKernel;
        private ulong _prevUser;
        private int _cachedDesignCap;
        private int _cachedFullCap;
        private DateTime _lastCapRead = DateTime.MinValue;

        // Windows 原生无驱 CPU 频率 (% Processor Performance) 与封装功耗 (Energy Meter / RAPL_Package0_PKG)
        private bool _cpuFallbackInitDone;
        private double _cpuBaseClockMhz = 2500.0;
        private PerformanceCounter _cpuPerfCounter;
        private PerformanceCounter _energyPowerCounter;
        private bool _energyWarmedUp;

        public void ReadMemoryStatus(out double usedGb, out double totalGb, out int pct)
        {
            usedGb = 0; totalGb = 32; pct = 0;
            try
            {
                MEMORYSTATUSEX ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref ms))
                {
                    const double GB = 1024.0 * 1024.0 * 1024.0;
                    totalGb = Math.Round(ms.ullTotalPhys / GB, 1);
                    usedGb = Math.Round((ms.ullTotalPhys - ms.ullAvailPhys) / GB, 1);
                    pct = (int)ms.dwMemoryLoad;
                }
            }
            catch { }
        }

        public double ReadCpuUsagePct()
        {
            FILETIME idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            ulong i = ((ulong)idle.dwHighDateTime << 32) | idle.dwLowDateTime;
            ulong k = ((ulong)kernel.dwHighDateTime << 32) | kernel.dwLowDateTime;
            ulong u = ((ulong)user.dwHighDateTime << 32) | user.dwLowDateTime;

            double pct = 0;
            if (_hasPrevTimes)
            {
                ulong di = i - _prevIdle;
                ulong dk = k - _prevKernel;
                ulong du = u - _prevUser;
                ulong total = dk + du;
                if (total > 0) pct = Math.Max(0, Math.Min(100, (1.0 - (double)di / (double)total) * 100.0));
            }
            _prevIdle = i; _prevKernel = k; _prevUser = u;
            _hasPrevTimes = true;
            return Math.Round(pct, 1);
        }

        public static int ComputeWindowsCpuFreqMhz(double perfPct, double baseClockMhz)
        {
            if (perfPct <= 5.0 || perfPct > 400.0 || baseClockMhz < 800.0 || baseClockMhz > 6000.0) return 0;
            int mhz = (int)Math.Round((perfPct / 100.0) * baseClockMhz);
            return (mhz >= 400 && mhz <= 6500) ? mhz : 0;
        }

        public static double ConvertEnergyMeterMilliwattsToWatts(double milliwatts)
        {
            if (milliwatts < 500.0 || milliwatts > 300000.0) return 0.0;
            return Math.Round(milliwatts / 1000.0, 1);
        }

        public void ReadCpuFreqAndPowerFallback(out int estFreqMhz, out double pkgWatts)
        {
            estFreqMhz = 0;
            pkgWatts = 0.0;
            EnsureCpuFallbackCounters();
            if (_cpuPerfCounter != null)
            {
                try
                {
                    float pct = _cpuPerfCounter.NextValue();
                    estFreqMhz = ComputeWindowsCpuFreqMhz(pct, _cpuBaseClockMhz);
                }
                catch { }
            }
            if (_energyPowerCounter != null)
            {
                try
                {
                    float mw = _energyPowerCounter.NextValue();
                    if (_energyWarmedUp)
                        pkgWatts = ConvertEnergyMeterMilliwattsToWatts(mw);
                    else
                        _energyWarmedUp = true;
                }
                catch { }
            }
        }

        private void EnsureCpuFallbackCounters()
        {
            if (_cpuFallbackInitDone) return;
            _cpuFallbackInitDone = true;
            _cpuBaseClockMhz = PawnIoHal.QueryCpuBaseClockMhz();
            try
            {
                _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                _cpuPerfCounter.NextValue();
            }
            catch
            {
                _cpuPerfCounter = null;
            }
            try
            {
                PerformanceCounterCategory cat = new PerformanceCounterCategory("Energy Meter");
                string[] insts = cat.GetInstanceNames();
                string chosen = null;
                for (int i = 0; i < insts.Length; i++)
                {
                    if (string.Equals(insts[i], "RAPL_Package0_PKG", StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = insts[i];
                        break;
                    }
                    if (chosen == null && insts[i].EndsWith("_PKG", StringComparison.OrdinalIgnoreCase))
                        chosen = insts[i];
                }
                if (!string.IsNullOrEmpty(chosen))
                {
                    _energyPowerCounter = new PerformanceCounter("Energy Meter", "Power", chosen, true);
                    _energyPowerCounter.NextValue();
                }
            }
            catch
            {
                _energyPowerCounter = null;
            }
        }

        public BatteryTelemetry ReadBattery()
        {
            BatteryTelemetry bt = new BatteryTelemetry
            {
                Percent = -1,
                PowerOnline = false,
                FullCapMwh = _cachedFullCap,
                DesignCapMwh = _cachedDesignCap
            };
            try
            {
                System.Windows.Forms.PowerStatus ps = System.Windows.Forms.SystemInformation.PowerStatus;
                bt.PowerOnline = (ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
                bt.Percent = (int)Math.Round(Math.Max(0, Math.Min(1, ps.BatteryLifePercent)) * 100.0);
                bt.Charging = (ps.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.Charging) != 0;
            }
            catch { }

            try
            {
                ManagementScope wmiScope = new ManagementScope(@"root\wmi");
                wmiScope.Connect();
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT PowerOnline,Charging,ChargeRate FROM BatteryStatus")))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            if (mo["PowerOnline"] != null) bt.PowerOnline = Convert.ToBoolean(mo["PowerOnline"]);
                            if (mo["Charging"] != null) bt.Charging = Convert.ToBoolean(mo["Charging"]);
                            if (mo["ChargeRate"] != null) bt.ChargeRateMw = Convert.ToInt32(mo["ChargeRate"]);
                            break;
                        }
                    }
                }
                if ((DateTime.UtcNow - _lastCapRead).TotalSeconds > 60 || _cachedDesignCap == 0)
                {
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")))
                    using (ManagementObjectCollection col = s.Get())
                    {
                        foreach (ManagementObject mo in col)
                        {
                            using (mo) { _cachedFullCap = Convert.ToInt32(mo["FullChargedCapacity"]); break; }
                        }
                    }
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT DesignedCapacity FROM BatteryStaticData")))
                    using (ManagementObjectCollection col = s.Get())
                    {
                        foreach (ManagementObject mo in col)
                        {
                            using (mo) { _cachedDesignCap = Convert.ToInt32(mo["DesignedCapacity"]); break; }
                        }
                    }
                    _lastCapRead = DateTime.UtcNow;
                    bt.FullCapMwh = _cachedFullCap;
                    bt.DesignCapMwh = _cachedDesignCap;
                }
            }
            catch { }
            return bt;
        }

        public EnvironmentConflictInfo ReadEnvironmentConflicts()
        {
            EnvironmentConflictInfo info = new EnvironmentConflictInfo
            {
                BoardProduct = "",
                BiosVersion = ""
            };
            try
            {
                Process[] ps = Process.GetProcessesByName("OmenCommandCenterBackground");
                if (ps.Length > 0)
                {
                    info.OghBackgroundRunning = true;
                    try { info.OghBackgroundMemMb = Math.Round(ps[0].WorkingSet64 / (1024.0 * 1024.0), 1); } catch { }
                }
                for (int i = 0; i < ps.Length; i++) ps[i].Dispose();
            }
            catch { }

            try
            {
                using (ServiceController sc = new ServiceController("HPOmenCap"))
                {
                    info.HpoCapRunning = (sc.Status == ServiceControllerStatus.Running);
                }
            }
            catch { }

            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AmbientLightingEnabled");
                        info.WdlLightingEnabled = (v != null && Convert.ToInt32(v) != 0);
                    }
                }
            }
            catch { }

            string boardProduct, biosVersion;
            ReadStaticBoardAndBios(out boardProduct, out biosVersion);
            info.BoardProduct = boardProduct;
            info.BiosVersion = biosVersion;

            return info;
        }

        private static void ReadStaticBoardAndBios(out string boardProduct, out string biosVersion)
        {
            lock (StaticBoardLock)
            {
                if (_staticBoardLoaded)
                {
                    boardProduct = _cachedBoardProduct;
                    biosVersion = _cachedBiosVersion;
                    return;
                }
            }

            string foundBoard = "";
            string foundBios = "";
            try
            {
                EnumerationOptions opts = new EnumerationOptions
                {
                    Timeout = TimeSpan.FromSeconds(3),
                    ReturnImmediately = true,
                    Rewindable = false
                };
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(null, new ObjectQuery("SELECT Product FROM Win32_BaseBoard"), opts))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo) { foundBoard = Convert.ToString(mo["Product"]) ?? ""; break; }
                    }
                }
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(null, new ObjectQuery("SELECT SMBIOSBIOSVersion FROM Win32_BIOS"), opts))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo) { foundBios = Convert.ToString(mo["SMBIOSBIOSVersion"]) ?? ""; break; }
                    }
                }
            }
            catch { }

            lock (StaticBoardLock)
            {
                if (!string.IsNullOrWhiteSpace(foundBoard) || !string.IsNullOrWhiteSpace(foundBios))
                {
                    _cachedBoardProduct = foundBoard;
                    _cachedBiosVersion = foundBios;
                    _staticBoardLoaded = true;
                }
                boardProduct = _cachedBoardProduct;
                biosVersion = _cachedBiosVersion;
            }
        }

        public static List<CcdInfo> QueryDualCcdTopology()
        {
            List<CcdInfo> ccds = new List<CcdInfo>();
            List<ulong> coreMasks = new List<ulong>();

            byte[] coreBuf = QueryLogicalInfo(0);
            if (coreBuf != null)
            {
                int off = 0;
                while (off + 8 <= coreBuf.Length)
                {
                    int rel = BitConverter.ToInt32(coreBuf, off);
                    int size = BitConverter.ToInt32(coreBuf, off + 4);
                    if (size <= 0 || off + size > coreBuf.Length) break;
                    if (rel == 0 && size >= 40)
                        coreMasks.Add(BitConverter.ToUInt64(coreBuf, off + 32));
                    off += size;
                }
            }

            byte[] cacheBuf = QueryLogicalInfo(2);
            if (cacheBuf != null)
            {
                int off = 0;
                while (off + 8 <= cacheBuf.Length)
                {
                    int rel = BitConverter.ToInt32(cacheBuf, off);
                    int size = BitConverter.ToInt32(cacheBuf, off + 4);
                    if (size <= 0 || off + size > cacheBuf.Length) break;
                    if (rel == 2 && size >= 48)
                    {
                        byte level = cacheBuf[off + 8];
                        uint csz = BitConverter.ToUInt32(cacheBuf, off + 12);
                        ulong mask = BitConverter.ToUInt64(cacheBuf, off + 40);
                        if (level == 3)
                        {
                            List<int> phys = new List<int>();
                            for (int ci = 0; ci < coreMasks.Count; ci++)
                            {
                                if ((coreMasks[ci] & mask) != 0) phys.Add(ci);
                            }
                            ccds.Add(new CcdInfo
                            {
                                CcdIndex = ccds.Count,
                                L3SizeMb = Math.Round(csz / (1024.0 * 1024.0), 1),
                                MaskHex = string.Format("0x{0:X}", mask),
                                PhysicalCores = phys
                            });
                        }
                    }
                    off += size;
                }
            }
            return ccds;
        }

        private static byte[] QueryLogicalInfo(int rel)
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(rel, IntPtr.Zero, ref len);
            if (len == 0) return null;
            IntPtr ptr = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(rel, ptr, ref len)) return null;
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, (int)len);
                return buf;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        public static int GetCurrentRefreshRateHz()
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm))
                return dm.dmDisplayFrequency;
            return 60;
        }

        public static List<int> GetSupportedRefreshRatesHz()
        {
            HashSet<int> rates = new HashSet<int>();
            DEVMODE cur = new DEVMODE();
            cur.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref cur))
                return new List<int> { 60 };

            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            for (int i = 0; EnumDisplaySettings(null, i, ref dm); i++)
            {
                if (dm.dmPelsWidth == cur.dmPelsWidth && dm.dmPelsHeight == cur.dmPelsHeight && dm.dmBitsPerPel == cur.dmBitsPerPel)
                {
                    if (dm.dmDisplayFrequency >= 40 && dm.dmDisplayFrequency <= 360)
                        rates.Add(dm.dmDisplayFrequency);
                }
            }
            List<int> list = new List<int>(rates);
            list.Sort();
            return list;
        }

        public static int GetConnectedDisplayCount()
        {
            try
            {
                System.Windows.Forms.Screen[] screens = System.Windows.Forms.Screen.AllScreens;
                return (screens != null && screens.Length > 0) ? screens.Length : 1;
            }
            catch { return 1; }
        }

        /// <summary>
        /// 判断 WmiMonitorConnectionParams.VideoOutputTechnology 是否属于外接显示器接口（HDMI/DP/DVI/VGA 等）。
        /// 内置笔记本面板为 11 (INTERNAL) / 13 (eDP) / 14 (UDI_EMBEDDED) / 0x80000000。
        /// </summary>
        public static bool IsExternalVideoOutputTechnology(long videoOutputTech)
        {
            if (videoOutputTech < 0) return false;
            if (videoOutputTech == 11L || videoOutputTech == 13L || videoOutputTech == 14L || videoOutputTech == 0x80000000L)
                return false;
            return true;
        }

        /// <summary>
        /// 检测当前是否连接了外接显示器（同时覆盖「多屏扩展/复制」与「仅第二屏幕/合盖单外接屏」场景）。
        /// 仅查询显示驱动 WMI (WmiMonitorConnectionParams)，完全不接触 EC。
        /// </summary>
        public static bool HasExternalDisplayConnected()
        {
            if (GetConnectedDisplayCount() > 1) return true;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\wmi", "SELECT Active, VideoOutputTechnology FROM WmiMonitorConnectionParams"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            object actObj = mo["Active"];
                            if (actObj is bool && !(bool)actObj) continue;
                            object techObj = mo["VideoOutputTechnology"];
                            if (techObj != null)
                            {
                                long tech = Convert.ToInt64(techObj);
                                if (IsExternalVideoOutputTechnology(tech)) return true;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 离电省电优先选择整数 60 Hz 而非分数 59 Hz，避免部分外接显示器在 59 Hz 下触发异常重握。
        /// </summary>
        public static int PickPreferredLowRefreshRateHz(List<int> sortedRates)
        {
            if (sortedRates == null || sortedRates.Count == 0) return 60;
            if (sortedRates.Contains(60)) return 60;
            return sortedRates[0];
        }

        public static HardwareOpResult SetRefreshRateHz(int targetHz)
        {
            List<int> supported = GetSupportedRefreshRatesHz();
            if (!supported.Contains(targetHz))
                return HardwareOpResult.Fail(string.Format("当前分辨率不支持 {0} Hz 刷新率", targetHz));

            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm))
                return HardwareOpResult.Fail("读取当前显示模式失败");

            if (dm.dmDisplayFrequency == targetHz)
                return HardwareOpResult.Ok(string.Format("当前已是 {0} Hz", targetHz));

            dm.dmDisplayFrequency = targetHz;
            dm.dmFields = DM_DISPLAYFREQUENCY;
            int r = ChangeDisplaySettingsEx(null, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
            if (r == DISP_CHANGE_SUCCESSFUL)
            {
                AppLogger.Audit("DISPLAY", string.Format("屏幕刷新率已切换至 {0} Hz", targetHz));
                return HardwareOpResult.Ok(string.Format("屏幕刷新率已切换至 {0} Hz", targetHz));
            }
            return HardwareOpResult.Fail("切换刷新率失败", "ChangeDisplaySettingsEx=" + r);
        }

        public static string GetCurrentResolutionText()
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm))
                return string.Format("{0} x {1}", dm.dmPelsWidth, dm.dmPelsHeight);
            return "";
        }

        public static List<string> GetSupportedResolutions()
        {
            HashSet<string> set = new HashSet<string>();
            List<int[]> pairs = new List<int[]>();
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            for (int i = 0; EnumDisplaySettings(null, i, ref dm); i++)
            {
                if (dm.dmPelsWidth >= 1280 && dm.dmPelsHeight >= 720 && dm.dmBitsPerPel == 32)
                {
                    string key = dm.dmPelsWidth + " x " + dm.dmPelsHeight;
                    if (set.Add(key)) pairs.Add(new int[] { dm.dmPelsWidth, dm.dmPelsHeight });
                }
            }
            pairs.Sort(delegate(int[] a, int[] b)
            {
                int c = b[0].CompareTo(a[0]);
                return c != 0 ? c : b[1].CompareTo(a[1]);
            });
            List<string> res = new List<string>();
            for (int i = 0; i < pairs.Count; i++) res.Add(pairs[i][0] + " x " + pairs[i][1]);
            return res;
        }

        public static HardwareOpResult SetResolution(int width, int height)
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm))
                return HardwareOpResult.Fail("读取当前显示模式失败");
            if (dm.dmPelsWidth == width && dm.dmPelsHeight == height)
                return HardwareOpResult.Ok(string.Format("当前已是 {0} x {1}", width, height));
            dm.dmPelsWidth = width;
            dm.dmPelsHeight = height;
            dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT;
            int r = ChangeDisplaySettingsEx(null, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
            if (r == DISP_CHANGE_SUCCESSFUL)
            {
                AppLogger.Audit("DISPLAY", string.Format("分辨率已切换至 {0} x {1}", width, height));
                return HardwareOpResult.Ok(string.Format("分辨率已切换至 {0} x {1}", width, height));
            }
            return HardwareOpResult.Fail("切换分辨率失败", "ChangeDisplaySettingsEx=" + r);
        }

        public static List<DiskDriveInfo> ReadFixedDrives()
        {
            List<DiskDriveInfo> list = new List<DiskDriveInfo>();
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                const double GB = 1024.0 * 1024.0 * 1024.0;
                for (int i = 0; i < drives.Length; i++)
                {
                    try
                    {
                        if (drives[i].DriveType != DriveType.Fixed || !drives[i].IsReady) continue;
                        double total = Math.Round(drives[i].TotalSize / GB, 0);
                        double free = Math.Round(drives[i].AvailableFreeSpace / GB, 0);
                        double used = Math.Max(0, total - free);
                        int pct = total > 0 ? (int)Math.Round(used * 100.0 / total) : 0;
                        string name = drives[i].Name.TrimEnd('\\');
                        list.Add(new DiskDriveInfo { Name = name, UsedGb = used, TotalGb = total, UsagePct = pct });
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        public HardwareOpResult TrimMemoryWorkingSets()
        {
            double beforeUsed, totalGb; int beforePct;
            ReadMemoryStatus(out beforeUsed, out totalGb, out beforePct);

            HashSet<string> skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "System", "Idle", "Registry", "smss", "csrss", "wininit", "services",
                "lsass", "Memory Compression", "dwm", "audiodg"
            };
            int trimmed = 0;
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    if (!skip.Contains(procs[i].ProcessName))
                    {
                        if (EmptyWorkingSet(procs[i].Handle)) trimmed++;
                    }
                }
                catch { }
                finally
                {
                    try { procs[i].Dispose(); } catch { }
                }
            }
            try { GC.Collect(); GC.WaitForPendingFinalizers(); EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }

            double afterUsed; int afterPct;
            ReadMemoryStatus(out afterUsed, out totalGb, out afterPct);
            double freedMb = Math.Max(0, Math.Round((beforeUsed - afterUsed) * 1024.0, 0));
            AppLogger.Audit("MEMORY", string.Format("一键清理内存完成：处理 {0} 个进程，释放约 {1:F0} MB ({2}% -> {3}%)", trimmed, freedMb, beforePct, afterPct));
            return HardwareOpResult.Ok(string.Format("内存清理完成：释放约 {0:F0} MB（当前占用 {1}%）", freedMb, afterPct));
        }

        public static string GetActiveWindowsPowerPlanKey()
        {
            if (BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UsePowerOverlay)
            {
                string ovKey;
                if (TryGetPowerOverlayKey(out ovKey)) return ovKey;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,"powercfg.exe"), "/GETACTIVESCHEME")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(psi))
                {
                    string outTxt = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(2000);
                    string low = outTxt.ToLowerInvariant();
                    if (low.Contains(GUID_POWER_SAVER)) return "power_saver";
                    if (low.Contains(GUID_HIGH_PERF)) return "high_performance";
                    string ovKey;
                    if (TryGetPowerOverlayKey(out ovKey)) return ovKey;
                    return "balanced";
                }
            }
            catch { return "balanced"; }
        }

        private static bool TryGetPowerOverlayKey(out string key)
        {
            key = "balanced";
            try
            {
                Guid cur;
                if (PowerGetEffectiveOverlayScheme(out cur) == 0)
                {
                    if (cur == OVERLAY_POWER_SAVER) { key = "power_saver"; return true; }
                    if (cur == OVERLAY_BEST_PERF) { key = "high_performance"; return true; }
                    key = "balanced";
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TrySetPowerOverlay(string key, out string displayName)
        {
            Guid g = OVERLAY_BALANCED;
            displayName = "平衡";
            if (key == "power_saver") { g = OVERLAY_POWER_SAVER; displayName = "最佳能效"; }
            else if (key == "high_performance") { g = OVERLAY_BEST_PERF; displayName = "最佳性能"; }
            try
            {
                return PowerSetActiveOverlayScheme(ref g) == 0;
            }
            catch
            {
                return false;
            }
        }

        public static HardwareOpResult SetWindowsPowerPlan(string key)
        {
            if (string.IsNullOrEmpty(key)) return HardwareOpResult.Ok("保持当前电源计划");

            if (BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UsePowerOverlay)
            {
                string ovName;
                if (TrySetPowerOverlay(key, out ovName))
                {
                    AppLogger.Audit("POWER", "Windows 11 电源模式 (Power Overlay) 已切换为: " + ovName);
                    return HardwareOpResult.Ok("Windows 电源模式已切换为：" + ovName);
                }
            }

            string guid = GUID_BALANCED;
            string name = "平衡";
            if (key == "power_saver") { guid = GUID_POWER_SAVER; name = "节能"; }
            else if (key == "high_performance") { guid = GUID_HIGH_PERF; name = "高性能"; }

            try
            {
                int rc = RunPowerCfg("/SETACTIVE " + guid);
                if (rc != 0 && key == "high_performance")
                {
                    // 某些 Win11 Modern Standby 机型未激活高性能 GUID，回退创建或使用 Win11 Power Overlay
                    RunPowerCfg("/DUPLICATESCHEME " + guid);
                    rc = RunPowerCfg("/SETACTIVE " + guid);
                }
                if (rc == 0)
                {
                    AppLogger.Audit("POWER", "Windows 电源计划已切换为: " + name);
                    return HardwareOpResult.Ok("Windows 电源计划已切换为：" + name);
                }
                string fallbackOv;
                if (TrySetPowerOverlay(key, out fallbackOv))
                {
                    AppLogger.Audit("POWER", "经典电源计划不可用，已回退切换 Win11 电源模式: " + fallbackOv);
                    return HardwareOpResult.Ok("Windows 电源模式已切换为：" + fallbackOv);
                }
                return HardwareOpResult.Fail("切换电源计划失败（Modern Standby 机型可能仅支持平衡模式）", "rc=" + rc);
            }
            catch (Exception ex)
            {
                return HardwareOpResult.Fail("调用 powercfg 失败", ex.Message);
            }
        }

        private static int RunPowerCfg(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,"powercfg.exe"), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit(3000);
                return p.ExitCode;
            }
        }

        public static bool IsKeyToggled(int vk)
        {
            return (GetKeyState(vk) & 0x0001) != 0;
        }

        public static void ToggleVirtualKey(int vk)
        {
            try
            {
                keybd_event((byte)vk, 0x45, 0x0001, UIntPtr.Zero);
                keybd_event((byte)vk, 0x45, 0x0001 | 0x0002, UIntPtr.Zero);
            }
            catch { }
        }

        public static bool GetTouchpadEnabled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("Enabled");
                        if (v != null) return Convert.ToInt32(v) != 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static HardwareOpResult SetTouchpadEnabled(bool enabled)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status"))
                {
                    if (k != null) k.SetValue("Enabled", enabled ? 1 : 0, RegistryValueKind.DWord);
                }
                AppLogger.Audit("INPUT", enabled ? "精确式触摸板已设为启用" : "精确式触摸板已设为禁用");
                return HardwareOpResult.Ok(enabled ? "触摸板状态已设为启用" : "触摸板状态已设为禁用（部分机型需 Fn 键协同）");
            }
            catch (Exception ex)
            {
                return HardwareOpResult.Fail("写入触摸板状态失败", ex.Message);
            }
        }
    }
}
