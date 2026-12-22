using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Omen8F06Hub.Models;
using Omen8F06Hub.Services;

namespace Omen8F06Hub.Hardware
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

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            if (!File.Exists(HardwareConstants.PawnDllPath))
                throw new FileNotFoundException("未找到 PawnIOLib.dll: " + HardwareConstants.PawnDllPath);
            IntPtr h = LoadLibrary(HardwareConstants.PawnDllPath);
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
            string path = Path.Combine(HardwareConstants.PawnModulesDir, moduleFileName);
            if (!File.Exists(path))
                throw new FileNotFoundException("未找到 PawnIO 模块: " + path);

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
    /// PawnIO 签名内核驱动统一硬件层（EC / AMD CPPC+RAPL MSR / Fire Range SMU）。
    /// 安全铁律：
    ///   - 严格白名单：MSR 写入仅允许 0xC00102B3 (CPPC_REQ)，绝不写 P-State 表 0xC0010064！
    ///   - EC 访问强制持有 Global\Access_EC 互斥锁；
    ///   - SMU 访问强制持有 Global\Access_PCI 互斥锁。
    /// </summary>
    public class PawnIoHal : IDisposable
    {
        private const int EC_DATA = 0x62;
        private const int EC_SC = 0x66;
        private const int OBF = 0x01;
        private const int IBF = 0x02;
        private const int RD_EC = 0x80;
        private const int WR_EC = 0x81;

        private const uint MSR_MPERF = 0xC00000E7;
        private const uint MSR_APERF = 0xC00000E8;
        private const uint MSR_PWR_UNIT = 0xC0010299;
        private const uint MSR_PKG_ENERGY = 0xC001029B;
        private const uint MSR_CPPC_REQ = 0xC00102B3;

        private PawnModuleHandle _ecMod;
        private PawnModuleHandle _amdMod;
        private PawnModuleHandle _smuMod;

        private readonly ChannelCircuitBreaker _ecBreaker = new ChannelCircuitBreaker("PawnIO_EC", 3);
        private readonly ChannelCircuitBreaker _msrBreaker = new ChannelCircuitBreaker("PawnIO_MSR", 3);
        private readonly ChannelCircuitBreaker _smuBreaker = new ChannelCircuitBreaker("PawnIO_SMU", 3);

        // RAPL / APERF 差分采样缓存
        private bool _hasPrevEnergy;
        private uint _prevEnergyRaw;
        private ulong _prevMperf;
        private ulong _prevAperf;
        private DateTime _prevSampleUtc;
        private double _energyUnit = 0.0;

        public ChannelCircuitBreaker EcBreaker { get { return _ecBreaker; } }
        public ChannelCircuitBreaker MsrBreaker { get { return _msrBreaker; } }
        public ChannelCircuitBreaker SmuBreaker { get { return _smuBreaker; } }

        public bool EcReady { get { return _ecMod != null; } }
        public bool MsrReady { get { return _amdMod != null; } }
        public bool SmuReady { get { return _smuMod != null; } }
        public string SmuVersionStr { get; private set; }
        public int SmuCodeNameId { get; private set; }

        public PawnIoHal()
        {
            SmuVersionStr = "--";
        }

        public void InitializeAll()
        {
            try
            {
                _ecMod = new PawnModuleHandle("LpcACPIEC.bin");
                _ecBreaker.RecordSuccess();
                AppLogger.Info("PAWNIO", "LpcACPIEC.bin 加载成功");
            }
            catch (Exception ex)
            {
                AppLogger.Warn("PAWNIO", "LpcACPIEC.bin 加载失败", ex.Message);
            }

            try
            {
                _amdMod = new PawnModuleHandle("AMDFamily17.bin");
                ulong pwrUnit;
                if (TryReadMsrInternal(MSR_PWR_UNIT, 0, out pwrUnit))
                {
                    int esu = (int)((pwrUnit >> 8) & 0x1F);
                    _energyUnit = Math.Pow(0.5, esu);
                }
                _msrBreaker.RecordSuccess();
                AppLogger.Info("PAWNIO", "AMDFamily17.bin 加载成功");
            }
            catch (Exception ex)
            {
                AppLogger.Warn("PAWNIO", "AMDFamily17.bin 加载失败", ex.Message);
            }

            try
            {
                _smuMod = new PawnModuleHandle("RyzenSMU.bin");
                ProbeSmuVersion();
                _smuBreaker.RecordSuccess();
                AppLogger.Info("PAWNIO", string.Format("RyzenSMU.bin 加载成功 (code_name={0}, SMU={1})", SmuCodeNameId, SmuVersionStr));
            }
            catch (Exception ex)
            {
                AppLogger.Warn("PAWNIO", "RyzenSMU.bin 加载失败", ex.Message);
            }
        }

        // ─── EC 只读快照与 8F06 兜底恢复 ──────────────────────────────
        public bool TryReadEcByte(int offset, out byte value)
        {
            value = 0;
            if (_ecMod == null) return false;
            string blocked;
            if (!_ecBreaker.AllowAttempt(out blocked)) return false;

            using (Mutex mtx = new Mutex(false, @"Global\Access_EC"))
            {
                bool locked = false;
                try
                {
                    try { locked = mtx.WaitOne(1500); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) { _ecBreaker.RecordFailure("Global\\Access_EC 超时"); return false; }

                    DrainEc();
                    if (!WaitEcFlag(IBF, false)) return false;
                    PioWrite(EC_SC, RD_EC);
                    if (!WaitEcFlag(IBF, false)) return false;
                    PioWrite(EC_DATA, (byte)(offset & 0xFF));
                    if (!WaitEcFlag(OBF, true)) return false;
                    value = PioRead(EC_DATA);
                    _ecBreaker.RecordSuccess();
                    return true;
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

        public bool TryReadEcSnapshot(out EcSnapshotData snap)
        {
            snap = new EcSnapshotData();
            if (_ecMod == null) return false;
            byte v;
            int okCount = 0;
            if (TryReadEcByte(0x57, out v)) { snap.CpuTempC = v; okCount++; }
            if (TryReadEcByte(0x58, out v)) { snap.RtmpC = v; okCount++; }
            if (TryReadEcByte(0xB7, out v)) { snap.GpuTempC = v; okCount++; }
            if (TryReadEcByte(0x48, out v)) { snap.IrTempC = v; okCount++; }
            if (TryReadEcByte(0x34, out v)) { snap.Srp1 = v; okCount++; }
            if (TryReadEcByte(0x35, out v)) { snap.Srp2 = v; okCount++; }
            if (TryReadEcByte(0x37, out v)) { snap.Ospl = v; okCount++; }
            if (TryReadEcByte(0x38, out v)) { snap.Ospt = v; okCount++; }
            if (TryReadEcByte(0x95, out v)) { snap.HpCm = v; okCount++; }
            if (TryReadEcByte(0x51, out v)) { snap.Ec51 = v; okCount++; }
            if (TryReadEcByte(0x62, out v)) { snap.Ec62 = v; okCount++; }
            if (TryReadEcByte(0xEC, out v)) { snap.EcEc = v; okCount++; }
            byte b0 = 0, b1 = 0, b2 = 0, b3 = 0;
            if (TryReadEcByte(0xB0, out b0) && TryReadEcByte(0xB1, out b1)) snap.Fan1Rpm = (b1 << 8) | b0;
            if (TryReadEcByte(0xB2, out b2) && TryReadEcByte(0xB3, out b3)) snap.Fan2Rpm = (b3 << 8) | b2;
            return okCount >= 4;
        }

        private byte PioRead(int port)
        {
            ulong[] o; int g;
            _ecMod.ExecuteHr("ioctl_pio_read", new ulong[] { (ulong)port }, 1, out o, out g);
            return (byte)(o[0] & 0xFF);
        }

        private void PioWrite(int port, byte val)
        {
            ulong[] o; int g;
            _ecMod.ExecuteHr("ioctl_pio_write", new ulong[] { (ulong)port, (ulong)val }, 0, out o, out g);
        }

        private bool WaitEcFlag(int mask, bool wantSet)
        {
            for (int i = 0; i < 600; i++)
            {
                if (((PioRead(EC_SC) & mask) != 0) == wantSet) return true;
            }
            return false;
        }

        private void DrainEc()
        {
            for (int i = 0; i < 16; i++)
            {
                if ((PioRead(EC_SC) & OBF) == 0) break;
                PioRead(EC_DATA);
            }
        }

        // ─── AMD MSR：RAPL 功耗 + APERF/MPERF 频率 + CPPC 精准限频 ───
        public bool TrySampleCpuMsr(out CpuMsrSample sample)
        {
            sample = new CpuMsrSample();
            if (_amdMod == null) return false;
            string blocked;
            if (!_msrBreaker.AllowAttempt(out blocked)) return false;

            try
            {
                ulong reqVal, engVal, mperf, aperf;
                if (!TryReadMsrInternal(MSR_CPPC_REQ, 0, out reqVal))
                {
                    _msrBreaker.RecordFailure("读取 CPPC_REQ 失败");
                    return false;
                }
                sample.CppcMaxPerf = (int)(reqVal & 0xFF);
                sample.CppcMinPerf = (int)((reqVal >> 8) & 0xFF);
                sample.CppcEpp = (int)((reqVal >> 24) & 0xFF);

                DateTime now = DateTime.UtcNow;
                bool gotE = TryReadMsrInternal(MSR_PKG_ENERGY, 0, out engVal);
                bool gotM = TryReadMsrInternal(MSR_MPERF, 0, out mperf);
                bool gotA = TryReadMsrInternal(MSR_APERF, 0, out aperf);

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
                            if (dM > 0)
                            {
                                double ratio = (double)dA / (double)dM;
                                int est = (int)Math.Round(ratio * 2500.0);
                                if (est >= 400 && est <= 6200) sample.EstFreqMhz = est;
                            }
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
                    if (!TryReadMsrInternal(MSR_CPPC_REQ, c, out cur)) continue;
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
                int hr = _amdMod.ExecuteHr("ioctl_write_msr", new ulong[] { MSR_CPPC_REQ, val }, 0, out o, out g);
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
            if (_ecMod != null) { _ecMod.Dispose(); _ecMod = null; }
        }
    }
}
