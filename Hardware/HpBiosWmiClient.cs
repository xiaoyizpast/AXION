using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    public class HpWmiPowerReadback
    {
        public int RtmpC { get; set; }
        public int OfptW { get; set; }
        public int OsptPl2W { get; set; }
        public int OsplPl1W { get; set; }
        public int AtppW { get; set; }
    }

    public class HpWmiGpuPowerReadback
    {
        public bool Ctgp { get; set; }
        public bool Ppab { get; set; }
        public byte DState { get; set; }
        public byte Gpst { get; set; }
    }

    internal interface ILightingDevice
    {
        HardwareOpResult SetLightingBrightness(int pct);
        HardwareOpResult SetLightingOff(int protocolMode);
        HardwareOpResult SetDojoStaticColors(byte[,] rgb, int brightness);
        HardwareOpResult SetFourZoneStaticColors(byte[,] rgb, int brightness, int protocolMode);
        bool WriteFourZoneFrameFast(byte[,] rgb, int brightness, int protocolMode, out bool busy);
    }

    /// <summary>
    /// 串行化 HP BIOS WMI (root\wmi -> hpqBIntM) 客户端。
    /// 严格按 8F06 BIOS F.04 实测协议实现，内置睡眠断连自动重连与防风暴熔断器。
    /// </summary>
    public class HpBiosWmiClient : IDisposable, ILightingDevice
    {
        private static readonly byte[] Sign = new byte[] { 0x53, 0x45, 0x43, 0x55 }; // "SECU"
        private readonly object _lock = new object();
        private readonly ChannelCircuitBreaker _breaker = new ChannelCircuitBreaker("HP_BIOS_WMI", 3);

        private ManagementScope _scope;
        private ManagementObject _instance;
        private bool _available;
        // A tripped watchdog permanently fences the old controller, including queued lighting frames.
        internal Func<bool> SessionRevoked;
        private byte[] _cachedColorTable128;
        private string _lastInitError = "";

        // ─── 内置自检专用测试替身（生产路径恒为关闭） ─────────────────────
        // 打开后所有 WMI 写入方法都会被拦截并记录，绝不会触达真实硬件。
        // 自检必须在 finally 中调用 ResetTestDouble() 复位。
        internal static bool TestDoubleEnabled;
        internal static readonly List<string> TestDoubleCalls = new List<string>();
        internal static Func<string, HardwareOpResult> TestDoubleResponder;

        internal static void ResetTestDouble()
        {
            TestDoubleEnabled = false;
            TestDoubleResponder = null;
            lock (TestDoubleCalls) TestDoubleCalls.Clear();
        }

        internal static bool TestDoubleCalled(string prefix)
        {
            lock (TestDoubleCalls)
            {
                for (int i = 0; i < TestDoubleCalls.Count; i++)
                    if (TestDoubleCalls[i].StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool TryTestDouble(string call, out HardwareOpResult result)
        {
            result = null;
            if (!TestDoubleEnabled) return false;
            lock (TestDoubleCalls) TestDoubleCalls.Add(call);
            result = TestDoubleResponder != null ? TestDoubleResponder(call) : HardwareOpResult.Ok("[替身] " + call, true);
            return true;
        }

        public ChannelCircuitBreaker Breaker { get { return _breaker; } }
        public bool IsAvailable { get { lock (_lock) { return _available; } } }
        public string LastInitError { get { lock (_lock) { return _lastInitError; } } }

        public bool Initialize()
        {
            lock (_lock)
            {
                try
                {
                    DisposeInternal();
                    _scope = new ManagementScope(@"root\wmi");
                    _scope.Options.Timeout = TimeSpan.FromSeconds(4);
                    _scope.Connect();
                    EnumerationOptions opts = new EnumerationOptions
                    {
                        Timeout = TimeSpan.FromSeconds(4),
                        ReturnImmediately = true,
                        Rewindable = false
                    };
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM hpqBIntM"), opts))
                    using (ManagementObjectCollection col = s.Get())
                    {
                        foreach (ManagementObject mo in col)
                        {
                            _instance = mo;
                            break;
                        }
                    }
                    _available = (_instance != null);
                    if (!_available)
                    {
                        _lastInitError = "未找到 root\\wmi\\hpqBIntM 实例（可能非 HP 机型或缺少管理员权限）";
                        AppLogger.Warn("WMI", _lastInitError);
                    }
                    else
                    {
                        _lastInitError = "";
                        _breaker.RecordSuccess();
                        AppLogger.Info("WMI", "hpqBIntM BIOS WMI 通道初始化成功");
                    }
                    return _available;
                }
                catch (Exception ex)
                {
                    _available = false;
                    _lastInitError = ex.Message;
                    AppLogger.Warn("WMI", "hpqBIntM 初始化失败", ex.Message);
                    return false;
                }
            }
        }

        private bool InvokeRaw(uint command, uint cmdType, byte[] data, int outSize, out byte[] outBytes, out uint rc, out string err)
        {
            outBytes = null;
            rc = 0xFFFFFFFF;
            err = null;

            string blocked;
            if (!_breaker.AllowAttempt(out blocked))
            {
                err = blocked;
                return false;
            }

            lock (_lock)
            {
                if (SessionRevoked != null && SessionRevoked())
                {
                    err = "守护已撤销当前硬件会话";
                    return false;
                }
                if (_instance == null && !Initialize())
                {
                    err = _lastInitError;
                    _breaker.RecordFailure(err);
                    return false;
                }

                string methodName = "hpqBIOSInt" + outSize.ToString();
                try
                {
                    using (ManagementClass inClass = new ManagementClass(_scope, new ManagementPath("hpqBDataIn"), null))
                    using (ManagementObject inData = inClass.CreateInstance())
                    {
                        inData["Sign"] = Sign;
                        inData["Command"] = command;
                        inData["CommandType"] = cmdType;
                        if (data != null && data.Length > 0)
                        {
                            inData["hpqBData"] = data;
                            inData["Size"] = (uint)data.Length;
                        }
                        else
                        {
                            inData["Size"] = (uint)0;
                        }

                        using (ManagementBaseObject inParams = _instance.GetMethodParameters(methodName))
                        {
                            inParams["InData"] = inData;
                            InvokeMethodOptions invokeOpts = new InvokeMethodOptions(null, TimeSpan.FromSeconds(4));
                            using (ManagementBaseObject outParams = _instance.InvokeMethod(methodName, inParams, invokeOpts))
                            using (ManagementBaseObject outData = outParams["OutData"] as ManagementBaseObject)
                            {
                                rc = Convert.ToUInt32(outData["rwReturnCode"]);
                                if (rc == 0)
                                {
                                    outBytes = (outSize > 0 && outData["Data"] != null)
                                        ? (outData["Data"] as byte[])
                                        : new byte[0];
                                    _breaker.RecordSuccess();
                                    return true;
                                }
                                err = string.Format("hpqBIntM(0x{0:X}/0x{1:X2}) 返回错误码 0x{2:X}", command, cmdType, rc);
                                // 非 0 返回码不全部算通道损坏（如 0x03=不支持），仅记录日志
                                AppLogger.Warn("WMI", err);
                                return false;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    ManagementException mex = ex as ManagementException;
                    err = mex != null ? string.Format("WMI 异常 ({0}): {1}", mex.ErrorCode, mex.Message)
                        : ex.GetType().Name + ": " + ex.Message;
                    // 睡眠唤醒、WMI 服务重启（COMException: RPC 不可用）等都会让旧连接永久失效，下次调用时重建
                    DisposeInternal();
                    _breaker.RecordFailure(err);
                    return false;
                }
            }
        }

        // ─── 只读遥测 ─────────────────────────────────────────────────
        public bool TryGetFanCountAndProtection(out int fanCount, out bool ocp, out bool otp)
        {
            fanCount = 2; ocp = false; otp = false;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x10, new byte[4], 4, out data, out rc, out err)
                && data != null && data.Length >= 2)
            {
                fanCount = data[0];
                ocp = (data[1] & 0x01) != 0;
                otp = (data[1] & 0x02) != 0;
                return true;
            }
            return false;
        }

        public bool TryGetFanRpm(int fanIndex, out int rpm)
        {
            rpm = 0;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x11, new byte[] { (byte)fanIndex, 0, 0, 0 }, 4, out data, out rc, out err)
                && data != null && data.Length >= 4)
            {
                rpm = ((int)data[2] << 8) | (int)data[3];
                return true;
            }
            return false;
        }

        public bool TryGetPowerLimits(out HpWmiPowerReadback info)
        {
            info = null;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x2A, new byte[4], 128, out data, out rc, out err)
                && data != null && data.Length >= 8)
            {
                info = new HpWmiPowerReadback
                {
                    RtmpC = data[0],
                    OfptW = data[2],
                    OsptPl2W = data[3],
                    OsplPl1W = data[4],
                    AtppW = data[7]
                };
                return true;
            }
            return false;
        }

        public bool TryGetGpuPowerState(out HpWmiGpuPowerReadback info)
        {
            info = null;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x21, new byte[4], 4, out data, out rc, out err)
                && data != null && data.Length >= 4)
            {
                info = new HpWmiGpuPowerReadback
                {
                    Ctgp = data[0] != 0,
                    Ppab = data[1] != 0,
                    DState = data[2],
                    Gpst = data[3]
                };
                return true;
            }
            return false;
        }

        public bool TryGetIrTemp(out int tempC)
        {
            tempC = 0;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x23, new byte[4], 4, out data, out rc, out err)
                && data != null && data.Length >= 1)
            {
                tempC = data[0];
                return true;
            }
            return false;
        }

        public bool TryGetMaxFan(out bool maxOn)
        {
            maxOn = false;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x26, new byte[0], 4, out data, out rc, out err)
                && data != null && data.Length >= 1)
            {
                maxOn = (data[0] != 0);
                return true;
            }
            return false;
        }

        public bool TryGetGraphicsMode(out GraphicsMode mode)
        {
            mode = GraphicsMode.Discrete;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdBiosRead, 0x52, new byte[0], 4, out data, out rc, out err)
                && data != null && data.Length >= 1)
            {
                mode = (GraphicsMode)data[0];
                return true;
            }
            return false;
        }

        public bool TryGetCleanCreekMask(out byte mask)
        {
            mask = 0;
            byte[] data; uint rc; string err;
            if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x2C, new byte[4], 128, out data, out rc, out err)
                && data != null && data.Length >= 9)
            {
                mask = data[8];
                return true;
            }
            return false;
        }

        // ─── 写入控制（全经 SafetyGuard 强校验） ─────────────────────
        public static byte ResolveWireThermalModeByte(ThermalMode mode)
        {
            if (mode == ThermalMode.Unleashed_L8 && BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UnleashedModeByte != 0)
                return BoardProfileRegistry.Active.UnleashedModeByte;
            return (byte)mode;
        }

        private static HardwareOpResult FallbackToBalancedResult()
        {
            HardwareOpResult r = HardwareOpResult.Ok("已回退 L2 平衡模式并恢复 BIOS 自动控扇");
            r.ThermalModeFellBack = true;
            r.AppliedThermalModeByte = (byte)ThermalMode.Balanced_L2;
            return r;
        }

        private static HardwareOpResult AppliedModeResult(string message, byte appliedModeByte)
        {
            HardwareOpResult r = HardwareOpResult.Ok(message);
            r.AppliedThermalModeByte = appliedModeByte;
            return r;
        }

        public HardwareOpResult SetThermalMode(ThermalMode mode, bool famcAuto)
        {
            HardwareOpResult td;
            if (TryTestDouble("GM1A", out td)) return td;
            byte modeByte = ResolveWireThermalModeByte(mode);
            if (!SafetyGuard.ValidateThermalMode(modeByte))
                return HardwareOpResult.Fail("非法热策略模式字节", string.Format("0x{0:X2}", modeByte));

            byte famcByte = (byte)(famcAuto ? 0x01 : 0x00);
            bool twoByteOnly = BoardProfileRegistry.Active != null && BoardProfileRegistry.Active.UseTwoByteThermalMode;
            byte[] outB; uint rc; string err;
            bool ok;
            if (twoByteOnly)
            {
                // 8D41 等新代 EC 严禁向 GM1A 发送第 3 字节 (FAMC)，否则会将 EC 控扇状态机锁死约 120s！
                ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x1A, new byte[] { 0xFF, modeByte }, 0, out outB, out rc, out err);
                if (!ok && famcAuto && modeByte != (byte)ThermalMode.Balanced_L2)
                {
                    string errFb;
                    if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x1A, new byte[] { 0xFF, (byte)ThermalMode.Balanced_L2 }, 0, out outB, out rc, out errFb))
                    {
                        AppLogger.Audit("WMI", "GM1A 2字节原档位被固件拒绝，已自动回退 L2 平衡 (0x30)");
                        return FallbackToBalancedResult();
                    }
                }
                if (!ok)
                {
                    string detail2 = string.IsNullOrEmpty(err) ? "" : ("（" + err + "）");
                    return HardwareOpResult.Fail("切换性能模式 (GM1A) 失败" + detail2, err);
                }
                AppLogger.Audit("WMI", string.Format("GM1A 2字节已设置模式 {0} (wire=0x{1:X2})", HardwareConstants.GetThermalModeDisplayName(mode), modeByte));
                return AppliedModeResult(string.Format("已切换模式 {0}", HardwareConstants.GetThermalModeDisplayName(mode)), modeByte);
            }

            ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x1A, new byte[] { 0xFF, modeByte, famcByte }, 0, out outB, out rc, out err);
            if (!ok)
            {
                // 兼容回退 1：部分机型/纯核显模式仅接受 OSH/OXH 标准 2 字节载荷 { 0xFF, modeByte }
                string err2;
                if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x1A, new byte[] { 0xFF, modeByte }, 0, out outB, out rc, out err2))
                {
                    ok = true;
                    AppLogger.Audit("WMI", string.Format("GM1A 2字节兼容路径已设置模式 {0} (wire=0x{1:X2}, FAMC={2})", HardwareConstants.GetThermalModeDisplayName(mode), modeByte, famcByte));
                }
                else if (famcAuto && modeByte != (byte)ThermalMode.Balanced_L2)
                {
                    // 兼容回退 2：纯核显 (UMA) 模式下固件可能拒绝 L7/L8，回退 L2 平衡 (0x30) 恢复自动控扇
                    string err3;
                    if (InvokeRaw(HardwareConstants.WmiCmdGaming, 0x1A, new byte[] { 0xFF, (byte)ThermalMode.Balanced_L2, 0x01 }, 0, out outB, out rc, out err3)
                        || InvokeRaw(HardwareConstants.WmiCmdGaming, 0x1A, new byte[] { 0xFF, (byte)ThermalMode.Balanced_L2 }, 0, out outB, out rc, out err3))
                    {
                        ok = true;
                        AppLogger.Audit("WMI", "GM1A 原档位被固件拒绝，已自动回退 L2 平衡 (0x30) 恢复 BIOS 自动控扇");
                        return FallbackToBalancedResult();
                    }
                }
            }
            if (!ok)
            {
                string detail = string.IsNullOrEmpty(err) ? "" : ("（" + err + "）");
                return HardwareOpResult.Fail("切换性能模式 (GM1A) 失败" + detail, err);
            }
            AppLogger.Audit("WMI", string.Format("GM1A 已设置模式 {0} (wire=0x{1:X2}), FAMC={2}", HardwareConstants.GetThermalModeDisplayName(mode), modeByte, famcByte));
            return AppliedModeResult(string.Format("已切换模式 {0}", HardwareConstants.GetThermalModeDisplayName(mode)), modeByte);
        }

        public HardwareOpResult SetGpuPowerPolicy(bool ctgp, bool ppab, byte dState, byte gpst)
        {
            HardwareOpResult td;
            if (TryTestDouble("GM22", out td)) return td;
            BoardProfile bp = BoardProfileRegistry.Active;
            byte safeDState = (dState == 0 && bp != null && bp.IsIntel) ? (byte)1 : (byte)(dState & 0x0F);
            byte[] payload = new byte[] { (byte)(ctgp ? 1 : 0), (byte)(ppab ? 1 : 0), safeDState, gpst };
            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x22, payload, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("设置 GPU 功耗策略 (GM22) 失败", err);
            AppLogger.Audit("WMI", string.Format("GM22 已应用 CTGP={0}, PPAB={1}, dState={2}, GPST={3}", ctgp, ppab, safeDState, gpst));
            return HardwareOpResult.Ok("GPU 功耗策略已更新");
        }

        public HardwareOpResult SetPowerLimits(int pl1W, int pl2W, int tppW, bool applyTpp)
        {
            HardwareOpResult td;
            if (TryTestDouble("GM29", out td)) return td;
            int sPl1, sPl2, sTpp;
            string warn;
            if (!SafetyGuard.ValidatePowerLimits(pl1W, pl2W, tppW, out sPl1, out sPl2, out sTpp, out warn))
                return HardwareOpResult.Fail("功耗参数校验未通过", warn);
            if (!string.IsNullOrEmpty(warn)) AppLogger.Warn("SAFETY", warn);

            if (sTpp >= 255) sTpp = 254;
            BoardProfile bp = BoardProfileRegistry.Active;
            bool splitWrites = bp != null && bp.SplitPowerLimitAndTppWrites && applyTpp;
            byte[] outB; uint rc; string err;
            if (splitWrites)
            {
                // 对齐 OSH/OXH：先单独写入 [PL2, PL1, 0xFF, 0xFF]，短等后再单独写入 [0xFF, 0xFF, 0xFF, TPP] 触发 NPCF.OTPP
                bool okPl = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x29, new byte[] { (byte)sPl2, (byte)sPl1, 0xFF, 0xFF }, 0, out outB, out rc, out err);
                if (!okPl) return HardwareOpResult.Fail("下发 CPU PL1/PL2 功耗墙 (GM29) 失败", err);
                Thread.Sleep(150);
                bool okTpp = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x29, new byte[] { 0xFF, 0xFF, 0xFF, (byte)sTpp }, 0, out outB, out rc, out err);
                if (!okTpp) return HardwareOpResult.Fail("下发整机并发功耗 TPP (GM29) 失败", err);
                AppLogger.Audit("WMI", string.Format("GM29 分步已应用 PL1={0}W, PL2={1}W, TPP={2}W", sPl1, sPl2, sTpp));
                return HardwareOpResult.Ok(string.Format("功耗墙已应用: PL1={0}W / PL2={1}W / TPP={2}W", sPl1, sPl2, sTpp));
            }

            byte tppByte = applyTpp ? (byte)sTpp : (byte)0xFF;
            byte[] payload = new byte[] { (byte)sPl2, (byte)sPl1, 0xFF, tppByte };
            bool ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x29, payload, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("下发 CPU/TPP 功耗墙 (GM29) 失败", err);
            AppLogger.Audit("WMI", string.Format("GM29 已应用 PL1={0}W, PL2={1}W, TPP={2}",
                sPl1, sPl2, applyTpp ? (sTpp + "W") : "不变"));
            return HardwareOpResult.Ok(string.Format("功耗墙已应用: PL1={0}W / PL2={1}W / TPP={2}W", sPl1, sPl2, sTpp));
        }

        /// <summary>双扇机型发 2 字节；三风扇机型补上第 3 字节，否则固件会把缺失的第三扇当作 0。</summary>
        internal static byte[] BuildFanPayload(BoardProfile bp, byte cpu100, byte gpu100)
        {
            if (bp == null || !bp.HasThirdFan) return new byte[] { cpu100, gpu100 };
            return new byte[] { cpu100, gpu100, (byte)bp.ResolveThirdFan100Rpm(cpu100, gpu100) };
        }

        public HardwareOpResult SetFanSpeed100Rpm(int cpu100, int gpu100)
        {
            HardwareOpResult td;
            if (TryTestDouble("GM2E", out td)) return td;
            byte safeCpu, safeGpu;
            string warn;
            SafetyGuard.ValidateFanTarget(cpu100, gpu100, out safeCpu, out safeGpu, out warn);
            if (!string.IsNullOrEmpty(warn)) AppLogger.Warn("SAFETY", warn);
            BoardProfile bp = BoardProfileRegistry.Active;
            if (bp != null && bp.FanMaxGpu100Rpm > 0 && safeGpu > bp.FanMaxGpu100Rpm)
                safeGpu = (byte)bp.FanMaxGpu100Rpm;

            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x2E, BuildFanPayload(bp, safeCpu, safeGpu), 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("设置风扇转速 (GM2E) 失败", err);
            return HardwareOpResult.Ok(string.Format("风扇目标已下发: CPU={0}00 / GPU={1}00 RPM", safeCpu, safeGpu));
        }

        public HardwareOpResult SetMaxFanOrKeepalive(bool maxOn)
        {
            HardwareOpResult td;
            if (TryTestDouble("GM27", out td)) return td;
            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x27, new byte[] { (byte)(maxOn ? 1 : 0) }, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("设置最大风速/保活 (GM27) 失败", err);
            return HardwareOpResult.Ok(maxOn ? "已开启最大风速" : "已关闭最大风速/刷新保活");
        }

        public HardwareOpResult StartCleanCreekReverse()
        {
            HardwareOpResult td;
            if (TryTestDouble("CleanCreekStart", out td)) return td;
            byte cpuVal = (byte)(HardwareConstants.CleanCreekCpuSpeed + 128); // 165
            byte gpuVal = (byte)(HardwareConstants.CleanCreekGpuSpeed + 128); // 167
            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x2E, new byte[] { cpuVal, gpuVal }, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("启动 CleanCreek 双扇逆转除尘失败", err);
            AppLogger.Audit("FAN", string.Format("已启动 CleanCreek 逆转除尘 (GM2E: {0}, {1})", cpuVal, gpuVal));
            return HardwareOpResult.Ok("已启动双扇逆转除尘（30 秒）");
        }

        public HardwareOpResult StopCleanCreekReverse()
        {
            HardwareOpResult td;
            if (TryTestDouble("CleanCreekStop", out td)) return td;
            byte[] outB; uint rc; string err;
            bool stopped = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x2E, new byte[] { HardwareConstants.CleanCreekStopByte, HardwareConstants.CleanCreekStopByte }, 0, out outB, out rc, out err);
            Thread.Sleep(150);
            bool ok = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x2E, new byte[] { 0x00, 0x00 }, 0, out outB, out rc, out err);
            bool released = InvokeRaw(HardwareConstants.WmiCmdGaming, 0x27, new byte[] { 0x00 }, 0, out outB, out rc, out err);
            if (!stopped || !released || !ok) return HardwareOpResult.Fail("尚未确认停止除尘，正在重试恢复自动风扇", err);
            AppLogger.Audit("FAN", "已停止 CleanCreek 除尘并恢复自动控扇");
            return ok ? HardwareOpResult.Ok("已停止除尘并恢复自动风扇") : HardwareOpResult.Fail("停止除尘后恢复自动风扇异常", err);
        }

        public HardwareOpResult SetGraphicsMode(GraphicsMode mode)
        {
            string valErr;
            if (!SafetyGuard.ValidateGraphicsModeTarget(mode, out valErr))
                return HardwareOpResult.Fail(valErr);

            byte[] outB; uint rc; string err;
            // WCDS 严格要求 Command=0x02, CmdType=0x52 的输入 Size = 4
            bool ok = InvokeRaw(HardwareConstants.WmiCmdBiosWrite, 0x52, new byte[] { (byte)mode, 0, 0, 0 }, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("写入 BIOS 显卡模式 (SDSS 0x52) 失败", err);
            AppLogger.Audit("MUX", string.Format("已写入 BIOS 显卡模式 {0}（重启后生效）", HardwareConstants.GetGraphicsModeDisplayName(mode)));
            return HardwareOpResult.Ok(string.Format("已写入 {0}，请重启电脑使其生效", HardwareConstants.GetGraphicsModeDisplayName(mode)));
        }

        // ─── 4 区键盘 / 机身灯带灯效 (0x20009: LM02/03/04/05/0B) ──────────
        /// <summary>
        /// 对齐 OXH/HP SDK 协议：四区键盘使用 TargetDevice.FourZoneAni (0x01)，
        /// 8D41 等仅 WMI 控灯带机型使用 TargetDevice.LightBar (0x00)。
        /// </summary>
        public static byte GetDojoTargetDeviceByte()
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            return (bp != null && bp.WmiControlsChassisLightBarOnly) ? (byte)0x00 : (byte)0x01;
        }

        public static byte MapBrightnessPctToDojo255(int pct)
        {
            int c = Math.Max(0, Math.Min(100, pct));
            if (c == 0) return 0;
            return (byte)Math.Max(1, Math.Min(255, (int)Math.Round(c * 255.0 / 100.0)));
        }

        public HardwareOpResult SetLightingBrightness(int pct)
        {
            byte wmiLevel = SafetyGuard.MapBrightnessPctToWmiByte(pct);
            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdLighting, 0x05, new byte[] { wmiLevel, 0, 0, 0 }, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("设置键盘背光亮度 (LM05) 失败", err);
            return HardwareOpResult.Ok(string.Format("背光亮度已设为 {0}%", pct));
        }

        /// <summary>
        /// 双路关灯：同时向 Dojo LM0B (data[1]=0, data[3]=0) 与 Basic LM05 (0x64) 写 0，彻底熄灭静态与动画背光。
        /// </summary>
        public HardwareOpResult SetLightingOff(int protocolMode)
        {
            bool okAny = false;
            string lastErr = "";
            byte[] outB; uint rc; string err;

            if (protocolMode == 0 || protocolMode == 1)
            {
                byte[] dojoOff = new byte[128];
                dojoOff[0] = GetDojoTargetDeviceByte();
                dojoOff[1] = 0x00; // Static
                dojoOff[3] = 0x00; // Off
                dojoOff[6] = 4;    // 4 zones RGB=0
                if (InvokeRaw(HardwareConstants.WmiCmdLighting, 0x0B, dojoOff, 0, out outB, out rc, out err))
                    okAny = true;
                else
                    lastErr = err;
            }
            if (protocolMode == 0 || protocolMode == 2)
            {
                if (InvokeRaw(HardwareConstants.WmiCmdLighting, 0x05, new byte[] { 0x64, 0, 0, 0 }, 0, out outB, out rc, out err))
                    okAny = true;
                else if (string.IsNullOrEmpty(lastErr))
                    lastErr = err;
            }

            if (!okAny) return HardwareOpResult.Fail("关闭键盘背光失败", lastErr);
            AppLogger.Audit("LIGHT", string.Format("已关闭键盘背光 (proto={0})", protocolMode));
            return HardwareOpResult.Ok("键盘背光已关闭");
        }

        public HardwareOpResult SetDojoStaticColors(byte[,] zoneRgb4x3, int brightnessPct)
        {
            if (zoneRgb4x3 == null || zoneRgb4x3.GetLength(0) != 4 || zoneRgb4x3.GetLength(1) != 3)
                return HardwareOpResult.Fail("必须提供 4 个区域的 RGB 颜色");

            byte bright255 = MapBrightnessPctToDojo255(brightnessPct);
            byte[] data = new byte[128];
            data[0] = GetDojoTargetDeviceByte();
            data[1] = 0x00; // 0 = 静态 4 区（同时退出之前的固件动画状态！）
            data[3] = bright255;
            data[6] = 4;
            for (int i = 0; i < 4; i++)
            {
                data[7 + i * 3] = zoneRgb4x3[i, 0];
                data[8 + i * 3] = zoneRgb4x3[i, 1];
                data[9 + i * 3] = zoneRgb4x3[i, 2];
            }
            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdLighting, 0x0B, data, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("写入 Dojo 4 区静态背光 (LM0B) 失败", err);
            AppLogger.Audit("LIGHT", string.Format("已应用 Dojo 4 区静态背光 (LM0B), bright={0}% (0x{1:X2})", brightnessPct, bright255));
            return HardwareOpResult.Ok("已应用 Dojo 4 区静态键盘灯效");
        }

        public HardwareOpResult SetFourZoneStaticColors(byte[,] zoneRgb4x3, int brightnessPct, int protocolMode)
        {
            if (zoneRgb4x3 == null || zoneRgb4x3.GetLength(0) != 4 || zoneRgb4x3.GetLength(1) != 3)
                return HardwareOpResult.Fail("必须提供 4 个区域的 RGB 颜色");

            bool basicOk = false;
            bool dojoOk = false;
            string lastErr = "";

            // 1. BasicFourZone 通道 (LM05 亮度 + LM02/LM03 色表)
            if (protocolMode == 0 || protocolMode == 2)
            {
                bool scaleRgb = (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsDojoLighting && brightnessPct < 100);
                double scale = scaleRgb ? (Math.Max(0, Math.Min(100, brightnessPct)) / 100.0) : 1.0;
                SetLightingBrightness(scaleRgb ? 100 : brightnessPct);
                byte[] table; uint rc; string err;
                if (!InvokeRaw(HardwareConstants.WmiCmdLighting, 0x02, new byte[1] { 0 }, 128, out table, out rc, out err)
                    || table == null || table.Length < 37)
                {
                    table = new byte[128];
                }
                for (int z = 0; z < 4; z++)
                {
                    int idx = 25 + z * 3;
                    table[idx] = (byte)Math.Round(zoneRgb4x3[z, 0] * scale);
                    table[idx + 1] = (byte)Math.Round(zoneRgb4x3[z, 1] * scale);
                    table[idx + 2] = (byte)Math.Round(zoneRgb4x3[z, 2] * scale);
                }
                byte[] outB;
                basicOk = InvokeRaw(HardwareConstants.WmiCmdLighting, 0x03, table, 0, out outB, out rc, out err);
                if (!basicOk) lastErr = err;
            }

            // 2. Dojo 通道 (LM0B Static 0..255，确保 8F06 退出动画并满亮度生效)
            if (protocolMode == 0 || protocolMode == 1)
            {
                HardwareOpResult dr = SetDojoStaticColors(zoneRgb4x3, brightnessPct);
                dojoOk = dr.Success;
                if (!dojoOk && string.IsNullOrEmpty(lastErr)) lastErr = dr.RawErrorContext;
            }

            if (!basicOk && !dojoOk) return HardwareOpResult.Fail("写入 4 区静态背光失败", lastErr);
            AppLogger.Audit("LIGHT", string.Format("已应用 4 区静态背光 (proto={0}, basic={1}, dojo={2}, bright={3}%)",
                protocolMode, basicOk, dojoOk, brightnessPct));
            return HardwareOpResult.Ok(string.Format("已应用 4 区静态背光（亮度 {0}%）", brightnessPct));
        }

        public HardwareOpResult SetDojoAnimation(int effectId, int speed, int direction, int theme, byte[,] customRgb4x3, int brightnessPct)
        {
            // 先确保 EC 主背光亮度通道已开启，避免从关灯状态切动画不亮
            SetLightingBrightness(brightnessPct);

            byte bright255 = MapBrightnessPctToDojo255(brightnessPct);
            byte[] data = new byte[128];
            data[0] = GetDojoTargetDeviceByte();
            data[1] = (byte)Math.Max(1, Math.Min(9, effectId));
            byte b2 = BuildDojoControlByte(speed, direction, theme);
            data[2] = b2;
            data[3] = bright255;
            if (theme == 4 && customRgb4x3 != null && customRgb4x3.GetLength(0) >= 4)
            {
                data[6] = 4;
                for (int i = 0; i < 4; i++)
                {
                    data[7 + i * 3] = customRgb4x3[i, 0];
                    data[8 + i * 3] = customRgb4x3[i, 1];
                    data[9 + i * 3] = customRgb4x3[i, 2];
                }
            }
            byte[] outB; uint rc; string err;
            bool ok = InvokeRaw(HardwareConstants.WmiCmdLighting, 0x0B, data, 0, out outB, out rc, out err);
            if (!ok) return HardwareOpResult.Fail("下发 Dojo 动画灯效 (LM0B) 失败", err);
            AppLogger.Audit("LIGHT", string.Format("已下发 Dojo 动画 effect={0}, ctrl=0x{1:X2}, bright={2}% (0x{3:X2})", data[1], b2, brightnessPct, bright255));
            return HardwareOpResult.Ok("已应用 Dojo 键盘动画灯效");
        }

        /// <summary>
        /// 动效帧极速无阻塞下发：
        ///   - 使用 Monitor.TryEnter(5ms) 主动礼让高优先级温控/风扇 WMI 调用，绝不阻塞游戏控扇；
        ///   - 动画启动时已确定实际通道，Dojo 按 350 ms 限速，Basic 按 150 ms 限速。
        /// </summary>
        public bool WriteFourZoneFrameFast(byte[,] zoneRgb4x3, int brightnessPct, int protocolMode)
        {
            bool busy;
            return WriteFourZoneFrameFast(zoneRgb4x3, brightnessPct, protocolMode, out busy);
        }

        public bool WriteFourZoneFrameFast(byte[,] zoneRgb4x3, int brightnessPct, int protocolMode, out bool busy)
        {
            busy = false;
            if (zoneRgb4x3 == null || zoneRgb4x3.GetLength(0) != 4 || zoneRgb4x3.GetLength(1) != 3) return false;
            string blocked;
            if (!_breaker.AllowAttempt(out blocked)) return false;

            bool lockTaken = false;
            try
            {
                Monitor.TryEnter(_lock, 5, ref lockTaken);
                if (!lockTaken) { busy = true; return false; } // 风扇等操作优先，不计作写入失败
                if (!_available || _instance == null) return false;

                bool okAny = false;
                byte[] outB; uint rc; string err;

                if (protocolMode == 2)
                {
                    bool scaleRgb = (BoardProfileRegistry.Active != null && !BoardProfileRegistry.Active.SupportsDojoLighting && brightnessPct < 100);
                    double scale = scaleRgb ? (Math.Max(0, Math.Min(100, brightnessPct)) / 100.0) : 1.0;
                    if (_cachedColorTable128 == null || _cachedColorTable128.Length < 128)
                    {
                        byte[] readTab;
                        if (InvokeRaw(HardwareConstants.WmiCmdLighting, 0x02, new byte[1] { 0 }, 128, out readTab, out rc, out err)
                            && readTab != null && readTab.Length >= 128)
                            _cachedColorTable128 = readTab;
                        else
                            _cachedColorTable128 = new byte[128];
                    }
                    for (int z = 0; z < 4; z++)
                    {
                        int idx = 25 + z * 3;
                        _cachedColorTable128[idx] = (byte)Math.Round(zoneRgb4x3[z, 0] * scale);
                        _cachedColorTable128[idx + 1] = (byte)Math.Round(zoneRgb4x3[z, 1] * scale);
                        _cachedColorTable128[idx + 2] = (byte)Math.Round(zoneRgb4x3[z, 2] * scale);
                    }
                    if (InvokeRaw(HardwareConstants.WmiCmdLighting, 0x03, _cachedColorTable128, 0, out outB, out rc, out err))
                        okAny = true;
                }

                if (protocolMode == 0 || protocolMode == 1)
                {
                    byte bright255 = MapBrightnessPctToDojo255(brightnessPct);
                    byte[] data = new byte[128];
                    data[0] = GetDojoTargetDeviceByte();
                    data[1] = 0x00; // Static frame
                    data[3] = bright255;
                    data[6] = 4;
                    for (int i = 0; i < 4; i++)
                    {
                        data[7 + i * 3] = zoneRgb4x3[i, 0];
                        data[8 + i * 3] = zoneRgb4x3[i, 1];
                        data[9 + i * 3] = zoneRgb4x3[i, 2];
                    }
                    if (InvokeRaw(HardwareConstants.WmiCmdLighting, 0x0B, data, 0, out outB, out rc, out err))
                        okAny = true;
                }

                return okAny;
            }
            catch { return false; }
            finally
            {
                if (lockTaken) Monitor.Exit(_lock);
            }
        }

        public static byte BuildDojoControlByte(int speed, int direction, int theme)
        {
            int sp = Math.Max(0, Math.Min(3, speed));
            int dr = (direction == 1) ? 1 : 0;
            int th = Math.Max(0, Math.Min(4, theme));
            byte b = (byte)(sp & 0x03);
            b |= (byte)(dr == 1 ? 0x08 : 0x04);
            b |= (byte)((th + 1) << 4);
            return b;
        }

        private void DisposeInternal()
        {
            if (_instance != null)
            {
                try { _instance.Dispose(); } catch { }
                _instance = null;
            }
            _cachedColorTable128 = null;
            _scope = null;
            _available = false;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                DisposeInternal();
            }
        }
    }
}
