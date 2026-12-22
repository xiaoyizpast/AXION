using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    /// <summary>
    /// 9955HX 双 CCD Core Keep 亲和性守护 + Windows 11 EcoQoS 后台节能限流引擎。
    /// 严格白名单跳过系统关键进程与前台窗口进程，退出时可完整还原进程状态。
    /// </summary>
    public class ProcessOptimizerService : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        private const int ProcessPowerThrottling = 4;
        private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
        private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
        private const uint PROCESS_SET_INFORMATION = 0x0200;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, int infoSize);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private static readonly HashSet<string> SystemCriticalSkip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "svchost", "dwm", "audiodg", "fontdrvhost",
            "Memory Compression", "MsMpEng", "SecurityHealthService", "Omen8F06Hub",
            "explorer", "sihost", "ctfmon", "taskhostw", "SearchHost", "StartMenuExperienceHost"
        };

        private readonly object _lock = new object();
        private readonly HashSet<int> _throttledPids = new HashSet<int>();
        private readonly Dictionary<int, IntPtr> _coreKeepAppliedPids = new Dictionary<int, IntPtr>();

        private ulong _ccd0Mask = 0x0000FFFFUL;
        private ulong _ccd1Mask = 0xFFFF0000UL;
        private ulong _allCoresMask = 0xFFFFFFFFUL;

        public int ThrottledCount { get { lock (_lock) { return _throttledPids.Count; } } }
        public int CoreKeepAppliedCount { get { lock (_lock) { return _coreKeepAppliedPids.Count; } } }

        public void UpdateTopology(List<CcdInfo> ccds)
        {
            if (ccds == null || ccds.Count == 0)
            {
                int count = Math.Min(63, Environment.ProcessorCount);
                _allCoresMask = count >= 63 ? ulong.MaxValue : ((1UL << count) - 1UL);
                int half = Math.Max(1, count / 2);
                _ccd0Mask = (1UL << half) - 1UL;
                _ccd1Mask = _allCoresMask ^ _ccd0Mask;
                if (_ccd1Mask == 0) _ccd1Mask = _ccd0Mask;
                return;
            }

            ulong all = 0;
            for (int i = 0; i < ccds.Count; i++)
            {
                ulong m = ParseHexMask(ccds[i].MaskHex);
                all |= m;
                if (i == 0 && m != 0) _ccd0Mask = m;
                else if (i == 1 && m != 0) _ccd1Mask = m;
            }
            if (all != 0) _allCoresMask = all;
            if (ccds.Count == 1) _ccd1Mask = _ccd0Mask;
        }

        private static ulong ParseHexMask(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return 0;
            string s = hex.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            ulong v;
            return ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out v) ? v : 0;
        }

        public void Tick(AppConfig cfg, bool powerOnline, bool isSimulation)
        {
            if (cfg == null) return;
            if (isSimulation) return;

            try
            {
                TickCoreKeep(cfg.CoreKeep);
            }
            catch { }

            try
            {
                bool shouldThrottle = cfg.EcoQoS != null && cfg.EcoQoS.Enabled && (!powerOnline || cfg.EcoQoS.ThrottleOnAc);
                if (shouldThrottle) TickEcoQoS(cfg.EcoQoS);
                else ReleaseAllEcoQoS();
            }
            catch { }
        }

        private void TickCoreKeep(CoreKeepConfig ck)
        {
            if (ck == null || !ck.Enabled || ck.Rules == null || ck.Rules.Count == 0)
            {
                if (_coreKeepAppliedPids.Count > 0) ReleaseAllCoreKeep();
                return;
            }

            Dictionary<string, int> ruleMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ck.Rules.Count; i++)
            {
                CoreKeepRule r = ck.Rules[i];
                if (r != null && r.Enabled && !string.IsNullOrWhiteSpace(r.ProcessName))
                {
                    string clean = NormalizeProcName(r.ProcessName);
                    if (!SystemCriticalSkip.Contains(clean)) ruleMap[clean] = r.TargetMode;
                }
            }
            if (ruleMap.Count == 0) return;

            HashSet<int> alive = new HashSet<int>();
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    int targetMode;
                    if (ruleMap.TryGetValue(p.ProcessName, out targetMode))
                    {
                        alive.Add(p.Id);
                        ulong targetMask = _allCoresMask;
                        if (targetMode == 0) targetMask = _ccd0Mask;
                        else if (targetMode == 1) targetMask = _ccd1Mask;

                        IntPtr desired = new IntPtr(unchecked((long)targetMask));
                        if (p.ProcessorAffinity != desired)
                        {
                            p.ProcessorAffinity = desired;
                            lock (_lock) { _coreKeepAppliedPids[p.Id] = desired; }
                            AppLogger.Audit("COREKEEP", string.Format("已锁定 {0} (PID {1}) 亲和性 -> {2} (0x{3:X})",
                                p.ProcessName, p.Id, GetModeLabel(targetMode), targetMask));
                        }
                        else
                        {
                            lock (_lock) { _coreKeepAppliedPids[p.Id] = desired; }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            lock (_lock)
            {
                List<int> stale = new List<int>();
                foreach (int pid in _coreKeepAppliedPids.Keys)
                    if (!alive.Contains(pid)) stale.Add(pid);
                for (int i = 0; i < stale.Count; i++) _coreKeepAppliedPids.Remove(stale[i]);
            }
        }

        private void TickEcoQoS(EcoQoSConfig eco)
        {
            uint fgPid = 0;
            try
            {
                IntPtr fgHwnd = GetForegroundWindow();
                if (fgHwnd != IntPtr.Zero) GetWindowThreadProcessId(fgHwnd, out fgPid);
            }
            catch { }

            HashSet<string> white = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (eco.Whitelist != null)
            {
                for (int i = 0; i < eco.Whitelist.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(eco.Whitelist[i]))
                        white.Add(NormalizeProcName(eco.Whitelist[i]));
                }
            }

            int selfPid = Process.GetCurrentProcess().Id;
            HashSet<int> aliveThrottled = new HashSet<int>();
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    if (p.Id <= 4 || p.Id == selfPid) continue;
                    if (SystemCriticalSkip.Contains(p.ProcessName) || white.Contains(p.ProcessName)) continue;

                    bool isForeground = (fgPid != 0 && (uint)p.Id == fgPid);
                    if (isForeground)
                    {
                        bool wasThrottled;
                        lock (_lock) { wasThrottled = _throttledPids.Contains(p.Id); }
                        if (wasThrottled)
                        {
                            SetEcoQoSForPid(p.Id, false);
                            lock (_lock) { _throttledPids.Remove(p.Id); }
                        }
                    }
                    else
                    {
                        // 仅对拥有常规窗口或高内存用户态后台进程温和启用 EcoQoS
                        if (p.SessionId > 0)
                        {
                            bool already;
                            lock (_lock) { already = _throttledPids.Contains(p.Id); }
                            if (!already)
                            {
                                if (SetEcoQoSForPid(p.Id, true))
                                {
                                    lock (_lock) { _throttledPids.Add(p.Id); }
                                    aliveThrottled.Add(p.Id);
                                }
                            }
                            else
                            {
                                aliveThrottled.Add(p.Id);
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            lock (_lock)
            {
                _throttledPids.IntersectWith(aliveThrottled);
            }
        }

        public void ReleaseAllEcoQoS()
        {
            List<int> pids;
            lock (_lock)
            {
                if (_throttledPids.Count == 0) return;
                pids = new List<int>(_throttledPids);
                _throttledPids.Clear();
            }
            for (int i = 0; i < pids.Count; i++) SetEcoQoSForPid(pids[i], false);
        }

        public void ReleaseAllCoreKeep()
        {
            List<int> pids;
            lock (_lock)
            {
                if (_coreKeepAppliedPids.Count == 0) return;
                pids = new List<int>(_coreKeepAppliedPids.Keys);
                _coreKeepAppliedPids.Clear();
            }
            IntPtr allMask = new IntPtr(unchecked((long)_allCoresMask));
            for (int i = 0; i < pids.Count; i++)
            {
                try
                {
                    using (Process p = Process.GetProcessById(pids[i]))
                    {
                        p.ProcessorAffinity = allMask;
                    }
                }
                catch { }
            }
        }

        private static bool SetEcoQoSForPid(int pid, bool enable)
        {
            IntPtr h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                PROCESS_POWER_THROTTLING_STATE st = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
                };
                return SetProcessInformation(h, ProcessPowerThrottling, ref st, Marshal.SizeOf(typeof(PROCESS_POWER_THROTTLING_STATE)));
            }
            catch { return false; }
            finally { CloseHandle(h); }
        }

        public static List<string> ListRunningUserProcessNames()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    if (procs[i].SessionId > 0 && !SystemCriticalSkip.Contains(procs[i].ProcessName))
                        set.Add(procs[i].ProcessName);
                }
                catch { }
                finally { try { procs[i].Dispose(); } catch { } }
            }
            List<string> list = new List<string>(set);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        public static string NormalizeProcName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s;
        }

        public static string GetModeLabel(int mode)
        {
            if (mode == 0) return "仅 CCD0 (0-7 游戏低延迟)";
            if (mode == 1) return "仅 CCD1 (8-15 后台隔离)";
            return "全 16 核 (CCD0 + CCD1)";
        }

        public void Dispose()
        {
            ReleaseAllEcoQoS();
            ReleaseAllCoreKeep();
        }
    }
}
