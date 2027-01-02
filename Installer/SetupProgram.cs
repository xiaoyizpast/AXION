using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace AXIONSetup
{
    internal static class SetupProgram
    {
        public const string AppName = "AXION";
        public const string AppVersion = "1.5.4";
        public const string Publisher = "xiaoyizpast (Open Source)";
        public const string RepoUrl = "https://github.com/xiaoyizpast/AXION";
        public const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AXION";
        public const string AutoStartTaskName = "AXIONAutoStart";

        public static readonly string[][] EmbeddedPayloads = new string[][]
        {
            new string[] { "AXION.Payload.AXION.exe", "AXION.exe" },
            new string[] { "AXION.Payload.AXION.ico", "AXION.ico" },
            new string[] { "AXION.Payload.README.md", "README.md" },
            new string[] { "AXION.Payload.DISCLAIMER.md", "DISCLAIMER.md" },
            new string[] { "AXION.Payload.LICENSE", "LICENSE" },
            new string[] { "AXION.Payload.GUIDE.md", @"docs\GUIDE.md" },
            new string[] { "AXION.Payload.overview.png", @"docs\overview.png" },
            new string[] { "AXION.Payload.AMDFamily17.bin", @"modules\AMDFamily17.bin" },
            new string[] { "AXION.Payload.RyzenSMU.bin", @"modules\RyzenSMU.bin" },
            new string[] { "AXION.Payload.IntelMSR.bin", @"modules\IntelMSR.bin" },
            new string[] { "AXION.Payload.COPYING", @"modules\COPYING" }
        };

        [STAThread]
        private static int Main(string[] args)
        {
            bool uninstall = false;
            bool verifyOnly = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].Trim().ToLowerInvariant();
                if (a == "--uninstall" || a == "/uninstall") uninstall = true;
                else if (a == "--verify-payload") verifyOnly = true;
            }

            if (verifyOnly)
            {
                return VerifyEmbeddedPayloads() ? 0 : 1;
            }

            Application app = new Application();
            if (!IsAdministrator())
            {
                MessageBox.Show("安装或卸载 AXION 需要管理员权限。", AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }

            SetupWindow win = new SetupWindow(uninstall);
            app.Run(win);
            return 0;
        }

        private static bool VerifyEmbeddedPayloads()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                for (int i = 0; i < EmbeddedPayloads.Length; i++)
                {
                    using (Stream s = asm.GetManifestResourceStream(EmbeddedPayloads[i][0]))
                    {
                        if (s == null || s.Length == 0) return false;
                        if (i == 0)
                        {
                            byte[] hdr = new byte[2];
                            if (s.Read(hdr, 0, 2) != 2 || hdr[0] != (byte)'M' || hdr[1] != (byte)'Z')
                                return false;
                        }
                    }
                }
                return true;
            }
            catch { return false; }
        }

        public static bool IsAdministrator()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                return id != null && new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public static string ReadEmbeddedText(string resName)
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(resName))
                {
                    if (s == null) return "";
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8)) return sr.ReadToEnd();
                }
            }
            catch { return ""; }
        }

        public static void ExtractResource(string resName, string destPath)
        {
            string dir = System.IO.Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(resName))
            {
                if (s == null) throw new InvalidOperationException("缺少内嵌安装包资源: " + resName);
                using (FileStream fs = File.Create(destPath))
                {
                    s.CopyTo(fs);
                }
            }
        }

        public static bool DetectPawnIoInstalled()
        {
            try
            {
                if (File.Exists(@"C:\Program Files\PawnIO\PawnIOLib.dll")) return true;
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
                        if (!string.IsNullOrEmpty(loc) && File.Exists(System.IO.Path.Combine(loc.Trim().Trim('"'), "PawnIOLib.dll")))
                            return true;
                    }
                }
                catch { }
            }
            return false;
        }

        public static bool DetectOghPresent(out string detail)
        {
            detail = "";
            bool bg = Process.GetProcessesByName("OmenCommandCenterBackground").Length > 0;
            bool svc = false;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HPOmenCap"))
                {
                    if (k != null)
                    {
                        object st = k.GetValue("Start");
                        svc = (st != null && Convert.ToInt32(st) != 4);
                    }
                }
            }
            catch { }

            if (bg)
            {
                detail = "检测到原版 OmenCommandCenterBackground 正在后台运行，会与本程序抢写功耗墙、风扇与键盘背光。";
                return true;
            }
            if (svc)
            {
                detail = "HPOmenCap 服务已启用，请避免多个程序同时控扇。";
                return true;
            }
            return false;
        }

        public static void CreateShortcut(string lnkPath, string targetExe, string arguments, string workDir, string iconLocation, string desc, bool runAsAdmin)
        {
            string dir = System.IO.Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type scType = sc.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { targetExe });
            if (!string.IsNullOrEmpty(arguments))
                scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { arguments });
            if (!string.IsNullOrEmpty(workDir))
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            if (!string.IsNullOrEmpty(iconLocation))
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { iconLocation });
            if (!string.IsNullOrEmpty(desc))
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);

            if (runAsAdmin && File.Exists(lnkPath))
            {
                byte[] bytes = File.ReadAllBytes(lnkPath);
                if (bytes.Length > 0x15)
                {
                    bytes[0x15] = (byte)(bytes[0x15] | 0x20); // SLDF_RUNAS_USER
                    File.WriteAllBytes(lnkPath, bytes);
                }
            }
        }


        public static readonly string InstallDir=System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AXION");

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        public static extern bool MoveFileEx(string path, string destination, int flags);

        public static void CheckPath(string path)
        {
            if ((Directory.Exists(path) || File.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint)!=0)
                throw new IOException("为保护其他目录，拒绝操作链接或重定向路径。");
        }

        public static void CheckInstallTarget(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !string.Equals(System.IO.Path.GetFullPath(dir),
                InstallDir,StringComparison.OrdinalIgnoreCase))
                throw new IOException("仅允许操作 Program Files 下的 AXION 安装目录。");
            CheckPath(InstallDir);
            CheckPath(System.IO.Path.Combine(InstallDir,"docs"));
            foreach (var entry in EmbeddedPayloads) CheckPath(System.IO.Path.Combine(InstallDir,entry[1]));
            CheckPath(System.IO.Path.Combine(InstallDir,"Uninstall.exe"));
        }

        public static void EnsureAppClosed()
        {
            var legacy=Process.GetProcessesByName("Omen8F06Hub");
            foreach (var p in legacy) p.Dispose();
            if (legacy.Length!=0) throw new InvalidOperationException("请先从托盘正常退出旧版 OMEN 8F06 Hub。");
            var running=Process.GetProcessesByName("AXION");
            foreach (var p in running) p.Dispose();
            if (running.Length!=0)
                throw new InvalidOperationException("请从托盘退出 AXION，等待风扇交还固件后重试。");
        }

        public static void RemoveIfEmpty(string path)
        {
            CheckPath(path);
            if (Directory.Exists(path) && Directory.GetFileSystemEntries(path).Length==0) Directory.Delete(path);
        }

        public static int RunHidden(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,file), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(6000);
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }

    internal class SetupWindow : Window
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly bool _isUninstall;
        private TextBox _pathBox;
        private CheckBox _acceptDisclaimer;
        private CheckBox _chkDesktop;
        private CheckBox _chkStartMenu;
        private CheckBox _chkAutoStart;
        private CheckBox _chkLaunchAfter;
        private Button _primaryBtn;
        private ProgressBar _progress;
        private TextBlock _statusText;
        private string _installedDir = "";

        public SetupWindow(bool isUninstall)
        {
            _isUninstall = isUninstall;
            Title = isUninstall ? "卸载 AXION" : ("AXION 安装向导 v" + SetupProgram.AppVersion);
            Width = 680;
            Height = isUninstall ? 400 : 730;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Freeze(0x1C, 0x1C, 0x1C);
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");

            if (isUninstall) BuildUninstallUi();
            else BuildInstallUi();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            }
            catch { }
        }

        private void BuildInstallUi()
        {
            StackPanel root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };

            // 头部品牌区
            StackPanel hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            hdr.Children.Add(BuildAxionLogo());
            StackPanel titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = "AXION 安装向导", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
            titles.Children.Add(new TextBlock
            {
                Text = "v" + SetupProgram.AppVersion + " · 支持 HP OMEN 16 (8F06 已验证 / 8D41 / 8D3F / 8E35 / 8E9A 实验性) · 内置官方 PawnIO 模块",
                FontSize = 11.5, Foreground = Freeze(0xA8, 0xA8, 0xA8), Margin = new Thickness(0, 2, 0, 0)
            });
            hdr.Children.Add(titles);
            root.Children.Add(hdr);

            // OGH 冲突实时检测卡
            string oghMsg;
            bool hasOgh = SetupProgram.DetectOghPresent(out oghMsg);
            if (hasOgh)
            {
                Border oghCard = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(30, 251, 191, 36)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(85, 251, 191, 36)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                oghCard.Child = new TextBlock
                {
                    Text = oghMsg + " 安装后可在 AXION 首页一键「暂时停用 OGH 冲突」消除抢写。",
                    FontSize = 11.5, Foreground = Freeze(0xFB, 0xBF, 0x24), TextWrapping = TextWrapping.Wrap
                };
                root.Children.Add(oghCard);
            }

            // PawnIO 驱动实时检测卡
            if (!SetupProgram.DetectPawnIoInstalled())
            {
                Border pawnCard = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(26, 96, 205, 255)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(80, 96, 205, 255)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                DockPanel pawnDock = new DockPanel();
                Button openPawnBtn = MakeBtn("下载 PawnIO", false, delegate
                {
                    try { Process.Start(new ProcessStartInfo("https://pawnio.eu/") { UseShellExecute = true }); }
                    catch { }
                });
                openPawnBtn.Padding = new Thickness(10, 4, 10, 4);
                openPawnBtn.FontSize = 11.5;
                openPawnBtn.Margin = new Thickness(10, 0, 0, 0);
                openPawnBtn.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(openPawnBtn, Dock.Right);
                pawnDock.Children.Add(openPawnBtn);
                pawnDock.Children.Add(new TextBlock
                {
                    Text = "未检测到 PawnIO 签名驱动：风扇与功耗控制可正常运行，但 AMD RyzenSMU、SMN 温度、CPPC 限频与降压需额外安装 PawnIO（本安装包已自带全部官方模块，装完驱动后在设置页点「重新连接」即可）。",
                    FontSize = 11.2, Foreground = Freeze(0x93, 0xDF, 0xFF), TextWrapping = TextWrapping.Wrap
                });
                pawnCard.Child = pawnDock;
                root.Children.Add(pawnCard);
            }

            // 醒目免责声明框
            root.Children.Add(new TextBlock { Text = "适用机型与风险说明", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) });
            string disclaimer = SetupProgram.ReadEmbeddedText("AXION.Payload.DISCLAIMER.md");
            if (string.IsNullOrEmpty(disclaimer)) disclaimer = "本软件为第三方开源工具，仅面向 HP OMEN 16 (8F06)，使用风险自担。";
            disclaimer=Regex.Replace(disclaimer.Replace("**","").Replace("\x60",""),@"(?m)^#+\s*","");
            disclaimer=Regex.Replace(disclaimer,@"\[([^\]]+)\]\([^)]+\)","$1");
            TextBox discBox = new TextBox
            {
                Text = disclaimer,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 145,
                Background = Freeze(0x28, 0x28, 0x28),
                Foreground = Freeze(0xD8, 0xD8, 0xD8),
                BorderBrush = Freeze(0x40, 0x40, 0x40),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(discBox);

            _acceptDisclaimer = new CheckBox
            {
                Content = "我已阅读并理解风险，确认 AXION 为第三方软件，目前适配 8F06（已验证）、8D41、8D3F、8E35 与 8E9A（实验性）主板。",
                Foreground = Freeze(0x60, 0xCD, 0xFF),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 12)
            };
            _acceptDisclaimer.Checked += delegate { _primaryBtn.IsEnabled = true; };
            _acceptDisclaimer.Unchecked += delegate { _primaryBtn.IsEnabled = false; };
            root.Children.Add(_acceptDisclaimer);

            // 安装目录
            root.Children.Add(new TextBlock { Text = "安装目录", FontSize = 12, Foreground = Freeze(0xC5, 0xC5, 0xC5), Margin = new Thickness(0, 0, 0, 5) });
            DockPanel dirRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            string defaultDir = SetupProgram.InstallDir;
            _pathBox = new TextBox
            {
                Text = defaultDir, IsReadOnly = true,
                Height = 32,
                Background = Freeze(0x2C, 0x2C, 0x2C),
                Foreground = Brushes.White,
                BorderBrush = Freeze(0x45, 0x45, 0x45),
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 12.5
            };
            dirRow.Children.Add(_pathBox);
            root.Children.Add(dirRow);

            // 快捷选项
            Grid optGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            optGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            optGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _chkDesktop = MakeChk("创建桌面管理员快捷方式", true);
            _chkStartMenu = MakeChk("创建开始菜单与卸载入口", true);
            _chkAutoStart = MakeChk("登录后以管理员权限启动到托盘", false);
            _chkLaunchAfter = MakeChk("安装完成后立即启动控制台", true);

            Place(optGrid, _chkDesktop, 0, 0);
            Place(optGrid, _chkStartMenu, 0, 1);
            Place(optGrid, _chkAutoStart, 1, 0);
            Place(optGrid, _chkLaunchAfter, 1, 1);
            root.Children.Add(optGrid);

            _progress = new ProgressBar { Height = 6, Maximum = 100, Value = 0, Background = Freeze(0x32, 0x32, 0x32), Foreground = Freeze(0x60, 0xCD, 0xFF), BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(_progress);
            _statusText = new TextBlock { Text = "请先勾选上方声明，然后点击「开始安装」。", FontSize = 11.5, Foreground = Freeze(0xA0, 0xA0, 0xA0), Margin = new Thickness(0, 0, 0, 14) };
            root.Children.Add(_statusText);

            // 底部按钮
            DockPanel foot = new DockPanel();
            StackPanel rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button cancelBtn = MakeBtn("取消", false, delegate { Close(); });
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            _primaryBtn = MakeBtn("开始安装", true, OnInstallClick);
            _primaryBtn.IsEnabled = false;
            rightBtns.Children.Add(cancelBtn);
            rightBtns.Children.Add(_primaryBtn);
            DockPanel.SetDock(rightBtns, Dock.Right);
            foot.Children.Add(rightBtns);

            root.Children.Add(foot);

            Content = new Border { Background = Freeze(0x1C, 0x1C, 0x1C), Child = root };
        }

        private void BuildUninstallUi()
        {
            StackPanel root = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
            StackPanel hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            hdr.Children.Add(BuildAxionLogo());
            StackPanel titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = "卸载 AXION", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
            titles.Children.Add(new TextBlock { Text = "请先从托盘退出。卸载时保留个人配置、日志与驱动。", FontSize = 12, Foreground = Freeze(0xA8, 0xA8, 0xA8), Margin = new Thickness(0, 3, 0, 0) });
            hdr.Children.Add(titles);
            root.Children.Add(hdr);

            string curDir = SetupProgram.InstallDir;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SetupProgram.UninstallRegPath))
                {
                    if (k != null)
                    {
                        string loc = k.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc)) curDir = loc.TrimEnd('\\');
                    }
                }
            }
            catch { }
            _installedDir = curDir;

            root.Children.Add(new TextBlock
            {
                Text = "安装目录：" + _installedDir,
                FontSize = 12, Foreground = Freeze(0xD0, 0xD0, 0xD0), Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap
            });


            _progress = new ProgressBar { Height = 6, Maximum = 100, Value = 0, Background = Freeze(0x32, 0x32, 0x32), Foreground = Freeze(0xEF, 0x44, 0x44), BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 8) };
            root.Children.Add(_progress);
            _statusText = new TextBlock { Text = "点击「确认卸载」以移除 AXION（不会删除 PawnIO 驱动）。", FontSize = 11.5, Foreground = Freeze(0xA0, 0xA0, 0xA0), Margin = new Thickness(0, 0, 0, 20) };
            root.Children.Add(_statusText);

            StackPanel rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button cancelBtn = MakeBtn("取消", false, delegate { Close(); });
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            _primaryBtn = MakeBtn("确认卸载", true, OnUninstallClick);
            _primaryBtn.Background = Freeze(0xDC, 0x26, 0x26);
            _primaryBtn.Foreground = Brushes.White;
            rightBtns.Children.Add(cancelBtn);
            rightBtns.Children.Add(_primaryBtn);
            root.Children.Add(rightBtns);

            Content = new Border { Background = Freeze(0x1C, 0x1C, 0x1C), Child = root };
        }

        private void OnInstallClick(object sender, RoutedEventArgs e)
        {
            string targetDir = (_pathBox.Text ?? "").Trim().TrimEnd('\\');
            if (string.IsNullOrEmpty(targetDir) || targetDir.Length < 4)
            {
                MessageBox.Show("请输入有效的安装目录路径。", SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _primaryBtn.IsEnabled = false;
            try
            {
                _statusText.Text = "正在检查后台进程...";
                _progress.Value = 15;
                SetupProgram.EnsureAppClosed();
                SetupProgram.CheckInstallTarget(targetDir);

                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                _statusText.Text = "正在释放核心程序、图标与说明文件...";
                _progress.Value = 40;

                for (int i = 0; i < SetupProgram.EmbeddedPayloads.Length; i++)
                {
                    string dst = System.IO.Path.Combine(targetDir, SetupProgram.EmbeddedPayloads[i][1]);
                    SetupProgram.ExtractResource(SetupProgram.EmbeddedPayloads[i][0], dst);
                }

                // 复制自身作为标准卸载器
                string selfExe = Process.GetCurrentProcess().MainModule.FileName;
                string uninstExe = System.IO.Path.Combine(targetDir, "Uninstall.exe");
                if (!string.Equals(selfExe, uninstExe, StringComparison.OrdinalIgnoreCase))
                    File.Copy(selfExe, uninstExe, true);

                string mainExe = System.IO.Path.Combine(targetDir, "AXION.exe");
                string iconLoc = mainExe + ",0";

                _statusText.Text = "正在创建快捷方式与控制面板卸载项...";
                _progress.Value = 70;

                if (_chkDesktop.IsChecked == true)
                {
                    string desktopLnk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "AXION.lnk");
                    SetupProgram.CreateShortcut(desktopLnk, mainExe, "--wait-single-instance --unlock-live", targetDir, iconLoc, "AXION 性能控制台 (管理员实机)", true);
                }

                if (_chkStartMenu.IsChecked == true)
                {
                    string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "AXION");
                    SetupProgram.CheckPath(smDir);
                    if (!Directory.Exists(smDir)) Directory.CreateDirectory(smDir);
                    SetupProgram.CreateShortcut(System.IO.Path.Combine(smDir, "AXION.lnk"), mainExe, "--wait-single-instance --unlock-live", targetDir, iconLoc, "启动 AXION 控制台", true);
                    SetupProgram.CreateShortcut(System.IO.Path.Combine(smDir, "卸载 AXION.lnk"), uninstExe, "--uninstall", targetDir, iconLoc, "卸载 AXION", true);
                }

                // 写入控制面板 / Win11 已安装应用卸载注册表
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(SetupProgram.UninstallRegPath))
                {
                    k.SetValue("DisplayName", SetupProgram.AppName);
                    k.SetValue("DisplayVersion", SetupProgram.AppVersion);
                    k.SetValue("Publisher", SetupProgram.Publisher);
                    k.SetValue("DisplayIcon", iconLoc);
                    k.SetValue("InstallLocation", targetDir);
                    k.SetValue("UninstallString", "\"" + uninstExe + "\" --uninstall");
                    k.SetValue("URLInfoAbout", SetupProgram.RepoUrl);
                    k.SetValue("EstimatedSize", 1024, RegistryValueKind.DWord);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }

                string taskNote = "";
                if (_chkAutoStart.IsChecked == true)
                {
                    _statusText.Text = "正在创建 AXION 登录任务...";
                    _progress.Value = 85;
                    try { AXION.Services.AutoStartTask.Create(mainExe); }
                    catch (Exception ex) { throw new IOException("文件已部署，但创建计划任务失败。" + ex.Message, ex); }
                }
                else
                {
                    // 旧版创建的任务会在拔电时强制结束 AXION，升级时就地修复；失败不影响已完成的部署
                    try { if (AXION.Services.AutoStartTask.RepairExisting()) taskNote = "• 已修复原有自启任务：拔电后不再被系统结束\n"; }
                    catch (Exception ex) { taskNote = "• 原有自启任务未能修复，请在「设置与诊断」中重试：" + ex.Message + "\n"; }
                }

                _progress.Value = 100;
                _statusText.Text = "安装成功！文件已部署至 " + targetDir;

                if (_chkLaunchAfter.IsChecked == true && File.Exists(mainExe))
                {
                    Process.Start(new ProcessStartInfo(mainExe, "--wait-single-instance --unlock-live")
                    {
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    });
                }

                MessageBox.Show(
                    "AXION v" + SetupProgram.AppVersion + " 安装完成！\n\n" +
                    "• 安装路径：" + targetDir + "\n" + taskNote +
                    "• 控制面板/Windows 设置「已安装的应用」中随时可标准卸载\n" +
                    "• 安装目录的 docs 文件夹内包含使用说明。",
                    SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                _primaryBtn.IsEnabled = true;
                _statusText.Text = "安装出错：" + ex.Message;
                MessageBox.Show("安装过程发生错误：\n" + ex.Message, SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnUninstallClick(object sender, RoutedEventArgs e)
        {
            _primaryBtn.IsEnabled = false;
            try
            {
                _statusText.Text = "正在检查后台守护并清理计划任务...";
                _progress.Value = 30;
                SetupProgram.EnsureAppClosed();
                SetupProgram.CheckInstallTarget(_installedDir);
                if (!File.Exists(System.IO.Path.Combine(_installedDir,"AXION.exe"))) throw new IOException("未找到本产品的安装文件。");
                SetupProgram.RunHidden("schtasks.exe", "/Delete /TN " + SetupProgram.AutoStartTaskName + " /F");

                _statusText.Text = "正在移除快捷方式与卸载注册表项...";
                _progress.Value = 60;
                string desktopLnk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "AXION.lnk");
                try { if (File.Exists(desktopLnk)) File.Delete(desktopLnk); } catch { }
                string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "AXION");

                SetupProgram.CheckPath(smDir);
                if (Directory.Exists(smDir))
                {
                    File.Delete(System.IO.Path.Combine(smDir,"AXION.lnk"));
                    File.Delete(System.IO.Path.Combine(smDir,"卸载 AXION.lnk"));
                    SetupProgram.RemoveIfEmpty(smDir);
                }
                foreach (var item in SetupProgram.EmbeddedPayloads)
                    File.Delete(System.IO.Path.Combine(_installedDir,item[1]));
                SetupProgram.RemoveIfEmpty(System.IO.Path.Combine(_installedDir,"docs"));
                string uninstaller=System.IO.Path.Combine(_installedDir,"Uninstall.exe");
                string note="";
                if (string.Equals(Process.GetCurrentProcess().MainModule.FileName,uninstaller,StringComparison.OrdinalIgnoreCase))
                {
                    note = SetupProgram.MoveFileEx(uninstaller,null,4) ?
                        "重启后系统将清理卸载器。" : "请在关闭窗口后手动移除 Uninstall.exe。";
                }
                else File.Delete(uninstaller);
                SetupProgram.RemoveIfEmpty(_installedDir);
                Registry.LocalMachine.DeleteSubKey(SetupProgram.UninstallRegPath,false);

                _progress.Value = 100;
                _statusText.Text = "卸载完成。";
                MessageBox.Show("AXION 已卸载。"+note, SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                _primaryBtn.IsEnabled = true;
                MessageBox.Show("卸载异常：" + ex.Message, SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static Image BuildAxionLogo()
        {
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("AXION.Payload.AXION.ico"))
            {
                var decoder=new System.Windows.Media.Imaging.IconBitmapDecoder(stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                return new Image { Width=44, Height=44, Source=decoder.Frames[decoder.Frames.Count-1] };
            }
        }

        private static CheckBox MakeChk(string text, bool isChecked)
        {
            return new CheckBox { Content = text, IsChecked = isChecked, Foreground = Freeze(0xDC, 0xDC, 0xDC), FontSize = 12, Margin = new Thickness(0, 4, 8, 4) };
        }

        private static Button MakeBtn(string text, bool primary, RoutedEventHandler onClick)
        {
            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "BtnBd";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;

            Trigger disTrg = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disTrg.Setters.Add(new Setter(Border.BackgroundProperty, Freeze(0x2E, 0x2E, 0x2E), "BtnBd"));
            disTrg.Setters.Add(new Setter(Control.ForegroundProperty, Freeze(0x78, 0x78, 0x78)));
            tpl.Triggers.Add(disTrg);

            Button b = new Button
            {
                Content = text,
                Padding = new Thickness(16, 7, 16, 7),
                FontSize = 12.5,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Background = primary ? Freeze(0x60, 0xCD, 0xFF) : Freeze(0x34, 0x34, 0x34),
                Foreground = primary ? Freeze(0x0E, 0x0E, 0x0E) : Brushes.White,
                BorderBrush = Freeze(0x48, 0x48, 0x48),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Template = tpl
            };
            if (onClick != null) b.Click += onClick;
            return b;
        }

        private static void Place(Grid g, UIElement el, int r, int c) { Grid.SetRow(el, r); Grid.SetColumn(el, c); g.Children.Add(el); }
        private static SolidColorBrush Freeze(byte r, byte g, byte b) { SolidColorBrush br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }
    }
}
