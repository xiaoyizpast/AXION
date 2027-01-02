using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using AXION.Services;

namespace AXION.Hardware
{
    internal enum CpuLimitState { Idle, Verified, NoDriver, Unreadable, Locked, Rejected, FirmwareLower }

    /// <summary>封装功耗墙寄存器的读写口；自检用假实现替换，不接触真实硬件。</summary>
    internal interface IPackageLimitPort
    {
        bool Ready { get; }
        bool TryRead(out ulong unitMsr, out ulong limitMsr);
        bool TryWrite(ulong limitMsr);
    }

    /// <summary>
    /// 核对 Intel CPU 自身执行的功耗墙 (MSR_PKG_POWER_LIMIT 0x610)。
    /// HP 的 GM29 只把数值转交给 BIOS/EC，无论是否采纳都返回成功，GM2A 也只读回 EC 记录的数值，
    /// 因此两者都不能证明 CPU 真的受限。本类在 GM29 之外读取 CPU 寄存器，高于目标时压低并读回确认。
    /// 安全边界：只会压低；恢复时最多回到固件自己设过的最高值，绝不超过。固件主动压得更低时不干预。
    /// </summary>
    internal sealed class IntelPowerLimitGuard
    {
        private const int FieldMask = 0x1FFFF;   // [14:0] 功率，[15] 使能，[16] 允许低于基准频率
        private const int PowerMask = 0x7FFF;
        private const int EnableBit = 0x8000;
        private const int ClampBit = 0x10000;
        private const int RejectRetryTicks = 30;
        private const int Pl2OverTicks = 15;     // PL2 只允许毫秒级超出
        private const int Pl1OverTicks = 150;    // PL1 按时间窗平均，需留足窗口

        private readonly IPackageLimitPort _port;
        private readonly string _stateDir;
        private readonly Func<string> _bootId;
        private readonly object _lock = new object();

        private bool _loaded;
        private int _ceil1, _ceil2;   // 固件自己设过的最高值
        private int _held1, _held2;   // 我们写入且仍由我们持有的值，0 = 未持有
        private int _want1, _want2;
        private int _retryIn, _over1, _over2;
        private bool _warned;
        private long _reasserts;

        internal CpuLimitState State { get; private set; }
        internal int CpuPl1W { get; private set; }   // CPU 当前执行的限制，0 = 未知或未限制
        internal int CpuPl2W { get; private set; }

        internal IntelPowerLimitGuard(IPackageLimitPort port, string stateDir, Func<string> bootId)
        {
            _port = port; _stateDir = stateDir; _bootId = bootId;
        }

        private string StatePath { get { return string.IsNullOrEmpty(_stateDir) ? null : Path.Combine(_stateDir, "cpu-limit-state.txt"); } }

        private static int Effective(int field) { return (field & EnableBit) != 0 ? (field & PowerMask) : PowerMask; }

        /// <summary>计算单个限制字段的下一个值；wantRaw = 0 表示放开。</summary>
        internal static int NextField(int cur, int ceiling, int held, int wantRaw, bool clamp)
        {
            bool mine = held != 0 && cur == held;
            if (wantRaw <= 0) return mine ? ceiling : cur;
            int limited = wantRaw | EnableBit | (clamp ? ClampBit : (cur & ClampBit));
            if (Effective(cur) > wantRaw) return limited;
            if (Effective(cur) < wantRaw && mine) return Effective(ceiling) <= wantRaw ? ceiling : limited;
            return cur;
        }

        /// <summary>
        /// 每秒调用一次，设置变更后也立即调用。目标为 0 表示该项不限制。
        /// 返回非空文字时应提示用户（同一目标只提示一次）。
        /// </summary>
        internal string Reconcile(int pl1W, int pl2W, double packageWatts)
        {
            lock (_lock)
            {
                if (pl1W != _want1 || pl2W != _want2)
                {
                    _want1 = pl1W; _want2 = pl2W;
                    _retryIn = 0; _over1 = _over2 = 0; _warned = false; _reasserts = 0;
                }
                Sync();
                return CheckOverrun(packageWatts);
            }
        }

        /// <summary>退出时放开由本程序压低的限制。</summary>
        internal void Release()
        {
            lock (_lock)
            {
                _want1 = _want2 = 0; _retryIn = 0;
                if (_loaded) Sync();
            }
        }

        private void Sync()
        {
            bool wanted = _want1 > 0 || _want2 > 0;
            CpuPl1W = CpuPl2W = 0;
            if (!_port.Ready) { State = wanted ? CpuLimitState.NoDriver : CpuLimitState.Idle; return; }
            ulong unit, reg;
            // IntelMSR 模块对部分寄存器会“成功”返回 0，全零不能当作有效读数
            if (!_port.TryRead(out unit, out reg) || unit == 0 || reg == 0 || (unit & 0xF) > 7)
            {
                State = wanted ? CpuLimitState.Unreadable : CpuLimitState.Idle; return;
            }
            int shift = (int)(unit & 0xF);
            int cur1 = (int)(reg & FieldMask), cur2 = (int)((reg >> 32) & FieldMask);
            if (!_loaded) { LoadState(); _loaded = true; }
            if (cur1 != _held1 && Effective(cur1) > Effective(_ceil1)) _ceil1 = cur1;
            if (cur2 != _held2 && Effective(cur2) > Effective(_ceil2)) _ceil2 = cur2;
            if (_ceil1 == 0) _ceil1 = cur1;
            if (_ceil2 == 0) _ceil2 = cur2;
            if (cur1 != _held1) _held1 = 0;   // 已被固件改写，不再视为由我们持有
            if (cur2 != _held2) _held2 = 0;
            Publish(cur1, cur2, shift);

            if ((reg >> 63) != 0)
            {
                State = !wanted ? CpuLimitState.Idle : Satisfied(cur1, cur2, shift) ? CpuLimitState.Verified : CpuLimitState.Locked;
                return;
            }

            int next1 = NextField(cur1, _ceil1, _held1, _want1 << shift, true);
            int next2 = NextField(cur2, _ceil2, _held2, _want2 << shift, false);
            if (next1 != cur1 || next2 != cur2)
            {
                if (_retryIn > 0) { _retryIn--; return; }
                int held1 = HeldAfter(next1, cur1, _ceil1, _held1), held2 = HeldAfter(next2, cur2, _ceil2, _held2);
                bool reassert = State == CpuLimitState.Verified;
                ulong target = (reg & ~(((ulong)FieldMask << 32) | (ulong)FieldMask)) | ((ulong)(uint)next2 << 32) | (uint)next1;
                SaveState(held1, held2);   // 先落盘再写：进程被强行结束后，下次启动仍知道该恢复到多少
                ulong after = 0;
                bool ok = _port.TryWrite(target) && _port.TryRead(out unit, out after)
                    && (int)(after & FieldMask) == next1 && (int)((after >> 32) & FieldMask) == next2;
                if (!ok)
                {
                    if (after != 0)
                    {
                        int got1 = (int)(after & FieldMask), got2 = (int)((after >> 32) & FieldMask);
                        if (got1 == next1) _held1 = held1;   // 可能只接受了其中一项
                        if (got2 == next2) _held2 = held2;
                        Publish(got1, got2, shift);
                    }
                    SaveState(_held1, _held2);
                    if (State != CpuLimitState.Rejected)
                        AppLogger.Warn("CPU_LIMIT", string.Format("CPU 未接受功耗墙写入：目标 0x{0:X16}，读回 0x{1:X16}", target, after));
                    State = CpuLimitState.Rejected;
                    _retryIn = RejectRetryTicks;
                    return;
                }
                _held1 = held1; _held2 = held2;
                if (_held1 == 0 && _held2 == 0) DeleteState();
                Publish(next1, next2, shift);
                if (reassert) _reasserts++;
                if (!reassert || _reasserts == 1 || _reasserts % 100 == 0)
                    AppLogger.Audit("CPU_LIMIT", string.Format("CPU 功耗墙{0} PL1 {1}→{2}W，PL2 {3}→{4}W，已读回确认{5}",
                        wanted ? "已核对" : "已放开", Watts(cur1, shift), Watts(next1, shift), Watts(cur2, shift), Watts(next2, shift),
                        reassert ? string.Format("（被固件改高后第 {0} 次压回）", _reasserts) : ""));
                cur1 = next1; cur2 = next2;
            }
            State = !wanted ? CpuLimitState.Idle
                : (_want1 > 0 && Effective(cur1) < (_want1 << shift)) || (_want2 > 0 && Effective(cur2) < (_want2 << shift))
                    ? CpuLimitState.FirmwareLower : CpuLimitState.Verified;
        }

        private bool Satisfied(int cur1, int cur2, int shift)
        {
            return (_want1 <= 0 || Effective(cur1) <= (_want1 << shift)) && (_want2 <= 0 || Effective(cur2) <= (_want2 << shift));
        }

        private static int HeldAfter(int next, int cur, int ceiling, int held)
        {
            return next == cur ? held : next == ceiling ? 0 : next;
        }

        private static string Watts(int field, int shift)
        {
            return (field & EnableBit) != 0 ? ((field & PowerMask) >> shift).ToString(CultureInfo.InvariantCulture) : "不限";
        }

        private void Publish(int f1, int f2, int shift)
        {
            CpuPl1W = (f1 & EnableBit) != 0 ? (f1 & PowerMask) >> shift : 0;
            CpuPl2W = (f2 & EnableBit) != 0 ? (f2 & PowerMask) >> shift : 0;
        }

        private string CheckOverrun(double watts)
        {
            if (watts <= 0) return null;
            _over2 = _want2 > 0 && watts > _want2 * 1.15 + 5 ? _over2 + 1 : 0;
            _over1 = _want1 > 0 && watts > _want1 * 1.15 + 5 ? _over1 + 1 : 0;
            if (_warned || (_over2 < Pl2OverTicks && _over1 < Pl1OverTicks)) return null;
            _warned = true;
            string msg = string.Format("CPU 实测约 {0:F0}W，高于设定的 PL1 {1} / PL2 {2}。{3}", watts, Target(_want1), Target(_want2), Describe());
            AppLogger.Warn("CPU_LIMIT", msg);
            return msg;
        }

        private static string Target(int w) { return w > 0 ? w + "W" : "不限"; }

        /// <summary>给用户看的当前状态；没有限制目标时返回空串。</summary>
        internal string Describe()
        {
            switch (State)
            {
                case CpuLimitState.Verified: return string.Format("CPU 已确认执行 {0}/{1}W", Target(CpuPl1W).TrimEnd('W'), Target(CpuPl2W).TrimEnd('W'));
                case CpuLimitState.FirmwareLower: return string.Format("固件当前限制更低：{0}/{1}W", Target(CpuPl1W).TrimEnd('W'), Target(CpuPl2W).TrimEnd('W'));
                case CpuLimitState.NoDriver: return "未安装或未连接 PawnIO，只能请求固件限制，无法确认 CPU 是否执行";
                case CpuLimitState.Unreadable: return "读不到 CPU 功耗墙，无法确认是否生效";
                case CpuLimitState.Locked: return string.Format("CPU 功耗墙已被 BIOS 锁定在 {0}/{1}W", Target(CpuPl1W).TrimEnd('W'), Target(CpuPl2W).TrimEnd('W'));
                case CpuLimitState.Rejected: return "CPU 未接受功耗墙写入，限制未生效";
                default: return "";
            }
        }

        // ─── 异常退出后的恢复依据：同一次开机内有效，重启后寄存器已复位，旧记录直接丢弃 ───
        private void LoadState()
        {
            string path = StatePath;
            if (path == null) return;
            try
            {
                if (!File.Exists(path)) return;
                string[] p = File.ReadAllText(path).Split('|');
                int c1, c2, h1, h2;
                if (p.Length == 5 && SameBoot(p[0], _bootId()) && int.TryParse(p[1], out c1) && int.TryParse(p[2], out c2)
                    && int.TryParse(p[3], out h1) && int.TryParse(p[4], out h2)
                    && ValidField(c1) && ValidField(c2) && ValidField(h1) && ValidField(h2))
                {
                    _ceil1 = c1; _ceil2 = c2; _held1 = h1; _held2 = h2;
                    return;
                }
                File.Delete(path);
            }
            catch (Exception ex) { AppLogger.Warn("CPU_LIMIT", "读取上次功耗墙记录失败", ex.Message); }
        }

        private static bool ValidField(int v) { return v >= 0 && v <= FieldMask; }

        internal static bool SameBoot(string a, string b)
        {
            long x, y;
            return long.TryParse(a, out x) && long.TryParse(b, out y) && x > 0 && Math.Abs(x - y) <= 120;
        }

        private void SaveState(int held1, int held2)
        {
            string path = StatePath;
            if (path == null) return;
            try
            {
                Directory.CreateDirectory(_stateDir);
                File.WriteAllText(path, string.Join("|", new[] { _bootId(), _ceil1.ToString(), _ceil2.ToString(), held1.ToString(), held2.ToString() }));
            }
            catch (Exception ex) { AppLogger.Warn("CPU_LIMIT", "保存功耗墙记录失败", ex.Message); }
        }

        private void DeleteState()
        {
            try { if (StatePath != null) File.Delete(StatePath); } catch { }
        }

        private static string _cachedBoot;
        /// <summary>开机时刻（UTC 秒）。</summary>
        internal static string ReadBootId()
        {
            if (_cachedBoot != null) return _cachedBoot;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem"))
                using (ManagementObjectCollection col = s.Get())
                    foreach (ManagementObject mo in col)
                        using (mo)
                        {
                            DateTime t = ManagementDateTimeConverter.ToDateTime(Convert.ToString(mo["LastBootUpTime"])).ToUniversalTime();
                            _cachedBoot = (t.Ticks / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture);
                            return _cachedBoot;
                        }
            }
            catch { }
            return "";
        }
    }
}
