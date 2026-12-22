using System;
using System.Globalization;
using System.Threading;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    /// <summary>
    /// 8F06 4 区键盘灯效与实时软件渲染动效引擎：
    ///   - 8F06 固件不内置 4 区独立动画状态机（与官方 OMEN Light Studio 一致，动画需逐帧写入 4 区静态色）；
    ///   - 内置 9 种丝滑动态灯效（色彩循环/星光/呼吸/彩虹波浪/雨滴/脉冲/缤纷彩纸/烈日辉光/横向扫光），
    ///     支持 5 大主题色板、4 档速度、双向流动与左右分区反转；
    ///   - ~6.7 FPS (150ms) 无阻塞 LM03 单飞跳帧调度 + WMI 锁主动礼让，绝不阻塞 EC 邮箱、绝不抢占游戏控扇。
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

        private readonly HpBiosWmiClient _wmi;
        private readonly object _animLock = new object();
        private Timer _animTimer;
        private int _frameInFlight;
        private DateTime _animStartUtc;
        private bool _animRunning;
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

        public LightingController(HpBiosWmiClient wmi)
        {
            _wmi = wmi;
        }

        public HardwareOpResult Apply(LightingConfig cfg, bool simulated, bool wdlEnabled)
        {
            if (cfg == null) return HardwareOpResult.Fail("灯光配置为空");
            int bright = cfg.Enabled ? Math.Max(0, Math.Min(100, cfg.BrightnessPct)) : 0;
            byte[,] rgb = ParseFourZones(cfg.ZoneHexColors, cfg.ReverseZoneOrder);
            _lastTempBand = -1;

            // 先停止旧动画再决定是关灯、静态还是启动新动画
            StopAnimation();

            if (simulated)
            {
                if (cfg.Enabled && bright > 0 && cfg.UseDojoAnimation)
                {
                    StartAnimationInternal(cfg, true);
                    AppLogger.Audit("LIGHT", string.Format("[模拟模式] 已启动实时动效: Effect={0}, Theme={1}, Speed={2}, Bright={3}%",
                        cfg.DojoEffectId, cfg.DojoTheme, cfg.DojoSpeed, bright));
                    return HardwareOpResult.Ok(string.Format("[模拟] 已启动实时动效「{0}」（亮度 {1}%）",
                        GetEffectShortName(cfg.DojoEffectId), bright), true);
                }
                AppLogger.Audit("LIGHT", string.Format("[模拟模式] 键盘灯光已更新: On={0}, Bright={1}%", cfg.Enabled, bright));
                return HardwareOpResult.Ok(string.Format("[模拟] 已应用{0}（亮度 {1}%）",
                    bright == 0 ? "关闭背光" : " 4 区静态背光", bright), true);
            }

            HardwareOpResult res;
            if (!cfg.Enabled || bright == 0)
            {
                res = _wmi.SetLightingOff(cfg.ProtocolMode);
            }
            else if (cfg.UseDojoAnimation)
            {
                // 启动时单次设好亮度并调用一次 LM0B Static 清空固件残留动效，随后逐帧纯走非阻塞 LM03，避免高频阻塞 EC 邮箱
                _wmi.SetLightingBrightness(bright);
                if (cfg.ProtocolMode == 0 || cfg.ProtocolMode == 1)
                    _wmi.SetDojoStaticColors(rgb, bright);
                StartAnimationInternal(cfg, false);
                AppLogger.Audit("LIGHT", string.Format("已启动低负载 4 区实时动效引擎: Effect={0} ({1}), Theme={2}, Speed={3}, Dir={4}, Bright={5}%, Proto={6}",
                    cfg.DojoEffectId, GetEffectShortName(cfg.DojoEffectId), cfg.DojoTheme, cfg.DojoSpeed, cfg.DojoDirection, bright, cfg.ProtocolMode));
                res = HardwareOpResult.Ok(string.Format("已启动实时动效「{0}」（亮度 {1}%）", GetEffectShortName(cfg.DojoEffectId), bright));
            }
            else
            {
                res = _wmi.SetFourZoneStaticColors(rgb, bright, cfg.ProtocolMode);
            }

            if (res.Success && wdlEnabled)
            {
                res.UserMessage += "（提示：Windows 动态光效 WDL 已开启，可能会接管键盘灯光）";
            }
            return res;
        }

        public void StopAnimation()
        {
            lock (_animLock)
            {
                _animRunning = false;
                if (_animTimer != null)
                {
                    try { _animTimer.Dispose(); } catch { }
                    _animTimer = null;
                }
            }
        }

        private void StartAnimationInternal(LightingConfig cfg, bool simulated)
        {
            lock (_animLock)
            {
                if (_disposed) return;
                _animSimulated = simulated;
                _animEffectId = Math.Max(1, Math.Min(9, cfg.DojoEffectId));
                _animSpeed = Math.Max(0, Math.Min(3, cfg.DojoSpeed));
                _animDirection = (cfg.DojoDirection == 1) ? 1 : 0;
                _animTheme = Math.Max(0, Math.Min(4, cfg.DojoTheme));
                _animBrightness = Math.Max(5, Math.Min(100, cfg.BrightnessPct));
                _animProtocol = Math.Max(0, Math.Min(2, cfg.ProtocolMode));
                _animReverseZones = cfg.ReverseZoneOrder;
                _animBaseRgb = ParseFourZones(cfg.ZoneHexColors, false);
                _animStartUtc = DateTime.UtcNow;
                _animRunning = true;
                // 非阻塞 LM03 使用 150ms (~6.7 FPS) 兼顾丝滑与极低 EC 占空比；若强制仅 Dojo LM0B 则限速至 350ms 防 EC 超时
                int intervalMs = (_animProtocol == 1) ? 350 : 150;
                _animTimer = new Timer(OnAnimTick, null, 0, intervalMs);
            }
        }

        private void OnAnimTick(object state)
        {
            if (!_animRunning || _disposed) return;
            if (Interlocked.CompareExchange(ref _frameInFlight, 1, 0) != 0) return; // 上一帧未完直接跳帧不排队
            try
            {
                double elapsed = (DateTime.UtcNow - _animStartUtc).TotalSeconds;
                byte[,] logicalFrame = RenderAnimationFrame(_animEffectId, _animTheme, _animSpeed, _animDirection, _animBaseRgb, elapsed);

                // 通知 UI 同步预览（始终保持视觉区 1..4 顺序）
                Action<string[]> cb = FrameRendered;
                if (cb != null)
                {
                    string[] hex4 = new string[4];
                    for (int i = 0; i < 4; i++)
                        hex4[i] = string.Format("#{0:X2}{1:X2}{2:X2}", logicalFrame[i, 0], logicalFrame[i, 1], logicalFrame[i, 2]);
                    try { cb(hex4); } catch { }
                }

                // 下发硬件（按是否反转物理分区顺序）
                if (!_animSimulated)
                {
                    byte[,] hwFrame = _animReverseZones ? ReverseFrame(logicalFrame) : logicalFrame;
                    _wmi.WriteFourZoneFrameFast(hwFrame, _animBrightness, _animProtocol);
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _frameInFlight, 0);
            }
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
            if (cfg == null || !cfg.Enabled || !cfg.TempSyncMode) return;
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
                _wmi.SetFourZoneStaticColors(rgb, Math.Max(20, cfg.BrightnessPct), cfg.ProtocolMode);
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
            _disposed = true;
            StopAnimation();
        }
    }
}
