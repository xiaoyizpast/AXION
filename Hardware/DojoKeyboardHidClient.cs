using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    internal interface IPerKeyKeyboardDevice : IDisposable
    {
        bool IsAvailable { get; }
        string DeviceSummary { get; }
        bool EnsureConnected();
        HardwareOpResult SetLightingOff();
        HardwareOpResult SetFourZoneStaticColors(byte[,] zoneRgb4x3, int brightnessPct);
        HardwareOpResult SetHardwareAnimation(int axionEffectId, int speed, int direction, int theme, byte[,] customRgb4x3, int brightnessPct);
    }

    /// <summary>
    /// OMEN MAX 16 (8D41 / 8D87 等) 内置 Darfon 单键 RGB 键盘 USB HID (VID_0D62, PID_54BF/30BF, MI_03) 驱动。
    /// 协议经 OmenCore DojoKeyboardMcu 与 OMEN Gaming Hub USBPcap 逐字节验证：
    ///   - 65 字节报告（ReportID=0x00 + Cmd + Index + bLengthLE[2] + Payload[60]），返回 ACK=0xEC 0xAC；
    ///   - 0x09 开关 / 0x05,0x06,0x07 176-LED 静态色图（主机端按亮度缩放，兼容固件拒绝 0x0C 的机型）；
    ///   - 0x03 硬件原生动效引擎（单帧生效，零后台轮询负担，不刷 Flash）。
    /// </summary>
    public sealed class DojoKeyboardHidClient : IPerKeyKeyboardDevice
    {
        private const ushort DarfonVid = 0x0D62;
        private static readonly ushort[] KnownPids = new ushort[] { 0x54BF, 0x30BF };
        private const string VendorInterface = "MI_03";

        public const int ReportLength = 65;
        public const byte ReportId = 0x00;
        public const int PayloadAt = 5;
        public const int PayloadCapacity = 60;
        public const int ColorMapLength = 176;
        private const int ColorPages = 3;
        private const int EffectRecordLength = 36;

        private const byte AckHigh = 0xEC;
        private const byte AckOk = 0xAC;

        private const byte CmdSetLightingEffect = 0x03;
        private const byte CmdSetKeyR = 0x05;
        private const byte CmdSetKeyG = 0x06;
        private const byte CmdSetKeyB = 0x07;
        private const byte CmdSetLightingOnOff = 0x09;

        private const int IoTimeoutMs = 1500;

        private readonly object _lock = new object();
        private IntPtr _handle = Native.InvalidHandle;
        private ushort _pid;
        private string _productName = "";
        private DateTime _lastProbeUtc = DateTime.MinValue;
        private bool _disposed;

        public bool IsAvailable
        {
            get { lock (_lock) { return _handle != Native.InvalidHandle && !_disposed; } }
        }

        public string DeviceSummary
        {
            get
            {
                lock (_lock)
                {
                    if (_handle == Native.InvalidHandle) return "未检测到 Darfon 单键键盘 (0D62:54BF/30BF MI_03)";
                    string name = string.IsNullOrWhiteSpace(_productName) ? "Darfon Per-Key MCU" : _productName;
                    return string.Format("{0} (0D62:{1:X4} MI_03)", name, _pid);
                }
            }
        }

        public bool EnsureConnected()
        {
            lock (_lock)
            {
                if (_disposed) return false;
                if (_handle != Native.InvalidHandle) return true;
                if ((DateTime.UtcNow - _lastProbeUtc).TotalSeconds < 2.0) return false;
                _lastProbeUtc = DateTime.UtcNow;

                List<string> paths = EnumerateHidPaths();
                for (int i = 0; i < paths.Count; i++)
                {
                    string path = paths[i];
                    if (!LooksLikeDarfonVendorInterface(path)) continue;
                    ushort pid; string prod;
                    IntPtr h = TryOpenHandle(path, out pid, out prod);
                    if (h != Native.InvalidHandle)
                    {
                        _handle = h;
                        _pid = pid;
                        _productName = prod;
                        AppLogger.Info("LIGHT_HID", string.Format("已连接单键 RGB 键盘 MCU: {0} (0D62:{1:X4} MI_03)", prod, pid));
                        return true;
                    }
                }
                return false;
            }
        }

        public HardwareOpResult SetLightingOff()
        {
            lock (_lock)
            {
                if (!EnsureConnectedInternal())
                    return HardwareOpResult.Fail("未检测到单键 RGB 键盘 (0D62:54BF MI_03)");
                if (!SendWithReconnect(CmdSetLightingOnOff, 0, 1, new byte[] { 0x00 }))
                    return HardwareOpResult.Fail("关闭单键 RGB 键盘背光失败（请检查 OMEN Light Studio 是否占用）");
                AppLogger.Audit("LIGHT_HID", "已关闭单键 RGB 键盘背光 (0x09=0)");
                return HardwareOpResult.Ok("单键 RGB 键盘已关闭");
            }
        }

        public HardwareOpResult SetFourZoneStaticColors(byte[,] zoneRgb4x3, int brightnessPct)
        {
            if (zoneRgb4x3 == null || zoneRgb4x3.GetLength(0) != 4 || zoneRgb4x3.GetLength(1) != 3)
                return HardwareOpResult.Fail("必须提供 4 组 RGB 颜色");

            lock (_lock)
            {
                if (!EnsureConnectedInternal())
                    return HardwareOpResult.Fail("未检测到单键 RGB 键盘 (0D62:54BF MI_03)");

                int bright = Math.Max(0, Math.Min(100, brightnessPct));
                if (bright == 0) return SetLightingOff();

                byte[] rMap, gMap, bMap;
                BuildColorMapFromFourZones(zoneRgb4x3, bright, out rMap, out gMap, out bMap);

                // Cmd 0x09 [1] 切入静态色图显示模式（并点亮背光）
                if (!SendWithReconnect(CmdSetLightingOnOff, 0, 1, new byte[] { 0x01 }))
                    return HardwareOpResult.Fail("切换单键键盘静态模式失败");

                bool ok = SendColorPages(CmdSetKeyR, rMap)
                    && SendColorPages(CmdSetKeyG, gMap)
                    && SendColorPages(CmdSetKeyB, bMap);
                if (!ok)
                    return HardwareOpResult.Fail("写入单键键盘 RGB 色图失败（请检查 OMEN Light Studio 是否占用）");

                AppLogger.Audit("LIGHT_HID", string.Format("已更新单键 RGB 键盘静态色图 (0D62:{0:X4}, 亮度={1}%)", _pid, bright));
                return HardwareOpResult.Ok(string.Format("单键键盘已更新（亮度 {0}%）", bright));
            }
        }

        public HardwareOpResult SetHardwareAnimation(int axionEffectId, int speed, int direction, int theme, byte[,] customRgb4x3, int brightnessPct)
        {
            lock (_lock)
            {
                if (!EnsureConnectedInternal())
                    return HardwareOpResult.Fail("未检测到单键 RGB 键盘 (0D62:54BF MI_03)");

                int bright = Math.Max(0, Math.Min(100, brightnessPct));
                if (bright == 0) return SetLightingOff();

                byte[] payload = BuildEffectPayload(axionEffectId, speed, direction, theme, customRgb4x3, bright);
                // 先确保背光处于开启态，再下发 36 字节硬件动画记录
                SendWithReconnect(CmdSetLightingOnOff, 0, 1, new byte[] { 0x01 });
                if (!SendWithReconnect(CmdSetLightingEffect, 0x00, EffectRecordLength, payload))
                    return HardwareOpResult.Fail("下发单键键盘硬件动效失败（请检查 OMEN Light Studio 是否占用）");

                AppLogger.Audit("LIGHT_HID", string.Format("已启用单键键盘硬件动效 (0D62:{0:X4}, mcuFx={1}, showMode={2}, bright={3}%)",
                    _pid, payload[0], payload[1], bright));
                return HardwareOpResult.Ok("单键键盘已启用硬件动效");
            }
        }

        public static byte[] BuildWireReport(byte command, byte index, int bLength, byte[] payload)
        {
            byte[] report = new byte[ReportLength];
            report[0] = ReportId;
            report[1] = command;
            report[2] = index;
            report[3] = (byte)(bLength & 0xFF);
            report[4] = (byte)((bLength >> 8) & 0xFF);
            if (payload != null && payload.Length > 0)
            {
                int copyLen = Math.Min(PayloadCapacity, payload.Length);
                Array.Copy(payload, 0, report, PayloadAt, copyLen);
            }
            return report;
        }

        public static byte MapAxionEffectToMcuEffect(int axionEffectId)
        {
            switch (axionEffectId)
            {
                case 1: return 4;  // ColorCycle
                case 2: return 7;  // Starlight
                case 3: return 2;  // Breathing
                case 4: return 10; // Wave
                case 5: return 12; // Raindrop
                case 6: return 13; // Pulse -> OmenX（AudioPulse 需音频流喂帧否则全黑）
                case 7: return 15; // Confetti
                case 8: return 16; // Sun
                case 9: return 17; // Swipe
                default: return 10; // Wave
            }
        }

        public static byte[] BuildEffectPayload(int axionEffectId, int speed, int direction, int theme, byte[,] customRgb4x3, int brightnessPct)
        {
            byte[] payload = new byte[EffectRecordLength];
            byte fx = MapAxionEffectToMcuEffect(axionEffectId);
            // Swipe(17) 无预设色板，若选中预设主题则自动切换为多色自定义并填充对应主题色
            bool forceCustom = (fx == 17) || (theme == 4);
            byte showMode;
            if (forceCustom)
            {
                showMode = 1; // MultipleCustomColors
            }
            else
            {
                switch (theme)
                {
                    case 1: showMode = 2; break; // Volcano
                    case 2: showMode = 3; break; // Jungle
                    case 3: showMode = 4; break; // Ocean
                    default: showMode = 5; break; // Rainbow / Galaxy
                }
            }

            byte mcuSpeed = (byte)(speed <= 0 ? 0 : (speed >= 2 ? 2 : 1));
            byte mcuDir = (byte)(direction == 1 ? 2 : 3); // 2=RightToLeft, 3=LeftToRight
            byte mcuBright = (byte)Math.Max(1, Math.Min(100, brightnessPct));

            payload[0] = fx;
            payload[1] = showMode;
            payload[2] = forceCustom ? (byte)3 : (byte)4; // 0-based count: 4 colors => 3; preset sentinel => 4
            payload[3] = mcuSpeed;
            payload[4] = mcuBright;
            payload[5] = mcuDir;
            payload[6] = 1;        // RippleSize
            payload[7] = mcuSpeed; // RaindropFrequency (matches OGH)
            payload[8] = 0;
            payload[9] = 0;

            if (forceCustom)
            {
                byte[,] cols = (customRgb4x3 != null && customRgb4x3.GetLength(0) >= 4 && customRgb4x3.GetLength(1) >= 3)
                    ? customRgb4x3
                    : new byte[,] { { 244, 63, 94 }, { 251, 113, 133 }, { 56, 189, 248 }, { 129, 140, 248 } };
                for (int i = 0; i < 4; i++)
                {
                    int at = 24 + i * 3;
                    payload[at] = cols[i, 0];
                    payload[at + 1] = cols[i, 1];
                    payload[at + 2] = cols[i, 2];
                }
            }
            return payload;
        }

        public static void BuildColorMapFromFourZones(byte[,] zoneRgb4x3, int brightnessPct, out byte[] rMap, out byte[] gMap, out byte[] bMap)
        {
            rMap = new byte[ColorMapLength];
            gMap = new byte[ColorMapLength];
            bMap = new byte[ColorMapLength];
            double scale = Math.Max(0, Math.Min(100, brightnessPct)) / 100.0;

            bool uniform = true;
            for (int z = 1; z < 4; z++)
            {
                if (zoneRgb4x3[z, 0] != zoneRgb4x3[0, 0]
                    || zoneRgb4x3[z, 1] != zoneRgb4x3[0, 1]
                    || zoneRgb4x3[z, 2] != zoneRgb4x3[0, 2])
                {
                    uniform = false;
                    break;
                }
            }

            if (uniform)
            {
                byte sr = (byte)Math.Round(zoneRgb4x3[0, 0] * scale);
                byte sg = (byte)Math.Round(zoneRgb4x3[0, 1] * scale);
                byte sb = (byte)Math.Round(zoneRgb4x3[0, 2] * scale);
                for (int i = 0; i < ColorMapLength; i++)
                {
                    rMap[i] = sr; gMap[i] = sg; bMap[i] = sb;
                }
                return;
            }

            // Darfon 176-LED 矩阵为 8 行 x 22 列：按列自左向右均匀映射到 4 区
            for (int i = 0; i < ColorMapLength; i++)
            {
                int col = i % 22;
                int z = (col * 4) / 22;
                if (z > 3) z = 3;
                rMap[i] = (byte)Math.Round(zoneRgb4x3[z, 0] * scale);
                gMap[i] = (byte)Math.Round(zoneRgb4x3[z, 1] * scale);
                bMap[i] = (byte)Math.Round(zoneRgb4x3[z, 2] * scale);
            }
        }

        public static bool LooksLikeDarfonVendorInterface(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path.IndexOf("VID_" + DarfonVid.ToString("X4"), StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (path.IndexOf(VendorInterface, StringComparison.OrdinalIgnoreCase) < 0) return false;
            for (int i = 0; i < KnownPids.Length; i++)
            {
                if (path.IndexOf("PID_" + KnownPids[i].ToString("X4"), StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private bool EnsureConnectedInternal()
        {
            if (_handle != Native.InvalidHandle) return true;
            _lastProbeUtc = DateTime.MinValue;
            return EnsureConnected();
        }

        private bool SendColorPages(byte command, byte[] channel)
        {
            for (byte page = 0; page < ColorPages; page++)
            {
                int from = page * PayloadCapacity;
                int fill = Math.Min(PayloadCapacity, ColorMapLength - from);
                byte[] payload = new byte[PayloadCapacity];
                Array.Copy(channel, from, payload, 0, fill);
                // 固件协议要求 9 页的 bLength 均为 0
                if (!SendRaw(command, page, 0, payload)) return false;
            }
            return true;
        }

        private bool SendWithReconnect(byte command, byte index, int bLength, byte[] payload)
        {
            if (SendRaw(command, index, bLength, payload)) return true;
            CloseHandleInternal();
            if (!EnsureConnectedInternal()) return false;
            return SendRaw(command, index, bLength, payload);
        }

        private bool SendRaw(byte command, byte index, int bLength, byte[] payload)
        {
            if (_handle == Native.InvalidHandle || _disposed) return false;
            byte[] report = BuildWireReport(command, index, bLength, payload);
            if (Transfer(report, true) <= 0) return false;
            byte[] reply = new byte[ReportLength];
            if (Transfer(reply, false) < PayloadAt + 2) return false;
            return reply[PayloadAt] == AckHigh && reply[PayloadAt + 1] == AckOk;
        }

        private int Transfer(byte[] buffer, bool write)
        {
            return OverlappedTransfer(_handle, buffer, write, IoTimeoutMs);
        }

        /// <summary>
        /// 重叠 I/O 期间内核会持续访问缓冲区与 OVERLAPPED：缓冲区必须固定，OVERLAPPED 放在非托管内存，
        /// 且只有确认 I/O 已结束（完成或取消完毕）才能释放。
        /// </summary>
        internal static int OverlappedTransfer(IntPtr handle, byte[] buffer, bool write, int timeoutMs)
        {
            ManualResetEvent completed = new ManualResetEvent(false);
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            IntPtr ov = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
            bool kernelDone = true;
            try
            {
                Marshal.StructureToPtr(new NativeOverlapped { EventHandle = completed.SafeWaitHandle.DangerousGetHandle() }, ov, false);
                bool started = write
                    ? Native.WriteFile(handle, pin.AddrOfPinnedObject(), (uint)buffer.Length, IntPtr.Zero, ov)
                    : Native.ReadFile(handle, pin.AddrOfPinnedObject(), (uint)buffer.Length, IntPtr.Zero, ov);
                if (!started && Marshal.GetLastWin32Error() != Native.ErrorIoPending) return 0;

                if (!started && !completed.WaitOne(timeoutMs))
                {
                    Native.CancelIoEx(handle, ov);
                    kernelDone = completed.WaitOne(CancelWaitMs);
                    if (!kernelDone) return 0;
                }
                uint transferred;
                return Native.GetOverlappedResult(handle, ov, out transferred, false) ? (int)transferred : 0;
            }
            finally
            {
                // 驱动未在限期内结束取消时宁可泄漏这几十字节，也不能释放内核仍在使用的内存
                if (kernelDone)
                {
                    pin.Free();
                    Marshal.FreeHGlobal(ov);
                    completed.Dispose();
                }
                else
                {
                    lock (_abandonedIo) _abandonedIo.Add(completed);
                }
            }
        }

        private const int CancelWaitMs = 1000;
        private static readonly List<ManualResetEvent> _abandonedIo = new List<ManualResetEvent>();

        private static List<string> EnumerateHidPaths()
        {
            List<string> paths = new List<string>();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'HID%'"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject o in col)
                    {
                        using (o)
                        {
                            object v = o["PNPDeviceID"];
                            if (v == null) continue;
                            string id = v.ToString();
                            if (string.IsNullOrEmpty(id)) continue;
                            paths.Add(@"\\?\" + id.Replace('\\', '#') + "#{4d1e55b2-f16f-11cf-88cb-001111000030}");
                        }
                    }
                }
            }
            catch { }
            return paths;
        }

        private static IntPtr TryOpenHandle(string path, out ushort pid, out string product)
        {
            pid = 0;
            product = "";
            IntPtr h = Native.CreateFileW(path, Native.GenericRead | Native.GenericWrite,
                Native.ShareReadWrite, IntPtr.Zero, Native.OpenExisting, Native.FileFlagOverlapped, IntPtr.Zero);
            if (h == Native.InvalidHandle) return Native.InvalidHandle;
            try
            {
                Native.HiddAttributes attrs = new Native.HiddAttributes { Size = Marshal.SizeOf(typeof(Native.HiddAttributes)) };
                if (!Native.HidD_GetAttributes(h, ref attrs))
                {
                    Native.CloseHandle(h);
                    return Native.InvalidHandle;
                }
                IntPtr preparsed;
                if (!Native.HidD_GetPreparsedData(h, out preparsed))
                {
                    Native.CloseHandle(h);
                    return Native.InvalidHandle;
                }
                ushort outLen;
                try
                {
                    Native.HidpCaps caps = new Native.HidpCaps();
                    Native.HidP_GetCaps(preparsed, ref caps);
                    outLen = caps.OutputReportByteLength;
                }
                finally { Native.HidD_FreePreparsedData(preparsed); }

                if (outLen != ReportLength)
                {
                    Native.CloseHandle(h);
                    return Native.InvalidHandle;
                }

                byte[] nameBuf = new byte[256];
                if (Native.HidD_GetProductString(h, nameBuf, nameBuf.Length))
                    product = Encoding.Unicode.GetString(nameBuf).Split('\0')[0];
                pid = attrs.ProductID;
                return h;
            }
            catch
            {
                Native.CloseHandle(h);
                return Native.InvalidHandle;
            }
        }

        private void CloseHandleInternal()
        {
            if (_handle != Native.InvalidHandle)
            {
                try { Native.CloseHandle(_handle); } catch { }
                _handle = Native.InvalidHandle;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                CloseHandleInternal();
            }
        }

        private static class Native
        {
            internal const uint GenericRead = 0x80000000;
            internal const uint GenericWrite = 0x40000000;
            internal const uint ShareReadWrite = 0x03;
            internal const uint OpenExisting = 3;
            internal const uint FileFlagOverlapped = 0x40000000;
            internal const int ErrorIoPending = 997;
            internal static readonly IntPtr InvalidHandle = new IntPtr(-1);

            [StructLayout(LayoutKind.Sequential)]
            internal struct HiddAttributes { public int Size; public ushort VendorID, ProductID, VersionNumber; }

            [StructLayout(LayoutKind.Sequential)]
            internal struct HidpCaps
            {
                public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
                public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps,
                              NumberInputDataIndices, NumberOutputButtonCaps, NumberOutputValueCaps,
                              NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps,
                              NumberFeatureDataIndices;
            }

            [DllImport("hid.dll")] internal static extern bool HidD_GetAttributes(IntPtr h, ref HiddAttributes a);
            [DllImport("hid.dll")] internal static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);
            [DllImport("hid.dll")] internal static extern bool HidD_FreePreparsedData(IntPtr p);
            [DllImport("hid.dll")] internal static extern int HidP_GetCaps(IntPtr p, ref HidpCaps c);
            [DllImport("hid.dll")] internal static extern bool HidD_GetProductString(IntPtr h, byte[] b, int len);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr sa,
                                                      uint disposition, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool WriteFile(IntPtr h, IntPtr b, uint len, IntPtr written, IntPtr o);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool ReadFile(IntPtr h, IntPtr b, uint len, IntPtr read, IntPtr o);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool GetOverlappedResult(IntPtr h, IntPtr o, out uint transferred, bool wait);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CancelIoEx(IntPtr h, IntPtr o);
            [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr h);
        }
    }
}
