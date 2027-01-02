using System;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    public class EcSnapshotData
    {
        public int CpuTempC { get; set; }
        public int RtmpC { get; set; }
        public int GpuTempC { get; set; }
        public int IrTempC { get; set; }
        public int Srp1 { get; set; }
        public int Srp2 { get; set; }
        public int Ospl { get; set; }
        public int Ospt { get; set; }
        public byte HpCm { get; set; }
        public byte Ec51 { get; set; }
        public byte Ec62 { get; set; }
        public byte EcEc { get; set; }
        public int Fan1Rpm { get; set; }
        public int Fan2Rpm { get; set; }
    }

    public class CpuMsrSample
    {
        public double PackageWatts { get; set; }
        public int EstFreqMhz { get; set; }
        public int CppcMinPerf { get; set; }
        public int CppcMaxPerf { get; set; }
        public int CppcEpp { get; set; }
    }

    internal static class PawnIoDll
    {
        private static bool _loaded;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string path);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        public static extern UIntPtr SetThreadAffinityMask(IntPtr hThread, UIntPtr mask);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        public static extern int pawnio_open(out IntPtr handle);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        public static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int pawnio_execute(
            IntPtr handle, string name,
            ulong[] input, UIntPtr inSize,
            ulong[] output, UIntPtr outSize,
            out UIntPtr returnSize);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        public static extern int pawnio_close(IntPtr handle);

        public static string ResolveDllPath()
        {
            try
            {
                if (File.Exists(HardwareConstants.PawnDllPath)) return HardwareConstants.PawnDllPath;
            }
            catch { }
            string[] regPaths = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"
            };
            for (int i = 0; i < regPaths.Length; i++)
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(regPaths[i]))
                    {
                        if (k == null) continue;
                        string loc = k.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc))
                        {
                            string cand = Path.Combine(loc.Trim().Trim('"'), "PawnIOLib.dll");
                            if (File.Exists(cand)) return cand;
                        }
                    }
                }
                catch { }
            }
            try
            {
                string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PawnIOLib.dll");
                if (File.Exists(local)) return local;
            }
            catch { }
            return null;
        }

        public static bool IsDriverInstalled()
        {
            return !string.IsNullOrEmpty(ResolveDllPath());
        }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            string dllPath = ResolveDllPath();
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath))
                throw new FileNotFoundException("未安装 PawnIO 驱动（未找到 PawnIOLib.dll，请先安装 https://pawnio.eu/）");
            IntPtr h = LoadLibrary(dllPath);
            if (h == IntPtr.Zero)
                throw new InvalidOperationException("LoadLibrary(PawnIOLib.dll) 失败，Win32=" + Marshal.GetLastWin32Error());
            _loaded = true;
        }
    }

    internal class PawnModuleHandle : IDisposable
    {
        private IntPtr _handle;
        private readonly object _lock = new object();

        public PawnModuleHandle(string moduleFileName)
        {
            PawnIoDll.EnsureLoaded();
            string path = ResolveModulePath(moduleFileName);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("未找到 PawnIO 模块: " + moduleFileName);

            int hr = PawnIoDll.pawnio_open(out _handle);
            if (hr != 0)
                throw new UnauthorizedAccessException(string.Format("pawnio_open 失败: 0x{0:X8}", hr));

            byte[] blob = File.ReadAllBytes(path);
            hr = PawnIoDll.pawnio_load(_handle, blob, (UIntPtr)blob.Length);
            if (hr != 0)
            {
                PawnIoDll.pawnio_close(_handle);
                _handle = IntPtr.Zero;
                throw new InvalidOperationException(string.Format("pawnio_load({0}) 失败: 0x{1:X8}", moduleFileName, hr));
            }
        }

        public int ExecuteHr(string fn, ulong[] inputs, int outCount, out ulong[] outputs, out int got)
        {
            lock (_lock)
            {
                if (_handle == IntPtr.Zero)
                {
                    outputs = new ulong[1];
                    got = 0;
                    return -1;
                }
                ulong[] inArr = (inputs != null && inputs.Length > 0) ? inputs : new ulong[1];
                int inLen = (inputs != null) ? inputs.Length : 0;
                ulong[] outArr = new ulong[Math.Max(1, outCount)];
                UIntPtr retSize;
                int hr = PawnIoDll.pawnio_execute(_handle, fn, inArr, (UIntPtr)inLen, outArr, (UIntPtr)outCount, out retSize);
                outputs = outArr;
                got = (int)retSize.ToUInt64();
                return hr;
            }
        }

        internal static string ResolveModulePath(string moduleFileName)
        {
            string dllPath = PawnIoDll.ResolveDllPath();
            string dllDirMod = !string.IsNullOrEmpty(dllPath) ? Path.Combine(Path.GetDirectoryName(dllPath), "modules") : null;
            string[] dirs = new string[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "PawnModules"),
                dllDirMod,
                @"C:\Program Files\PawnIO\modules",
                HardwareConstants.PawnModulesDir
            };
            for (int i = 0; i < dirs.Length; i++)
            {
                if (string.IsNullOrEmpty(dirs[i])) continue;
                try
                {
                    string candidate = Path.Combine(dirs[i], moduleFileName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_handle != IntPtr.Zero)
                {
                    try { PawnIoDll.pawnio_close(_handle); } catch { }
                    _handle = IntPtr.Zero;
                }
            }
        }
    }

    /// <summary>
    /// PawnIO 签名内核驱动统一硬件层（AMD Zen 5 SMN 温度 + CPPC/RAPL MSR + Fire Range SMU）。
    /// 安全铁律：
    ///   - 严格白名单：MSR 写入仅允许 AMD 0xC00102B3 (CPPC_REQ) 与 Intel 0x610 (封装功耗墙，仅由 IntelPowerLimitGuard 调用)，绝不写 P-State 表 0xC0010064！
    ///   - 彻底禁止裸 EC 端口 (0x62/0x66) 后台轮询，杜绝与 Windows ACPI.sys 抢占引发 ACPI ID=13/15 与伪断电；
    ///   - SMU/SMN 访问强制持有 Global\Access_PCI 互斥锁。
    /// </summary>
    public class PawnIoHal : IDisposable, IPackageLimitPort
    {
        private const uint SMN_THM_TCON_CUR_TMP = 0x00059800;

        private const uint MSR_AMD_MPERF = 0xC00000E7;
        private const uint MSR_AMD_APERF = 0xC00000E8;
        private const uint MSR_AMD_PWR_UNIT = 0xC0010299;
        private const uint MSR_AMD_PKG_ENERGY = 0xC001029B;
        private const uint MSR_AMD_CPPC_REQ = 0xC00102B3;

        // Intel MSR 常量：除 0x610 封装功耗墙外一律只读，禁止写入电压、倍频与温度目标
        private const uint MSR_INTEL_MPERF = 0x000000E7;
        private const uint MSR_INTEL_APERF = 0x000000E8;
        private const uint MSR_INTEL_TEMP_TARGET = 0x000001A2;
        private const uint MSR_INTEL_PKG_THERM_STATUS = 0x000001B1;
        private const uint MSR_INTEL_RAPL_PWR_UNIT = 0x00000606;
        private const uint MSR_INTEL_PKG_POWER_LIMIT = 0x00000610;
        private const uint MSR_INTEL_PKG_ENERGY_STATUS = 0x00000611;
        private const uint MSR_INTEL_HWP_REQUEST = 0x00000774;

        private PawnModuleHandle _amdMod;
        private PawnModuleHandle _intelMod;
        private PawnModuleHandle _smuMod;
        private bool _isIntelPlatform;
        private ulong _intelTempTargetRaw;
        private string _lastInitError = "";

        private readonly ChannelCircuitBreaker _ecBreaker = new ChannelCircuitBreaker("CPU_TEMP", 3);
        private readonly ChannelCircuitBreaker _msrBreaker = new ChannelCircuitBreaker("PawnIO_MSR", 3);
        private readonly ChannelCircuitBreaker _smuBreaker = new ChannelCircuitBreaker("PawnIO_SMU", 3);

        // RAPL / APERF 差分采样缓存
        private bool _hasPrevEnergy;
        private uint _prevEnergyRaw;
        private ulong _prevMperf;
        private ulong _prevAperf;
        private DateTime _prevSampleUtc;
        private double _energyUnit = 0.0;
        private double _baseClockMhz = 2500.0;

        public ChannelCircuitBreaker EcBreaker { get { return _ecBreaker; } }
        public ChannelCircuitBreaker MsrBreaker { get { return _msrBreaker; } }
        public ChannelCircuitBreaker SmuBreaker { get { return _smuBreaker; } }

        // EcReady 映射至安全无冲突的 CPU 温度通道（AMD SMN 或 Intel 只读 MSR，零裸 EC 端口访问）
        public bool EcReady { get { return _isIntelPlatform ? (_intelMod != null) : (_smuMod != null); } }
        public bool MsrReady { get { return _isIntelPlatform ? (_intelMod != null) : (_amdMod != null); } }
        public bool SmuReady { get { return !_isIntelPlatform && _smuMod != null; } }
        public bool IsIntelPlatform { get { return _isIntelPlatform; } }
        public bool IsDriverInstalled { get { return PawnIoDll.IsDriverInstalled(); } }
        public string LastInitError { get { return _lastInitError; } }
        public string SmuVersionStr { get; private set; }
        public int SmuCodeNameId { get; private set; }
        public int BaseClockMhz { get { return (int)Math.Round(_baseClockMhz); } }

        public string DiagnosticSummary
        {
            get
            {
                if (_isIntelPlatform)
                {
                    if (MsrReady) return "已连接 · IntelMSR 温度/功耗遥测与功耗墙核对正常";
                    if (!IsDriverInstalled) return "未安装 PawnIO 驱动（已自动启用 Windows 原生无驱频率/功耗遥测；可选安装 pawnio.eu 提升测温响应）";
                    return "PawnIO 已安装但 IntelMSR.bin 未就绪：" + (string.IsNullOrEmpty(_lastInitError) ? "请确认管理员权限与 modules 目录完整" : _lastInitError);
                }
                if (MsrReady && SmuReady)
                    return string.Format("已连接 · AMDFamily17 + RyzenSMU ({0}) 正常", SmuVersionStr);
                if (!IsDriverInstalled)
                    return "未安装 PawnIO 内核驱动 — 风扇/功耗控制不依赖此驱动，但 AMD RyzenSMU、SMN 温度、CPPC 限频与降压需先安装 pawnio.eu（AXION 已自带全部官方模块）";
                return "PawnIO 驱动已安装但模块未完全连接：" + (string.IsNullOrEmpty(_lastInitError) ? "请检查管理员权限或模块目录" : _lastInitError);
            }
        }

        public static bool HasBundledModule(string moduleFileName)
        {
            return !string.IsNullOrEmpty(PawnModuleHandle.ResolveModulePath(moduleFileName));
        }

        public PawnIoHal()
        {
            SmuVersionStr = "--";
        }

        public void Reinitialize()
        {
            Dispose();
            _hasPrevEnergy = false;
            _ecBreaker.Reset();
            _msrBreaker.Reset();
            _smuBreaker.Reset();
            SmuVersionStr = "--";
            SmuCodeNameId = 0;
            InitializeAll();
        }

        public void InitializeAll()
        {
            _isIntelPlatform = BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.IsIntel;
            _baseClockMhz = QueryCpuBaseClockMhz();
            _lastInitError = "";

            if (!PawnIoDll.IsDriverInstalled())
            {
                _lastInitError = "未安装 PawnIO 驱动 (C:\\Program Files\\PawnIO\\PawnIOLib.dll)";
                AppLogger.Warn("PAWNIO", _lastInitError + "；将使用 HP WMI + Windows 原生无驱回退遥测。如需 RyzenSMU/CPPC/精准 SMN 温度请安装 https://pawnio.eu/");
                return;
            }

            if (_isIntelPlatform)
            {
                AppLogger.Info("PAWNIO", "检测到 Intel 平台，启用 IntelMSR.bin 遥测与功耗墙核对（仅允许写 0x610，禁用 AMD SMU/CPPC 与其他 MSR 写入）");
                try
                {
                    _intelMod = new PawnModuleHandle("IntelMSR.bin");
                    ulong pwrUnit;
                    if (TryReadIntelMsrInternal(MSR_INTEL_RAPL_PWR_UNIT, 0, out pwrUnit))
                    {
                        int esu = (int)((pwrUnit >> 8) & 0x1F);
                        _energyUnit = Math.Pow(0.5, esu);
                    }
                    TryReadIntelMsrInternal(MSR_INTEL_TEMP_TARGET, 0, out _intelTempTargetRaw);
                    _msrBreaker.RecordSuccess();
                    _ecBreaker.RecordSuccess();
                    int pkgT;
                    if (TryReadIntelPackageTempC(out pkgT))
                        AppLogger.Info("PAWNIO", string.Format("IntelMSR.bin 加载成功 (基准频率={0} MHz, 封装温度={1}°C)", BaseClockMhz, pkgT));
                    else
                        AppLogger.Info("PAWNIO", string.Format("IntelMSR.bin 加载成功 (基准频率={0} MHz, 温度将回退至 ACPI RTMP)", BaseClockMhz));
                }
                catch (Exception ex)
                {
                    _lastInitError = ex.Message;
                    AppLogger.Warn("PAWNIO", "IntelMSR.bin 未就绪，将使用 ACPI RTMP 只读遥测", ex.Message);
                }
                return;
            }

            AppLogger.Info("PAWNIO", "已禁用裸 EC (0x62/0x66) 端口轮询，CPU 温度改由 AMD Zen 5 SMN + ACPI WMI 安全通道提供");

            try
            {
                _amdMod = new PawnModuleHandle("AMDFamily17.bin");
                ulong pwrUnit;
                if (TryReadMsrInternal(MSR_AMD_PWR_UNIT, 0, out pwrUnit))
                {
                    int esu = (int)((pwrUnit >> 8) & 0x1F);
                    _energyUnit = Math.Pow(0.5, esu);
                }
                _msrBreaker.RecordSuccess();
                AppLogger.Info("PAWNIO", string.Format("AMDFamily17.bin 加载成功 (基准频率={0} MHz)", BaseClockMhz));
            }
            catch (Exception ex)
            {
                _lastInitError = ex.Message;
                AppLogger.Warn("PAWNIO", "AMDFamily17.bin 加载失败", ex.Message);
            }

            try
            {
                _smuMod = new PawnModuleHandle("RyzenSMU.bin");
                ProbeSmuVersion();
                _smuBreaker.RecordSuccess();
                int smnT;
                if (TryReadCpuSmnTempC(out smnT))
                {
                    AppLogger.Info("PAWNIO", string.Format("RyzenSMU.bin 加载成功 (code_name={0}, SMU={1}, SMN Tctl={2}°C)", SmuCodeNameId, SmuVersionStr, smnT));
                }
                else
                {
                    _ecBreaker.RecordSuccess();
                    AppLogger.Info("PAWNIO", string.Format("RyzenSMU.bin 加载成功 (code_name={0}, SMU={1}, SMN 温度将回退至 ACPI RTMP)", SmuCodeNameId, SmuVersionStr));
                }
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(_lastInitError)) _lastInitError = ex.Message;
                else _lastInitError = _lastInitError + "；" + ex.Message;
                AppLogger.Warn("PAWNIO", "RyzenSMU.bin 加载失败", ex.Message);
            }
        }

        /// <summary>
        /// 解码 Intel IA32_TEMPERATURE_TARGET (0x1A2) + IA32_PACKAGE_THERM_STATUS (0x1B1) 封装温度。
        /// </summary>
        public static bool DecodeIntelPackageTempC(ulong tempTargetMsr, ulong pkgThermStatusMsr, out int tempC)
        {
            tempC = 0;
            // bit 31 = Reading Valid
            if ((pkgThermStatusMsr & (1UL << 31)) == 0UL) return false;
            int tjMax = (int)((tempTargetMsr >> 16) & 0xFFUL);
            if (tjMax < 80 || tjMax > 125) tjMax = 105;
            int dts = (int)((pkgThermStatusMsr >> 16) & 0x7FUL);
            int t = tjMax - dts;
            if (t < 10 || t > 125) return false;
            tempC = t;
            return true;
        }

        /// <summary>
        /// 解码 Intel MSR_RAPL_POWER_UNIT (0x606) + MSR_PKG_POWER_LIMIT (0x610) 只读 PL1/PL2 与锁定位。
        /// </summary>
        public static bool DecodeIntelPowerLimits(ulong raplUnitMsr, ulong pkgPowerLimitMsr, out int pl1W, out int pl2W, out bool locked)
        {
            pl1W = 0; pl2W = 0; locked = false;
            int puExp = (int)(raplUnitMsr & 0xFUL);
            if (puExp > 15) return false;
            double powerUnit = Math.Pow(0.5, puExp);
            int rawPl1 = (int)(pkgPowerLimitMsr & 0x7FFFUL);
            int rawPl2 = (int)((pkgPowerLimitMsr >> 32) & 0x7FFFUL);
            locked = ((pkgPowerLimitMsr >> 63) & 1UL) != 0UL;
            pl1W = (int)Math.Round(rawPl1 * powerUnit);
            pl2W = (int)Math.Round(rawPl2 * powerUnit);
            return pl1W > 0 || pl2W > 0;
        }

        private bool TryReadIntelPackageTempC(out int tempC)
        {
            tempC = 0;
            if (_intelMod == null) return false;
            string blocked;
            if (!_ecBreaker.AllowAttempt(out blocked)) return false;
            try
            {
                ulong status;
                if (!TryReadIntelMsrInternal(MSR_INTEL_PKG_THERM_STATUS, 0, out status)) return false;
                if (DecodeIntelPackageTempC(_intelTempTargetRaw, status, out tempC))
                {
                    _ecBreaker.RecordSuccess();
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                _ecBreaker.RecordFailure(ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 解码 AMD Family 17h/19h/1Ah (Zen 1~Zen 5 / 9955HX) SMN THM_TCON_CUR_TMP (0x00059800) 温度寄存器。
        /// 遵循 Linux k10temp 规范：bit[31:21] * 0.125°C，若 bit[19]=1 则减去 49°C 偏移。
        /// </summary>
        public static bool DecodeAmdSmnTempC(uint rawReg, out int tempC)
        {
            tempC = 0;
            if (rawReg == 0u || rawReg == 0xFFFFFFFFu) return false;
            double tctl = ((rawReg >> 21) & 0x7FFu) * 0.125;
            if ((rawReg & (1u << 19)) != 0u) tctl -= 49.0;
            if (tctl < 10.0 || tctl > 120.0) return false;
            tempC = (int)Math.Round(tctl);
            return true;
        }

        /// <summary>
        /// 通过 PCI SMN 读取 9955HX 实时封装温度（完全不接触 EC 0x62/0x66 端口，与 ACPI.sys 零冲突）。
        /// </summary>
        public bool TryReadCpuSmnTempC(out int tempC)
        {
            tempC = 0;
            if (_isIntelPlatform) return TryReadIntelPackageTempC(out tempC);
            if (_smuMod == null) return false;
            string blocked;
            if (!_ecBreaker.AllowAttempt(out blocked)) return false;

            using (Mutex mtx = new Mutex(false, @"Global\Access_PCI"))
            {
                bool locked = false;
                try
                {
                    try { locked = mtx.WaitOne(1000); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) return false;

                    uint raw;
                    if (!ReadSmuReg(SMN_THM_TCON_CUR_TMP, out raw)) return false;
                    if (DecodeAmdSmnTempC(raw, out tempC))
                    {
                        _ecBreaker.RecordSuccess();
                        return true;
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    _ecBreaker.RecordFailure(ex.Message);
                    return false;
                }
                finally
                {
                    if (locked) { try { mtx.ReleaseMutex(); } catch { } }
                }
            }
        }

        // 裸 EC 端口 (0x62/0x66) 已永久禁用以防止与 Windows ACPI.sys 并发抢占引发 ACPI ID=13/15 与伪交流电闪断。
        public bool TryReadEcByte(int offset, out byte value)
        {
            value = 0;
            return false;
        }

        public bool TryReadEcSnapshot(out EcSnapshotData snap)
        {
            snap = new EcSnapshotData();
            return false;
        }

        public static double QueryCpuBaseClockMhz()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            if (mo["MaxClockSpeed"] != null)
                            {
                                double mhz = Convert.ToDouble(mo["MaxClockSpeed"]);
                                if (mhz >= 800.0 && mhz <= 6000.0) return mhz;
                            }
                            break;
                        }
                    }
                }
            }
            catch { }
            return 2500.0;
        }

        public static int ComputeEstFreqMhz(ulong dA, ulong dM, double baseClockMhz)
        {
            if (dM == 0 || baseClockMhz < 800.0 || baseClockMhz > 6000.0) return 0;
            double ratio = (double)dA / (double)dM;
            int est = (int)Math.Round(ratio * baseClockMhz);
            return (est >= 400 && est <= 6200) ? est : 0;
        }

        // ─── CPU MSR：AMD (RAPL + APERF/MPERF + CPPC) / Intel 严格只读 (RAPL + APERF/MPERF + HWP) ───
        public bool TrySampleCpuMsr(out CpuMsrSample sample)
        {
            sample = new CpuMsrSample();
            if (_isIntelPlatform) return TrySampleIntelMsr(out sample);
            if (_amdMod == null) return false;
            string blocked;
            if (!_msrBreaker.AllowAttempt(out blocked)) return false;

            try
            {
                ulong reqVal, engVal, mperf, aperf;
                if (!TryReadMsrInternal(MSR_AMD_CPPC_REQ, 0, out reqVal))
                {
                    _msrBreaker.RecordFailure("读取 CPPC_REQ 失败");
                    return false;
                }
                sample.CppcMaxPerf = (int)(reqVal & 0xFF);
                sample.CppcMinPerf = (int)((reqVal >> 8) & 0xFF);
                sample.CppcEpp = (int)((reqVal >> 24) & 0xFF);

                DateTime now = DateTime.UtcNow;
                bool gotE = TryReadMsrInternal(MSR_AMD_PKG_ENERGY, 0, out engVal);
                bool gotM = TryReadMsrInternal(MSR_AMD_MPERF, 0, out mperf);
                bool gotA = TryReadMsrInternal(MSR_AMD_APERF, 0, out aperf);

                if (gotE && gotM && gotA)
                {
                    uint curE = (uint)(engVal & 0xFFFFFFFFUL);
                    if (_hasPrevEnergy)
                    {
                        double dt = (now - _prevSampleUtc).TotalSeconds;
                        if (dt >= 0.25 && dt <= 10.0 && _energyUnit > 0)
                        {
                            uint dE = unchecked(curE - _prevEnergyRaw);
                            sample.PackageWatts = Math.Round((dE * _energyUnit) / dt, 1);
                            ulong dM = unchecked(mperf - _prevMperf);
                            ulong dA = unchecked(aperf - _prevAperf);
                            int est = ComputeEstFreqMhz(dA, dM, _baseClockMhz);
                            if (est > 0) sample.EstFreqMhz = est;
                        }
                    }
                    _prevEnergyRaw = curE;
                    _prevMperf = mperf;
                    _prevAperf = aperf;
                    _prevSampleUtc = now;
                    _hasPrevEnergy = true;
                }

                _msrBreaker.RecordSuccess();
                return true;
            }
            catch (Exception ex)
            {
                _msrBreaker.RecordFailure(ex.Message);
                return false;
            }
        }

        private bool TrySampleIntelMsr(out CpuMsrSample sample)
        {
            sample = new CpuMsrSample();
            if (_intelMod == null) return false;
            string blocked;
            if (!_msrBreaker.AllowAttempt(out blocked)) return false;

            try
            {
                ulong hwpVal;
                if (TryReadIntelMsrInternal(MSR_INTEL_HWP_REQUEST, 0, out hwpVal))
                {
                    sample.CppcMinPerf = (int)(hwpVal & 0xFF);
                    sample.CppcMaxPerf = (int)((hwpVal >> 8) & 0xFF);
                    sample.CppcEpp = (int)((hwpVal >> 24) & 0xFF);
                }

                DateTime now = DateTime.UtcNow;
                ulong engVal, mperf, aperf;
                bool gotE = TryReadIntelMsrInternal(MSR_INTEL_PKG_ENERGY_STATUS, 0, out engVal);
                bool gotM = TryReadIntelMsrInternal(MSR_INTEL_MPERF, 0, out mperf);
                bool gotA = TryReadIntelMsrInternal(MSR_INTEL_APERF, 0, out aperf);
                if (!gotE && !gotM && !gotA)
                {
                    _msrBreaker.RecordFailure("读取 Intel RAPL/APERF MSR 失败");
                    return false;
                }

                if (gotE && gotM && gotA)
                {
                    uint curE = (uint)(engVal & 0xFFFFFFFFUL);
                    if (_hasPrevEnergy)
                    {
                        double dt = (now - _prevSampleUtc).TotalSeconds;
                        if (dt >= 0.25 && dt <= 10.0 && _energyUnit > 0)
                        {
                            uint dE = unchecked(curE - _prevEnergyRaw);
                            sample.PackageWatts = Math.Round((dE * _energyUnit) / dt, 1);
                            ulong dM = unchecked(mperf - _prevMperf);
                            ulong dA = unchecked(aperf - _prevAperf);
                            int est = ComputeEstFreqMhz(dA, dM, _baseClockMhz);
                            if (est > 0) sample.EstFreqMhz = est;
                        }
                    }
                    _prevEnergyRaw = curE;
                    _prevMperf = mperf;
                    _prevAperf = aperf;
                    _prevSampleUtc = now;
                    _hasPrevEnergy = true;
                }

                _msrBreaker.RecordSuccess();
                return true;
            }
            catch (Exception ex)
            {
                _msrBreaker.RecordFailure(ex.Message);
                return false;
            }
        }

        public HardwareOpResult ApplyCppcLimitAllCores(int minPerf, int maxPerf, int epp)
        {
            if (_isIntelPlatform || (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCppc))
                return HardwareOpResult.Fail("当前 Intel 平台不使用 AMD CPPC MSR，频率由功耗墙与 Windows 电源模式控制");
            if (_amdMod == null)
                return HardwareOpResult.Fail("AMDFamily17 PawnIO 模块未就绪");
            string blocked;
            if (!_msrBreaker.AllowAttempt(out blocked))
                return HardwareOpResult.Fail(blocked);

            byte sMin, sMax, sEpp;
            string warn;
            SafetyGuard.ValidateCppc(minPerf, maxPerf, epp, out sMin, out sMax, out sEpp, out warn);
            if (!string.IsNullOrEmpty(warn)) AppLogger.Warn("SAFETY", warn);

            int ncpu = Math.Min(Environment.ProcessorCount, 64);
            int okCores = 0;
            try
            {
                for (int c = 0; c < ncpu; c++)
                {
                    ulong cur;
                    if (!TryReadMsrInternal(MSR_AMD_CPPC_REQ, c, out cur)) continue;
                    // 保留 des_perf (byte2) 与高 32 位，仅更新 max(byte0)、min(byte1)、epp(byte3)
                    ulong next = (cur & ~0xFF00FFFFUL)
                        | (ulong)sMax
                        | ((ulong)sMin << 8)
                        | ((ulong)sEpp << 24);
                    if (TryWriteCppcReqOnly(next, c)) okCores++;
                }
                if (okCores == 0)
                {
                    _msrBreaker.RecordFailure("全核写入 CPPC_REQ 均失败");
                    return HardwareOpResult.Fail("写入 CPPC 频率限制失败（0 核成功）");
                }
                _msrBreaker.RecordSuccess();
                AppLogger.Audit("CPPC", string.Format("全核 CPPC 已生效 ({0}/{1} 线程): Min={2}, Max={3} (~{4} MHz), EPP={5}",
                    okCores, ncpu, sMin, sMax, HardwareConstants.EstimateCppcFreqMhz(sMax), sEpp));
                return HardwareOpResult.Ok(string.Format("CPPC 限频已应用 (~{0} MHz, EPP={1})",
                    HardwareConstants.EstimateCppcFreqMhz(sMax), sEpp));
            }
            catch (Exception ex)
            {
                _msrBreaker.RecordFailure(ex.Message);
                return HardwareOpResult.Fail("应用 CPPC 限频异常", ex.Message);
            }
        }

        private bool TryReadIntelMsrInternal(uint msr, int cpuIdx, out ulong val)
        {
            val = 0;
            if (_intelMod == null || cpuIdx < 0 || cpuIdx >= 64) return false;
            IntPtr thread = PawnIoDll.GetCurrentThread();
            UIntPtr prev = PawnIoDll.SetThreadAffinityMask(thread, (UIntPtr)(1UL << cpuIdx));
            if (prev == UIntPtr.Zero) return false;
            try
            {
                ulong[] o; int g;
                int hr = _intelMod.ExecuteHr("ioctl_read_msr", new ulong[] { msr }, 1, out o, out g);
                if (hr == 0 && g >= 1) { val = o[0]; return true; }
                return false;
            }
            finally
            {
                PawnIoDll.SetThreadAffinityMask(thread, prev);
            }
        }

        bool IPackageLimitPort.Ready { get { return _isIntelPlatform && _intelMod != null; } }

        bool IPackageLimitPort.TryRead(out ulong unitMsr, out ulong limitMsr)
        {
            limitMsr = 0;
            return TryReadIntelMsrInternal(MSR_INTEL_RAPL_PWR_UNIT, 0, out unitMsr)
                && TryReadIntelMsrInternal(MSR_INTEL_PKG_POWER_LIMIT, 0, out limitMsr);
        }

        /// <summary>硬编码白名单写入器：Intel 平台只允许写 MSR_PKG_POWER_LIMIT (0x610)。</summary>
        bool IPackageLimitPort.TryWrite(ulong limitMsr)
        {
            if (!_isIntelPlatform || _intelMod == null) return false;
            ulong[] o; int g;
            return _intelMod.ExecuteHr("ioctl_write_msr", new ulong[] { MSR_INTEL_PKG_POWER_LIMIT, limitMsr }, 0, out o, out g) == 0;
        }

        private bool TryReadMsrInternal(uint msr, int cpuIdx, out ulong val)
        {
            val = 0;
            if (_amdMod == null || cpuIdx < 0 || cpuIdx >= 64) return false;
            IntPtr thread = PawnIoDll.GetCurrentThread();
            UIntPtr prev = PawnIoDll.SetThreadAffinityMask(thread, (UIntPtr)(1UL << cpuIdx));
            if (prev == UIntPtr.Zero) return false;
            try
            {
                ulong[] o; int g;
                int hr = _amdMod.ExecuteHr("ioctl_read_msr", new ulong[] { msr }, 1, out o, out g);
                if (hr == 0 && g >= 1) { val = o[0]; return true; }
                return false;
            }
            finally
            {
                PawnIoDll.SetThreadAffinityMask(thread, prev);
            }
        }

        /// <summary>
        /// 硬编码白名单写入器：物理上仅允许写入 MSR_AMD_CPPC_REQ (0xC00102B3)，杜绝误写 P-State 0xC0010064！
        /// </summary>
        private bool TryWriteCppcReqOnly(ulong val, int cpuIdx)
        {
            if (_amdMod == null || cpuIdx < 0 || cpuIdx >= 64) return false;
            IntPtr thread = PawnIoDll.GetCurrentThread();
            UIntPtr prev = PawnIoDll.SetThreadAffinityMask(thread, (UIntPtr)(1UL << cpuIdx));
            if (prev == UIntPtr.Zero) return false;
            try
            {
                ulong[] o; int g;
                int hr = _amdMod.ExecuteHr("ioctl_write_msr", new ulong[] { MSR_AMD_CPPC_REQ, val }, 0, out o, out g);
                return hr == 0;
            }
            finally
            {
                PawnIoDll.SetThreadAffinityMask(thread, prev);
            }
        }

        // ─── Fire Range (9955HX) RyzenSMU 易失邮箱 ────────────────────
        private void ProbeSmuVersion()
        {
            if (_smuMod == null) return;
            using (Mutex mtx = new Mutex(false, @"Global\Access_PCI"))
            {
                bool locked = false;
                try
                {
                    try { locked = mtx.WaitOne(4000); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) return;
                    ulong[] o; int g;
                    if (_smuMod.ExecuteHr("ioctl_get_code_name", new ulong[0], 1, out o, out g) == 0 && g >= 1)
                        SmuCodeNameId = (int)o[0];
                    if (_smuMod.ExecuteHr("ioctl_get_smu_version", new ulong[0], 1, out o, out g) == 0 && g >= 1)
                    {
                        uint v = (uint)(o[0] & 0xFFFFFFFFUL);
                        SmuVersionStr = string.Format("{0}.{1}.{2}.{3}",
                            (v >> 24) & 0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
                    }
                }
                finally
                {
                    if (locked) { try { mtx.ReleaseMutex(); } catch { } }
                }
            }
        }

        public HardwareOpResult SetAllCoreCo(int offset)
        {
            if (_isIntelPlatform || (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCurveOptimizer))
                return HardwareOpResult.Fail("当前 Intel 平台不支持 AMD Curve Optimizer (SMU)");
            if (_smuMod == null)
                return HardwareOpResult.Fail("RyzenSMU PawnIO 模块未就绪");
            string blocked;
            if (!_smuBreaker.AllowAttempt(out blocked))
                return HardwareOpResult.Fail(blocked);

            int safeOff; bool extraConfirm; string warn;
            SafetyGuard.ValidateCurveOptimizer(offset, out safeOff, out extraConfirm, out warn);
            if (!string.IsNullOrEmpty(warn)) AppLogger.Warn("SAFETY", warn);

            uint encoded = SafetyGuard.EncodeSmuCoValue(safeOff);
            int s1 = SendSmuMailbox(HardwareConstants.SmuMp1Msg, HardwareConstants.SmuMp1Rsp, HardwareConstants.SmuMp1Arg,
                HardwareConstants.SmuCmdMp1AllCoreCo, encoded);
            if (s1 != 1)
            {
                string err = string.Format("SMU MP1(0x36) 返回失败码 0x{0:X}", s1);
                _smuBreaker.RecordFailure(err);
                return HardwareOpResult.Fail("设置全核 CO 失败（MP1 邮箱拒绝）", err);
            }
            int s2 = SendSmuMailbox(HardwareConstants.SmuPsmuMsg, HardwareConstants.SmuPsmuRsp, HardwareConstants.SmuPsmuArg,
                HardwareConstants.SmuCmdPsmuAllCoreCo, encoded);
            if (s2 != 1)
            {
                string err = string.Format("SMU PSMU(0x07) 返回失败码 0x{0:X}", s2);
                _smuBreaker.RecordFailure(err);
                return HardwareOpResult.Fail("设置全核 CO 失败（PSMU 邮箱拒绝）", err);
            }

            _smuBreaker.RecordSuccess();
            AppLogger.Audit("SMU_CO", string.Format("9955HX 全核 CO 已易失写入: {0} (0x{1:X6})", safeOff, encoded));
            return HardwareOpResult.Ok(string.Format("全核 CO 已生效: {0}（重启自动清零）", safeOff));
        }

        public HardwareOpResult SetPerCoreCo(int physicalCoreIndex, int offset)
        {
            if (_isIntelPlatform || (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsAmdCurveOptimizer))
                return HardwareOpResult.Fail("当前 Intel 平台不支持 AMD Curve Optimizer (SMU)");
            if (_smuMod == null)
                return HardwareOpResult.Fail("RyzenSMU PawnIO 模块未就绪");
            string blocked;
            if (!_smuBreaker.AllowAttempt(out blocked))
                return HardwareOpResult.Fail(blocked);

            int safeOff; bool extraConfirm; string warn;
            SafetyGuard.ValidateCurveOptimizer(offset, out safeOff, out extraConfirm, out warn);
            uint arg = SafetyGuard.EncodePerCoreSmuCoArg(physicalCoreIndex, safeOff);

            int s1 = SendSmuMailbox(HardwareConstants.SmuMp1Msg, HardwareConstants.SmuMp1Rsp, HardwareConstants.SmuMp1Arg,
                HardwareConstants.SmuCmdMp1PerCoreCo, arg);
            if (s1 != 1)
            {
                string err = string.Format("Core {0} MP1(0x35) 返回 0x{1:X}", physicalCoreIndex, s1);
                _smuBreaker.RecordFailure(err);
                return HardwareOpResult.Fail(string.Format("设置核心 #{0} CO 失败", physicalCoreIndex), err);
            }
            int s2 = SendSmuMailbox(HardwareConstants.SmuPsmuMsg, HardwareConstants.SmuPsmuRsp, HardwareConstants.SmuPsmuArg,
                HardwareConstants.SmuCmdPsmuPerCoreCo, arg);
            if (s2 != 1)
            {
                string err = string.Format("Core {0} PSMU(0x06) 返回 0x{1:X}", physicalCoreIndex, s2);
                _smuBreaker.RecordFailure(err);
                return HardwareOpResult.Fail(string.Format("设置核心 #{0} CO 失败", physicalCoreIndex), err);
            }

            _smuBreaker.RecordSuccess();
            return HardwareOpResult.Ok(string.Format("核心 #{0} CO={1}", physicalCoreIndex, safeOff));
        }

        private int SendSmuMailbox(uint addrMsg, uint addrRsp, uint addrArg, uint cmd, uint arg0)
        {
            using (Mutex mtx = new Mutex(false, @"Global\Access_PCI"))
            {
                bool locked = false;
                try
                {
                    try { locked = mtx.WaitOne(8000); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) return 0xFC;

                    uint rsp;
                    if (!WaitSmuRspNonZero(addrRsp, out rsp)) return 0xFB;
                    if (!WriteSmuReg(addrRsp, 0)) return 0xFF;
                    for (int i = 0; i < 6; i++)
                    {
                        uint v = (i == 0) ? arg0 : 0u;
                        if (!WriteSmuReg(addrArg + (uint)(i * 4), v)) return 0xFF;
                    }
                    if (!WriteSmuReg(addrMsg, cmd)) return 0xFF;
                    if (!WaitSmuRspNonZero(addrRsp, out rsp)) return 0xFB;
                    return (int)rsp;
                }
                catch
                {
                    return 0xFF;
                }
                finally
                {
                    if (locked) { try { mtx.ReleaseMutex(); } catch { } }
                }
            }
        }

        private bool ReadSmuReg(uint addr, out uint val)
        {
            val = 0;
            ulong[] o; int g;
            int hr = _smuMod.ExecuteHr("ioctl_read_smu_register", new ulong[] { addr }, 1, out o, out g);
            if (hr == 0 && g >= 1) { val = (uint)(o[0] & 0xFFFFFFFFUL); return true; }
            return false;
        }

        private bool WriteSmuReg(uint addr, uint val)
        {
            ulong[] o; int g;
            return _smuMod.ExecuteHr("ioctl_write_smu_register", new ulong[] { addr, val }, 0, out o, out g) == 0;
        }

        private bool WaitSmuRspNonZero(uint addrRsp, out uint rsp)
        {
            rsp = 0;
            for (int i = 0; i < 8192; i++)
            {
                if (ReadSmuReg(addrRsp, out rsp) && rsp != 0) return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_smuMod != null) { _smuMod.Dispose(); _smuMod = null; }
            if (_amdMod != null) { _amdMod.Dispose(); _amdMod = null; }
            if (_intelMod != null) { _intelMod.Dispose(); _intelMod = null; }
        }
    }
}
