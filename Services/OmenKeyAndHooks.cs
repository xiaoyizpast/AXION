using System;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AXION.Services
{
    /// <summary>
    /// 8F06 外设与系统事件监听器：
    ///   1. 进程内监听 WMI hpqBEvnt (eventId=29, eventData=8613 OMEN 专属键)，不污染系统永久 WMI 订阅；
    ///   2. WH_KEYBOARD_LL 低级键盘钩子实现真 Win 键锁（修复 8F06 0x2000B 仅读适配器 ID 的缺陷）；
    ///   3. 监听电源插拔与睡眠唤醒事件 (SystemEvents.PowerModeChanged)。
    /// </summary>
    public class OmenKeyAndHooks : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private ManagementEventWatcher _omenKeyWatcher;
        private IntPtr _kbHook = IntPtr.Zero;
        private LowLevelKeyboardProc _kbProc;
        private bool _winLocked;
        private bool _powerHooked;
        private DateTime _lastOmenKeyUtc = DateTime.MinValue;

        public event Action OmenKeyPressed;
        public event Action PowerLineChanged;
        public event Action SystemResumed;
        public event Action SystemSuspending;

        public bool IsWinLocked { get { return _winLocked; } }
        public bool IsOmenKeyListening { get { return _omenKeyWatcher != null; } }

        public void StartSystemMonitors(bool enableOmenKeyWmi)
        {
            if (!_powerHooked)
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _powerHooked = true;
            }

            if (enableOmenKeyWmi)
            {
                StartOmenKeyWatcher();
            }
        }

        private void StartOmenKeyWatcher()
        {
            if (_omenKeyWatcher != null) return;
            try
            {
                ManagementScope scope = new ManagementScope(@"root\wmi");
                scope.Connect();
                WqlEventQuery query = new WqlEventQuery("SELECT * FROM hpqBEvnt WHERE eventId = 29 AND eventData = 8613");
                _omenKeyWatcher = new ManagementEventWatcher(scope, query);
                _omenKeyWatcher.EventArrived += OnOmenKeyArrived;
                _omenKeyWatcher.Start();
                AppLogger.Info("HOOK", "OMEN 专属键进程内监听已启动 (hpqBEvnt eventId=29, eventData=8613)");
            }
            catch (Exception ex)
            {
                _omenKeyWatcher = null;
                AppLogger.Warn("HOOK", "OMEN 键监听未启动（非管理员或非 HP 环境属正常现象）", ex.Message);
            }
        }

        private void OnOmenKeyArrived(object sender, EventArrivedEventArgs e)
        {
            // 防抖 400ms
            DateTime now = DateTime.UtcNow;
            if ((now - _lastOmenKeyUtc).TotalMilliseconds < 400) return;
            _lastOmenKeyUtc = now;
            AppLogger.Info("HOOK", "捕获到 OMEN 硬件键触发事件");
            Action h = OmenKeyPressed;
            if (h != null) { try { h(); } catch { } }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.StatusChange)
            {
                Action h = PowerLineChanged;
                if (h != null) { try { h(); } catch { } }
            }
            else if (e.Mode == PowerModes.Suspend)
            {
                var handler=SystemSuspending;
                if (handler!=null) handler();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                AppLogger.Info("POWER", "检测到系统从睡眠唤醒，准备同步硬件通道");
                Action h = SystemResumed;
                if (h != null) { try { h(); } catch { } }
            }
        }

        public bool SetWinKeyLock(bool enable)
        {
            if (enable == _winLocked) return true;
            if (enable)
            {
                try
                {
                    _kbProc = KeyboardHookCallback;
                    using (Process cur = Process.GetCurrentProcess())
                    using (ProcessModule mod = cur.MainModule)
                    {
                        _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, GetModuleHandle(mod.ModuleName), 0);
                    }
                    _winLocked = (_kbHook != IntPtr.Zero);
                    if (_winLocked) AppLogger.Audit("HOOK", "Win 键游戏防误触锁已开启 (WH_KEYBOARD_LL)");
                    return _winLocked;
                }
                catch (Exception ex)
                {
                    AppLogger.Error("HOOK", "安装 WinLock 键盘钩子失败", ex.Message);
                    _winLocked = false;
                    return false;
                }
            }
            else
            {
                UninstallWinLock();
                return true;
            }
        }

        private void UninstallWinLock()
        {
            if (_kbHook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_kbHook); } catch { }
                _kbHook = IntPtr.Zero;
            }
            _kbProc = null;
            if (_winLocked)
            {
                _winLocked = false;
                AppLogger.Audit("HOOK", "Win 键防误触锁已解除");
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                int vk = Marshal.ReadInt32(lParam);
                if (vk == VK_LWIN || vk == VK_RWIN) return (IntPtr)1;
            }
            return CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            UninstallWinLock();
            if (_omenKeyWatcher != null)
            {
                try { _omenKeyWatcher.Stop(); } catch { }
                try { _omenKeyWatcher.Dispose(); } catch { }
                _omenKeyWatcher = null;
            }
            if (_powerHooked)
            {
                try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                _powerHooked = false;
            }
        }
    }
}
