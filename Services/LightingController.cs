using System;
using System.Globalization;
using System.Diagnostics;
using System.Threading;
using AXION.Hardware;
using AXION.Models;

namespace AXION.Services
{
    /// <summary>
    /// 8F06 4 区键盘灯效与实时软件渲染动效引擎：
    ///   - 8F06 固件不内置 4 区独立动画状态机（与官方 OMEN Light Studio 一致，动画需逐帧写入 4 区静态色）；
    ///   - 内置 9 种丝滑动态灯效（色彩循环/星光/呼吸/彩虹波浪/雨滴/脉冲/缤纷彩纸/烈日辉光/横向扫光），
    ///     支持 5 大主题色板、4 档速度、双向流动与左右分区反转；
    ///   - 自动模式优先使用限速的 Dojo，Basic 为兼容通道。硬件忙时跳帧。
    /// </summary>
    public class LightingController : IDisposable
    {
        public static readonly string[] DojoEffectNames = new string[]
        {
            "无动画 (静态 4 区)",
            "1 · 色彩循环 (ColorCycle)",
            "2 · 星光闪烁 (Starlight)",
            "3 · 呼吸律动 (Breathing)",
            "4 · 彩虹波浪 (Wave)",
            "5 · 雨滴流光 (Raindrop)",
            "6 · 双色脉冲 (Pulse)",
            "7 · 缤纷彩纸 (Confetti)",
            "8 · 烈日辉光 (Sun)",
            "9 · 横向扫光 (Swipe)"
        };

        public static readonly string[] DojoThemeNames = new string[]
        {
            "星系彩虹 (Galaxy)",
            "火山烈焰 (Volcano)",
            "丛林极光 (Jungle)",
            "海洋深蓝 (Ocean)",
            "自定义 4 区色 (Custom)"
        };

        private readonly ILightingDevice _wmi;
        private readonly IPerKeyKeyboardDevice _perKey;
        private readonly string _logTag;
        private readonly object _animLock = new object();
        private object _animationToken;
        private IDisposable _animTimer;
        internal delegate IDisposable ScheduleFrame(TimerCallback tick, object token, int intervalMs);
        private readonly ScheduleFrame _schedule;
        private int _frameInFlight;
        private readonly Stopwatch _elapsed = new Stopwatch();
        private volatile bool _animRunning;
        private int _failures;
        private int _busyFrames;
        private volatile string _status = "";
        private volatile bool _writeFault;
        private string _route;
        public string Status { get { return _status; } }
        public bool WriteFault { get { return _writeFault; } }
        private bool _animSimulated;
        private int _animEffectId;
        private int _animSpeed;
        private int _animDirection;
        private int _animTheme;
        private int _animBrightness;
        private int _animProtocol;
        private bool _animReverseZones;
        private byte[,] _animBaseRgb = new byte[4, 3];
        private int _lastTempBand = -1;
        private bool _disposed;

        public event Action<string[]> FrameRendered;
        public bool IsAnimationRunning { get { return _animRunning; } }

        public string PerKeyDeviceSummary { get { return _perKey != null ? _perKey.DeviceSummary : ""; } }

        public LightingController(HpBiosWmiClient wmi)
            : this(wmi, new DojoKeyboardHidClient(), (tick, token, interval) => new Timer(tick, token, interval, interval)) { }

        internal LightingController(ILightingDevice device, ScheduleFrame schedule)
            : this(device, null, schedule) { }

        internal LightingController(ILightingDevice device, IPerKeyKeyboardDevice perKey, ScheduleFrame schedule)
        {
            _wmi = device;
            _perKey = perKey;
            _logTag = device is HpBiosWmiClient ? "LIGHT" : "TEST_LIGHT";
            _schedule = schedule;
        }

        public HardwareOpResult Apply(LightingConfig cfg, bool simulated, bool wdlEnabled)
        {
            lock (_animLock)
            {
                if (_disposed || cfg == null) return HardwareOpResult.Fail("灯光控制不可用");
                StopAnimation();
                _lastTempBand = -1;
                _writeFault = false;
                int bright = cfg.Enabled ? Math.Max(0, Math.Min(100, cfg.BrightnessPct)) : 0;

                BoardProfile bp = BoardProfileRegistry.Active;
                bool singleColorOnly = bp != null && bp.IsSingleColorBacklightOnly;
                if (singleColorOnly)
                {
                    _status = bright == 0 ? (cfg.Enabled ? "亮度为 0%，调高后恢复" : "白光背光已关闭")
                        : string.Format("单色白光背光 · 亮度 {0}%", bright);
                    HardwareOpResult scRes;
                    if (simulated) scRes = HardwareOpResult.Ok("[模拟] " + _status, true);
                    else if (bright == 0) scRes = _wmi.SetLightingOff(0);
                    else scRes = _wmi.SetLightingBrightness(bright);
                    if (!scRes.Success)
                    {
                        _writeFault = true;
                        _status = scRes.UserMessage;
                        AppLogger.Warn(_logTag, _status, scRes.RawErrorContext);
                    }
                    return scRes;
                }

                bool dualPerKeyMode = bp != null && bp.HasPerKeyRgb && _perKey != null;
                if (dualPerKeyMode)
                    return ApplyDualPerKeyAndLightBar(cfg, bright, simulated, wdlEnabled);

                int effectiveProto = ResolveEffectiveProtocolMode(cfg.ProtocolMode);
                HardwareOpResult result;
                if (bright > 0 && cfg.UseDojoAnimation)
                {
                    result = StartAnimation(cfg, bright, simulated);
                }
                else
                {
                    _status = bright == 0 ? (cfg.Enabled ? "亮度为 0%，调高后恢复" : "背光已关闭")
                        : (cfg.TempSyncMode ? "随温度变色" : "四区静态颜色");
                    if (simulated) result = HardwareOpResult.Ok("[模拟] " + _status, true);
                    else if (bright == 0) result = _wmi.SetLightingOff(effectiveProto);
                    else result = _wmi.SetFourZoneStaticColors(ParseFourZones(cfg.ZoneHexColors, cfg.ReverseZoneOrder),
                        bright, effectiveProto);
                }

                if (!result.Success)
                {
                    _writeFault = true;
                    _status = result.UserMessage;
                    AppLogger.Warn(_logTag, _status, result.RawErrorContext);
                }
                else if (!simulated && wdlEnabled)
                    result.UserMessage += "（Windows 动态光效可能接管键盘）";
                return result;
            }
        }

        private HardwareOpResult ApplyDualPerKeyAndLightBar(LightingConfig cfg, int bright, bool simulated, bool wdlEnabled)
        {
            bool kbWant = bright > 0 && cfg.EnablePerKeyKeyboard;
            bool barWant = bright > 0 && cfg.EnableChassisLightBar;

            if (simulated)
            {
                if (bright > 0 && cfg.UseDojoAnimation && (kbWant || barWant))
                {
                    HardwareOpResult simAnim = StartAnimation(cfg, bright, true);
                    _status = string.Format("模拟预览 · 键盘{0} / D面灯带{1}", kbWant ? "开" : "关", barWant ? "开" : "关");
                    return simAnim;
                }
                _status = bright == 0 ? (cfg.Enabled ? "亮度为 0%" : "键盘与灯带已关闭")
                    : string.Format("模拟 · 单键键盘{0} / D面灯带{1}", kbWant ? "开" : "关", barWant ? "开" : "关");
                return HardwareOpResult.Ok("[模拟] " + _status, true);
            }

            // 1. 单键 RGB 键盘通道 (Darfon 0D62:54BF MI_03 USB HID)
            HardwareOpResult kbRes = null;
            if (kbWant)
            {
                if (cfg.UseDojoAnimation)
                {
                    byte[,] baseRgb = ParseFourZones(cfg.ZoneHexColors, cfg.ReverseZoneOrder);
                    kbRes = _perKey.SetHardwareAnimation(cfg.DojoEffectId, cfg.DojoSpeed, cfg.DojoDirection, cfg.DojoTheme, baseRgb, bright);
                }
                else
                {
                    byte[,] zones = ParseFourZones(cfg.ZoneHexColors, cfg.ReverseZoneOrder);
                    kbRes = _perKey.SetFourZoneStaticColors(zones, bright);
                }
            }
            else if (_perKey.EnsureConnected())
            {
                kbRes = _perKey.SetLightingOff();
            }

            // 2. 机身 D 面灯带通道 (BIOS WMI 0x00020009 TargetDevice.LightBar=0x00)
            HardwareOpResult barRes;
            if (barWant)
            {
                if (cfg.UseDojoAnimation)
                    barRes = StartAnimation(cfg, bright, false);
                else
                    barRes = _wmi.SetFourZoneStaticColors(ParseFourZones(cfg.ZoneHexColors, cfg.ReverseZoneOrder), bright, cfg.ProtocolMode);
            }
            else
            {
                barRes = _wmi.SetLightingOff(cfg.ProtocolMode);
            }

            // 即使 D 面灯带关闭但单键键盘开启动效，也保持界面 4 区预览同步流动（纯预览不刷 WMI）
            if (!barWant && kbWant && cfg.UseDojoAnimation && kbRes != null && kbRes.Success)
            {
                StartAnimation(cfg, bright, true);
            }

            bool kbOk = kbRes != null && kbRes.Success;
            bool barOk = barRes != null && barRes.Success;
            if (!kbOk && kbWant && !barOk && barWant)
            {
                _writeFault = true;
                _status = "键盘与灯带均写入失败：" + (kbRes != null ? kbRes.UserMessage : barRes.UserMessage);
                AppLogger.Warn(_logTag, _status, barRes.RawErrorContext);
                return HardwareOpResult.Fail(_status);
            }

            string kbTag = kbWant ? (kbOk ? "单键键盘已同步" : "单键键盘未就绪（检查 Light Studio 占用）") : "单键键盘已关";
            string barTag = barWant ? (barOk ? "D面灯带已同步" : "D面灯带受限") : "D面灯带已关";
            _status = kbTag + " · " + barTag;
            if (kbWant && !kbOk)
            {
                AppLogger.Warn(_logTag, kbRes != null ? kbRes.UserMessage : "单键键盘 HID 写入失败");
            }
            string msg = _status + (wdlEnabled ? "（Windows 动态光效可能接管键盘）" : "");
            return HardwareOpResult.Ok(msg);
        }

        public void StopAnimation()
        {
            lock (_animLock)
            {
                _animRunning = false;
                _animationToken = null;
                _elapsed.Stop();
                if (_animTimer != null) { _animTimer.Dispose(); _animTimer = null; }
            }
        }

        private static int ResolveEffectiveProtocolMode(int requestedMode)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            if (bp != null && !bp.SupportsDojoLighting)
                return 2;
            return requestedMode;
        }

        private HardwareOpResult StartAnimation(LightingConfig cfg, int brightness, bool simulated)
        {
            _animSimulated = simulated;
            _animEffectId = Math.Max(1, Math.Min(9, cfg.DojoEffectId));
            _animSpeed = Math.Max(0, Math.Min(3, cfg.DojoSpeed));
            _animDirection = cfg.DojoDirection == 1 ? 1 : 0;
            _animTheme = Math.Max(0, Math.Min(4, cfg.DojoTheme));
            _animBrightness = brightness;
            _animReverseZones = cfg.ReverseZoneOrder;
            _animBaseRgb = ParseFourZones(cfg.ZoneHexColors, false);
            bool dojoSupported = BoardProfileRegistry.Active == null || BoardProfileRegistry.Active.SupportsDojoLighting;
            _animProtocol = (!dojoSupported || cfg.ProtocolMode == 2) ? 2 : 1;
            _failures = _busyFrames = 0;

            // Start with the effect's actual colors. The saved static zones can all be black.
            byte[,] first = RenderAnimationFrame(_animEffectId, _animTheme, _animSpeed, _animDirection, _animBaseRgb, 0);
            if (!simulated)
            {
                byte[,] physical = _animReverseZones ? ReverseFrame(first) : first;
                HardwareOpResult initial;
                if (_animProtocol == 1)
                {
                    // On 8F06 a successful LM03 acknowledgement does not imply a visible change.
                    // Keep the same Dojo path for the first and subsequent frames.
                    _wmi.SetLightingBrightness(brightness);
                    initial = _wmi.SetDojoStaticColors(physical, brightness);
                    if (!initial.Success && cfg.ProtocolMode == 0)
                    {
                        AppLogger.Warn(_logTag, "Dojo 首帧失败，尝试 Basic", initial.RawErrorContext);
                        _animProtocol = 2;
                        initial = _wmi.SetFourZoneStaticColors(physical, brightness, 2);
                    }
                }
                else initial = _wmi.SetFourZoneStaticColors(physical, brightness, 2);
                if (!initial.Success)
                    return HardwareOpResult.Fail("动画首帧写入失败，请检查通道后重发灯效", initial.RawErrorContext);
            }

            _route = simulated ? "模拟预览" : (_animProtocol == 1 ? "Dojo · LM0B" :
                (cfg.ProtocolMode == 0 ? "Basic · LM03 兼容模式" : "Basic · LM03"));
            _status = simulated ? "模拟预览 · 不控制实体键盘" : _route + " · 正在发送";
            int interval = simulated ? 100 : (_animProtocol == 1 ? 350 : 150);
            _elapsed.Restart();
            _animationToken = new object();
            _animRunning = true;
            _animTimer = _schedule(OnAnimTick, _animationToken, interval);
            AppLogger.Audit(_logTag, string.Format("动态灯效首帧 {0}，效果 {1}，协议选项 {2}，间隔 {3} ms",
                _route, _animEffectId, cfg.ProtocolMode, interval));
            PublishFrame(first);
            return HardwareOpResult.Ok(_route + " · " + GetEffectShortName(_animEffectId), simulated);
        }

        private void PublishFrame(byte[,] logical)
        {
            var handler = FrameRendered;
            if (handler == null) return;
            var zones = new string[4];
            for (int i = 0; i < 4; i++)
                zones[i] = string.Format("#{0:X2}{1:X2}{2:X2}", logical[i, 0], logical[i, 1], logical[i, 2]);
            try { handler(zones); } catch (Exception ex) { AppLogger.Warn(_logTag, "预览更新失败", ex.Message); }
        }

        private void OnAnimTick(object token)
        {
            if (Interlocked.CompareExchange(ref _frameInFlight, 1, 0) != 0) return;
            try
            {
                lock (_animLock)
                {
                    if (!_animRunning || _disposed || !ReferenceEquals(token, _animationToken)) return;
                    try
                    {
                        byte[,] logical = RenderAnimationFrame(_animEffectId, _animTheme, _animSpeed,
                            _animDirection, _animBaseRgb, _elapsed.Elapsed.TotalSeconds);
                        if (!_animSimulated)
                        {
                            bool busy;
                            byte[,] physical = _animReverseZones ? ReverseFrame(logical) : logical;
                            if (!_wmi.WriteFourZoneFrameFast(physical, _animBrightness, _animProtocol, out busy))
                            {
                                if (busy)
                                {
                                    if (++_busyFrames >= 6) _status = _route + " · 等待硬件空闲";
                                    return;
                                }
                                RecordFailure("WMI 写入失败");
                                return;
                            }
                            if (_failures > 0 || _busyFrames > 0) _status = _route + " · 正在发送";
                            _failures = _busyFrames = 0;
                        }
                        // Only advance the live preview after a successful hardware request.
                        PublishFrame(logical);
                    }
                    catch (Exception ex) { RecordFailure(ex.Message); }
                }
            }
            finally { Interlocked.Exchange(ref _frameInFlight, 0); }
        }

        private void RecordFailure(string error)
        {
            _busyFrames = 0;
            _status = _route + " · 写入失败，正在重试";
            if (++_failures < 3) return;
            StopAnimation();
            _writeFault = true;
            _status = _route + " · 动效已暂停，请点重发灯效";
            AppLogger.Warn(_logTag, _status, error);
        }

        /// <summary>
        /// 纯函数 4 区帧渲染器（便于单元测试与实时驱动），输出 [4,3] RGB。
        /// </summary>
        public static byte[,] RenderAnimationFrame(int effectId, int theme, int speed, int direction, byte[,] customBase4x3, double tSec)
        {
            double speedMul = (speed == 0) ? 0.45 : (speed == 1 ? 0.78 : (speed == 2 ? 1.15 : 1.75));
            double t = tSec * speedMul;
            byte[,] pal = GetThemePalette(theme, customBase4x3);
            byte[,] outRgb = new byte[4, 3];

            switch (effectId)
            {
                case 1: // 色彩循环 (ColorCycle)：4 区同步全谱 / 主题平滑循环
                    if (theme == 0)
                    {
                        double hue = (t * 58.0) % 360.0;
                        byte r, g, b;
                        HsvToRgb(hue, 1.0, 1.0, out r, out g, out b);
                        FillAll(outRgb, r, g, b);
                    }
                    else
                    {
                        byte r, g, b;
                        SamplePaletteSmooth(pal, t * 0.45, out r, out g, out b);
                        FillAll(outRgb, r, g, b);
                    }
                    break;

                case 2: // 星光闪烁 (Starlight)：暗星底色 + 各区错峰流星闪烁
                    double[] w = new double[] { 1.9, 2.5, 1.5, 3.1 };
                    double[] ph = new double[] { 0.0, 1.8, 3.6, 5.2 };
                    for (int i = 0; i < 4; i++)
                    {
                        double k = Math.Max(0.0, Math.Sin(w[i] * t + ph[i]));
                        double spark = 0.20 + 0.80 * Math.Pow(k, 8.0);
                        outRgb[i, 0] = ClampByte(pal[i, 0] * spark + 45.0 * Math.Pow(k, 14.0));
                        outRgb[i, 1] = ClampByte(pal[i, 1] * spark + 45.0 * Math.Pow(k, 14.0));
                        outRgb[i, 2] = ClampByte(pal[i, 2] * spark + 45.0 * Math.Pow(k, 14.0));
                    }
                    break;

                case 3: // 呼吸律动 (Breathing)：柔和正弦呼吸 + 慢速轮换主题色
                    double breath = 0.14 + 0.86 * (0.5 + 0.5 * Math.Sin(t * 2.1));
                    for (int i = 0; i < 4; i++)
                    {
                        byte r, g, b;
                        SamplePaletteSmooth(pal, i * 0.25 + t * 0.12, out r, out g, out b);
                        outRgb[i, 0] = ClampByte(r * breath);
                        outRgb[i, 1] = ClampByte(g * breath);
                        outRgb[i, 2] = ClampByte(b * breath);
                    }
                    break;

                case 4: // 彩虹波浪 (Wave)：4 区相位错开平滑流动，支持左→右 / 右→左
                    for (int i = 0; i < 4; i++)
                    {
                        int pos = (direction == 1) ? (3 - i) : i;
                        if (theme == 0)
                        {
                            double hue = (t * 72.0 - pos * 55.0) % 360.0;
                            if (hue < 0) hue += 360.0;
                            HsvToRgb(hue, 1.0, 1.0, out outRgb[i, 0], out outRgb[i, 1], out outRgb[i, 2]);
                        }
                        else
                        {
                            double u = t * 0.55 - pos * 0.22;
                            SamplePaletteSmooth(pal, u, out outRgb[i, 0], out outRgb[i, 1], out outRgb[i, 2]);
                        }
                    }
                    break;

                case 5: // 雨滴流光 (Raindrop)：错峰雨滴连续下落渐隐，任意时刻均有灵动光滴
                    double[] per = new double[] { 1.6, 2.1, 1.8, 2.3 };
                    double[] off = new double[] { 0.0, 0.55, 1.1, 1.65 };
                    for (int i = 0; i < 4; i++)
                    {
                        double x = (t + off[i]) % per[i];
                        double drop = (x < 0.72) ? Math.Sin(Math.PI * x / 0.72) : 0.0;
                        double k = 0.16 + 0.84 * drop;
                        outRgb[i, 0] = ClampByte(pal[i, 0] * k);
                        outRgb[i, 1] = ClampByte(pal[i, 1] * k);
                        outRgb[i, 2] = ClampByte(pal[i, 2] * k);
                    }
                    break;

                case 6: // 双色脉冲 (Pulse)：从中心向两侧扩散的律动波纹
                    for (int i = 0; i < 4; i++)
                    {
                        double dist = Math.Abs(i - 1.5) / 1.5;
                        double wave = 0.22 + 0.78 * (0.5 + 0.5 * Math.Sin(t * 3.6 - dist * 2.4));
                        outRgb[i, 0] = ClampByte(pal[i, 0] * wave);
                        outRgb[i, 1] = ClampByte(pal[i, 1] * wave);
                        outRgb[i, 2] = ClampByte(pal[i, 2] * wave);
                    }
                    break;

                case 7: // 缤纷彩纸 (Confetti)：四区跳动鲜艳糖果色（相邻拍必变色）
                    byte[,] candy = new byte[,] {
                        { 255, 40, 90 }, { 40, 235, 130 }, { 50, 170, 255 },
                        { 255, 200, 30 }, { 190, 80, 255 }, { 0, 235, 240 }, { 255, 110, 30 }
                    };
                    int slot = (int)(t * 3.5);
                    for (int i = 0; i < 4; i++)
                    {
                        int pick = Math.Abs(i * 3 + slot * 2 + (slot / 2) * i) % 7;
                        outRgb[i, 0] = candy[pick, 0];
                        outRgb[i, 1] = candy[pick, 1];
                        outRgb[i, 2] = candy[pick, 2];
                    }
                    break;

                case 8: // 烈日辉光 (Sun)：赤红 ↔ 暖橙 ↔ 亮金日轮热流
                    for (int i = 0; i < 4; i++)
                    {
                        double s = 0.5 + 0.5 * Math.Sin(t * 1.9 + i * 0.65);
                        outRgb[i, 0] = ClampByte(215 + 40 * s);
                        outRgb[i, 1] = ClampByte(45 + 175 * s);
                        outRgb[i, 2] = ClampByte(10 + 55 * s);
                    }
                    break;

                default: // 9 · 横向扫光 (Swipe)：光柱在 4 区之间单向/往复扫动
                    double head = (t * 2.2) % 4.0;
                    if (direction == 1) head = 3.0 - head;
                    for (int i = 0; i < 4; i++)
                    {
                        double d = Math.Abs(i - head);
                        if (d > 2.0) d = 4.0 - d;
                        double glow = Math.Max(0.14, 1.0 - d * 0.72);
                        outRgb[i, 0] = ClampByte(pal[i, 0] * glow);
                        outRgb[i, 1] = ClampByte(pal[i, 1] * glow);
                        outRgb[i, 2] = ClampByte(pal[i, 2] * glow);
                    }
                    break;
            }
            return outRgb;
        }

        private static byte[,] GetThemePalette(int theme, byte[,] customBase)
        {
            if (theme == 1) // Volcano
                return new byte[,] { { 255, 28, 35 }, { 255, 95, 20 }, { 255, 175, 25 }, { 220, 30, 80 } };
            if (theme == 2) // Jungle
                return new byte[,] { { 20, 235, 120 }, { 90, 255, 70 }, { 0, 210, 175 }, { 160, 240, 40 } };
            if (theme == 3) // Ocean
                return new byte[,] { { 20, 120, 255 }, { 0, 210, 255 }, { 80, 90, 255 }, { 0, 240, 200 } };
            if (theme == 4 && customBase != null && customBase.GetLength(0) >= 4)
                return customBase;
            // 0 = Galaxy
            return new byte[,] { { 244, 63, 140 }, { 168, 85, 247 }, { 56, 189, 248 }, { 99, 102, 241 } };
        }

        private static void SamplePaletteSmooth(byte[,] pal, double pos, out byte r, out byte g, out byte b)
        {
            double u = pos % 4.0;
            if (u < 0) u += 4.0;
            int i0 = ((int)Math.Floor(u)) % 4;
            int i1 = (i0 + 1) % 4;
            double f = u - Math.Floor(u);
            r = ClampByte(pal[i0, 0] + (pal[i1, 0] - pal[i0, 0]) * f);
            g = ClampByte(pal[i0, 1] + (pal[i1, 1] - pal[i0, 1]) * f);
            b = ClampByte(pal[i0, 2] + (pal[i1, 2] - pal[i0, 2]) * f);
        }

        private static void HsvToRgb(double h, double s, double v, out byte r, out byte g, out byte b)
        {
            double c = v * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = v - c;
            double rp = 0, gp = 0, bp = 0;
            if (h < 60) { rp = c; gp = x; }
            else if (h < 120) { rp = x; gp = c; }
            else if (h < 180) { gp = c; bp = x; }
            else if (h < 240) { gp = x; bp = c; }
            else if (h < 300) { rp = x; bp = c; }
            else { rp = c; bp = x; }
            r = ClampByte((rp + m) * 255.0);
            g = ClampByte((gp + m) * 255.0);
            b = ClampByte((bp + m) * 255.0);
        }

        private static void FillAll(byte[,] dst, byte r, byte g, byte b)
        {
            for (int i = 0; i < 4; i++) { dst[i, 0] = r; dst[i, 1] = g; dst[i, 2] = b; }
        }

        private static byte[,] ReverseFrame(byte[,] src)
        {
            byte[,] rev = new byte[4, 3];
            for (int i = 0; i < 4; i++)
            {
                rev[i, 0] = src[3 - i, 0];
                rev[i, 1] = src[3 - i, 1];
                rev[i, 2] = src[3 - i, 2];
            }
            return rev;
        }

        private static byte ClampByte(double v)
        {
            if (v <= 0) return 0;
            if (v >= 255) return 255;
            return (byte)Math.Round(v);
        }

        private static string GetEffectShortName(int id)
        {
            if (id >= 1 && id < DojoEffectNames.Length) return DojoEffectNames[id];
            return "动态灯效";
        }

        /// <summary>
        /// 温度联动变色：按当前最高温度平滑映射 冰蓝(<50) -> 翠绿(<68) -> 暖黄(<80) -> 炽橙(<88) -> 告警红(>=88)，仅跨温区时写入避免频繁刷 EC。
        /// </summary>
        public void ApplyTemperatureReactive(LightingConfig cfg, int maxTempC, bool simulated)
        {
            if (cfg == null || !cfg.Enabled || !cfg.TempSyncMode || cfg.UseDojoAnimation || cfg.BrightnessPct <= 0) return;
            int band;
            byte r, g, b;
            if (maxTempC < 50) { band = 0; r = 0x38; g = 0xBD; b = 0xF8; }
            else if (maxTempC < 68) { band = 1; r = 0x22; g = 0xE5; b = 0x7A; }
            else if (maxTempC < 80) { band = 2; r = 0xFB; g = 0xBF; b = 0x24; }
            else if (maxTempC < 88) { band = 3; r = 0xFB; g = 0x6B; b = 0x24; }
            else { band = 4; r = 0xFF; g = 0x1E; b = 0x28; }

            if (band == _lastTempBand) return;
            _lastTempBand = band;

            string hex = string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
            Action<string[]> cb = FrameRendered;
            if (cb != null) { try { cb(new string[] { hex, hex, hex, hex }); } catch { } }

            if (!simulated)
            {
                byte[,] rgb = new byte[4, 3];
                FillAll(rgb, r, g, b);
                BoardProfile bp = BoardProfileRegistry.Active;
                bool dual = bp != null && bp.HasPerKeyRgb && _perKey != null;
                if (!dual || cfg.EnableChassisLightBar)
                    _wmi.SetFourZoneStaticColors(rgb, cfg.BrightnessPct, cfg.ProtocolMode);
                if (dual && cfg.EnablePerKeyKeyboard)
                    _perKey.SetFourZoneStaticColors(rgb, cfg.BrightnessPct);
            }
        }

        public static byte[,] ParseFourZones(string[] hexes)
        {
            return ParseFourZones(hexes, false);
        }

        public static byte[,] ParseFourZones(string[] hexes, bool reverseOrder)
        {
            byte[,] rgb = new byte[4, 3];
            for (int i = 0; i < 4; i++)
            {
                int src = reverseOrder ? (3 - i) : i;
                byte r = 244, g = 63, b = 94;
                if (hexes != null && src < hexes.Length)
                    TryParseHexColor(hexes[src], out r, out g, out b);
                rgb[i, 0] = r;
                rgb[i, 1] = g;
                rgb[i, 2] = b;
            }
            return rgb;
        }

        public static bool TryParseHexColor(string hex, out byte r, out byte g, out byte b)
        {
            r = 255; g = 255; b = 255;
            if (string.IsNullOrEmpty(hex)) return false;
            string s = hex.Trim().TrimStart('#');
            if (s.Length == 8) s = s.Substring(2);
            if (s.Length != 6) return false;
            return byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                && byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                && byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }

        public void Dispose()
        {
            lock (_animLock)
            {
                _disposed = true;
                StopAnimation();
                if (_perKey != null) { try { _perKey.Dispose(); } catch { } }
            }
        }
    }
}
