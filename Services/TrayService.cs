using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    /// <summary>
    /// 系统托盘驻留服务（UI 线程安全更新、左键即开/隐藏、右键预设菜单、嵌入真实图标、隐藏托盘引导气泡）。
    /// </summary>
    public class TrayService : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly HardwareCoordinator _coord;
        private readonly Dispatcher _dispatcher;
        private readonly Action _togglePopup;
        private readonly Action _showWindow;
        private readonly Action _exitApp;

        private NotifyIcon _icon;
        private ContextMenuStrip _menu;
        private Icon _trayIcon;
        private IntPtr _ownedHIcon = IntPtr.Zero;
        private bool _shownTrayHintOnce;
        private bool _disposed;

        public TrayService(HardwareCoordinator coord, Dispatcher dispatcher, Action togglePopup, Action showWindow, Action exitApp)
        {
            _coord = coord;
            _dispatcher = dispatcher;
            _togglePopup = togglePopup;
            _showWindow = showWindow;
            _exitApp = exitApp;
        }

        public void Initialize()
        {
            _trayIcon = LoadOrCreateIcon(out _ownedHIcon);
            _menu = new ContextMenuStrip();

            ToolStripMenuItem openItem = new ToolStripMenuItem("打开 OMEN 8F06 控制台");
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            openItem.Click += delegate { if (_showWindow != null) _showWindow(); };
            _menu.Items.Add(openItem);
            _menu.Items.Add(new ToolStripSeparator());

            for (int i = 0; i < _coord.Config.Presets.Count; i++)
            {
                PresetProfile p = _coord.Config.Presets[i];
                string pid = p.Id;
                ToolStripMenuItem pi = new ToolStripMenuItem("切换预设 · " + p.Name);
                pi.Click += delegate { _coord.ApplyPreset(pid); };
                _menu.Items.Add(pi);
            }

            _menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem quickGame = new ToolStripMenuItem("快捷 · 一键游戏开黑（GPU优先+高刷+锁Win+清内存）");
            quickGame.Click += delegate { _coord.ExecuteQuickAction("game_ready"); };
            _menu.Items.Add(quickGame);

            ToolStripMenuItem quickQuiet = new ToolStripMenuItem("快捷 · 一键图书馆静音（超静音+60Hz+关灯）");
            quickQuiet.Click += delegate { _coord.ExecuteQuickAction("silent_library"); };
            _menu.Items.Add(quickQuiet);

            ToolStripMenuItem trimMem = new ToolStripMenuItem("快捷 · 一键清理内存");
            trimMem.Click += delegate { _coord.TrimMemoryNow(); };
            _menu.Items.Add(trimMem);

            ToolStripMenuItem toggleOverlay = new ToolStripMenuItem("开关 · 桌面性能监控浮窗");
            toggleOverlay.Click += delegate { _coord.SetOverlayEnabled(!_coord.Config.Overlay.Enabled); };
            _menu.Items.Add(toggleOverlay);

            _menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem autoFanItem = new ToolStripMenuItem("立即恢复 BIOS 自动风扇");
            autoFanItem.Click += delegate { _coord.ApplyFanSettings(FanControlMode.AutoBios, 0, 0); };
            _menu.Items.Add(autoFanItem);

            ToolStripMenuItem taskbarSettingsItem = new ToolStripMenuItem("打开任务栏设置（固定托盘图标）");
            taskbarSettingsItem.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true }); }
                catch { }
            };
            _menu.Items.Add(taskbarSettingsItem);

            _menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exitItem = new ToolStripMenuItem("安全退出（恢复自动风扇）");
            exitItem.Click += delegate { if (_exitApp != null) _exitApp(); };
            _menu.Items.Add(exitItem);

            _icon = new NotifyIcon
            {
                Icon = _trayIcon,
                Text = "OMEN 8F06 Hub",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _icon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (_togglePopup != null) _togglePopup();
                }
            };
            _icon.DoubleClick += delegate
            {
                if (_showWindow != null) _showWindow();
            };

            _coord.TelemetryUpdated += OnTelemetryUpdated;
            AppLogger.Info("TRAY", "系统托盘图标已注册并显示（Win11 首次运行可能折叠在右下角 ^ 隐藏图标内）");
        }

        public void ShowMinimizedToTrayHintOnce()
        {
            if (_shownTrayHintOnce || _icon == null || _disposed) return;
            _shownTrayHintOnce = true;
            RunOnUiThread(delegate
            {
                try
                {
                    if (_icon != null)
                    {
                        _icon.ShowBalloonTip(
                            3500,
                            "OMEN 8F06 Hub 正在托盘后台运行",
                            "若未在右下角直接看到红菱形图标，请点击任务栏右下角「^」展开隐藏图标并拖出固定。",
                            ToolTipIcon.Info);
                    }
                }
                catch { }
            });
        }

        private void OnTelemetryUpdated(TelemetrySnapshot s)
        {
            if (_disposed || _icon == null || s == null) return;
            string tip = string.Format("OMEN 8F06{0}\nCPU {1}°C | GPU {2}°C\nFan {3}/{4} RPM",
                s.IsSimulationMode ? " [模拟]" : "",
                s.CpuTempC, s.GpuTempC, s.FanCpuRpm, s.FanGpuRpm);
            if (tip.Length > 63) tip = tip.Substring(0, 63);

            // 严格切回 UI 线程更新 NotifyIcon，避免后台线程跨线程操作句柄导致托盘异常
            RunOnUiThread(delegate
            {
                if (_disposed || _icon == null) return;
                try { _icon.Text = tip; } catch { }
            });
        }

        private void RunOnUiThread(Action act)
        {
            if (act == null) return;
            if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                if (_dispatcher.CheckAccess()) act();
                else _dispatcher.BeginInvoke(act);
            }
        }

        public static Icon LoadOrCreateIcon(out IntPtr ownedHIcon)
        {
            ownedHIcon = IntPtr.Zero;
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                Icon assoc = Icon.ExtractAssociatedIcon(exe);
                if (assoc != null) return assoc;
            }
            catch { }
            return CreateOmenDiamondIcon(out ownedHIcon);
        }

        public static Icon CreateOmenDiamondIcon(out IntPtr ownedHIcon)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                Point[] outer = new Point[]
                {
                    new Point(16, 1), new Point(31, 16), new Point(16, 31), new Point(1, 16)
                };
                using (LinearGradientBrush br = new LinearGradientBrush(
                    new Point(1, 1), new Point(31, 31),
                    Color.FromArgb(255, 244, 63, 94), Color.FromArgb(255, 190, 18, 60)))
                {
                    g.FillPolygon(br, outer);
                }
                Point[] inner = new Point[]
                {
                    new Point(16, 9), new Point(23, 16), new Point(16, 23), new Point(9, 16)
                };
                using (SolidBrush dark = new SolidBrush(Color.FromArgb(255, 14, 17, 25)))
                {
                    g.FillPolygon(dark, inner);
                }
                ownedHIcon = bmp.GetHicon();
                return Icon.FromHandle(ownedHIcon);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _coord.TelemetryUpdated -= OnTelemetryUpdated;
            if (_icon != null)
            {
                try { _icon.Visible = false; _icon.Dispose(); } catch { }
                _icon = null;
            }
            if (_menu != null)
            {
                try { _menu.Dispose(); } catch { }
                _menu = null;
            }
            if (_trayIcon != null)
            {
                try { _trayIcon.Dispose(); } catch { }
                _trayIcon = null;
            }
            if (_ownedHIcon != IntPtr.Zero)
            {
                try { DestroyIcon(_ownedHIcon); } catch { }
                _ownedHIcon = IntPtr.Zero;
            }
        }
    }
}
