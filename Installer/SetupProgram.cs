using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace Omen8F06HubSetup
{
    internal static class SetupProgram
    {
        public const string AppName = "OMEN 8F06 Hub";
        public const string AppVersion = "1.0.0";
        public const string Publisher = "xiaoyizpast (Open Source)";
        public const string RepoUrl = "https://github.com/xiaoyizpast/Omen8F06Hub";
        public const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Omen8F06Hub";
        public const string AutoStartTaskName = "Omen8F06HubAutoStart";

        public static readonly string[][] EmbeddedPayloads = new string[][]
        {
            new string[] { "Omen8F06Hub.Payload.Omen8F06Hub.exe", "Omen8F06Hub.exe" },
            new string[] { "Omen8F06Hub.Payload.omen8f06.ico", "omen8f06.ico" },
            new string[] { "Omen8F06Hub.Payload.README.md", "README.md" },
            new string[] { "Omen8F06Hub.Payload.DISCLAIMER.md", "DISCLAIMER.md" },
            new string[] { "Omen8F06Hub.Payload.LICENSE", "LICENSE" },
            new string[] { "Omen8F06Hub.Payload.OGH_REMOVAL_GUIDE.md", @"docs\OGH_REMOVAL_GUIDE.md" },
            new string[] { "Omen8F06Hub.Payload.OGH-Cleanup-Tool.ps1", @"scripts\OGH-Cleanup-Tool.ps1" }
        };

        [STAThread]
        private static int Main(string[] args)
        {
            bool uninstall = false;
            bool verifyOnly = false;
            bool previewShot = false;
            string previewPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].Trim().ToLowerInvariant();
                if (a == "--uninstall" || a == "/uninstall") uninstall = true;
                else if (a == "--verify-payload") verifyOnly = true;
                else if (a == "--capture-setup-preview" && i + 1 < args.Length)
                {
                    previewShot = true;
                    previewPath = args[i + 1];
                    i++;
                }
            }

            if (verifyOnly)
            {
                return VerifyEmbeddedPayloads() ? 0 : 1;
            }

            Application app = new Application();
            if (previewShot)
            {
                try
                {
                    SetupWindow w = new SetupWindow(false);
                    w.ShowInTaskbar = false;
                    w.Left = -3000;
                    w.Top = -3000;
                    w.Show();
                    w.UpdateLayout();
                    FrameworkElement fe = w.Content as FrameworkElement;
                    if (fe != null && fe.ActualWidth > 0 && fe.ActualHeight > 0)
                    {
                        System.Windows.Media.Imaging.RenderTargetBitmap rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)fe.ActualWidth, (int)fe.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        rtb.Render(fe);
                        System.Windows.Media.Imaging.PngBitmapEncoder enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (FileStream fs = File.Create(previewPath)) enc.Save(fs);
                    }
                    w.Close();
                    return 0;
                }
                catch { return 1; }
            }

            if (!IsAdministrator())
            {
                MessageBox.Show("安装或卸载 OMEN 8F06 Hub 需要管理员权限。", AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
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
                detail = "检测到原版 HPOmenCap 服务处于启用状态，建议安装后使用内置助手停用或卸载原版 OGH。";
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

        public static void StopRunningAppProcesses()
        {
            Process[] ps = Process.GetProcessesByName("Omen8F06Hub");
            for (int i = 0; i < ps.Length; i++)
            {
                try { ps[i].Kill(); ps[i].WaitForExit(2000); }
                catch { }
                finally { try { ps[i].Dispose(); } catch { } }
            }
        }

        public static int RunHidden(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args)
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
        private CheckBox _chkOpenOghHelper;
        private CheckBox _chkRemoveUserData;
        private Button _primaryBtn;
        private Button _oghGuideBtn;
        private ProgressBar _progress;
        private TextBlock _statusText;
        private string _installedDir = "";

        public SetupWindow(bool isUninstall)
        {
            _isUninstall = isUninstall;
            Title = isUninstall ? "卸载 OMEN 8F06 Hub" : ("OMEN 8F06 Hub 安装向导 v" + SetupProgram.AppVersion);
            Width = 680;
            Height = isUninstall ? 400 : 680;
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
            hdr.Children.Add(BuildOmenLogo());
            StackPanel titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = "OMEN 8F06 Hub 安装向导", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
            titles.Children.Add(new TextBlock
            {
                Text = "v" + SetupProgram.AppVersion + " · 专为 HP HyperX OMEN 16 (Board 8F06 · 9955HX + RTX 5060) 定制",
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
                    Margin = new Thickness(0, 0, 0, 12)
                };
                oghCard.Child = new TextBlock
                {
                    Text = "检测到原版 OGH：" + oghMsg + " 安装包已内置安全停用/卸载助手。",
                    FontSize = 11.5, Foreground = Freeze(0xFB, 0xBF, 0x24), TextWrapping = TextWrapping.Wrap
                };
                root.Children.Add(oghCard);
            }

            // 醒目免责声明框
            root.Children.Add(new TextBlock { Text = "使用前必读：非官方免责声明与适用机型限定", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) });
            string disclaimer = SetupProgram.ReadEmbeddedText("Omen8F06Hub.Payload.DISCLAIMER.md");
            if (string.IsNullOrEmpty(disclaimer)) disclaimer = "本软件为第三方开源工具，仅面向 HP OMEN 16 (8F06)，使用风险自担。";
            TextBox discBox = new TextBox
            {
                Text = disclaimer,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 165,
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
                Content = "我已阅读并知晓：本软件非 HP 官方软件，仅针对 8F06 主板，硬件控制风险由本人自行承担",
                Foreground = Freeze(0x60, 0xCD, 0xFF),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 14)
            };
            _acceptDisclaimer.Checked += delegate { _primaryBtn.IsEnabled = true; };
            _acceptDisclaimer.Unchecked += delegate { _primaryBtn.IsEnabled = false; };
            root.Children.Add(_acceptDisclaimer);

            // 安装目录
            root.Children.Add(new TextBlock { Text = "安装目录", FontSize = 12, Foreground = Freeze(0xC5, 0xC5, 0xC5), Margin = new Thickness(0, 0, 0, 5) });
            DockPanel dirRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            Button browse = MakeBtn("浏览...", false, OnBrowseDir);
            browse.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(browse, Dock.Right);
            dirRow.Children.Add(browse);

            string defaultDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Omen8F06Hub");
            _pathBox = new TextBox
            {
                Text = defaultDir,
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
            _chkAutoStart = MakeChk("创建开机免 UAC 静默自启任务", false);
            _chkLaunchAfter = MakeChk("安装完成后立即启动控制台", true);
            _chkOpenOghHelper = MakeChk("安装完成后打开原版 OGH 处理助手", hasOgh);

            Place(optGrid, _chkDesktop, 0, 0);
            Place(optGrid, _chkStartMenu, 0, 1);
            Place(optGrid, _chkAutoStart, 1, 0);
            Place(optGrid, _chkLaunchAfter, 1, 1);
            Place(optGrid, _chkOpenOghHelper, 2, 0);
            Grid.SetColumnSpan(_chkOpenOghHelper, 2);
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

            _oghGuideBtn = MakeBtn("查看原版 OGH 卸载指南", false, OnOpenOghGuidePreview);
            _oghGuideBtn.HorizontalAlignment = HorizontalAlignment.Left;
            foot.Children.Add(_oghGuideBtn);
            root.Children.Add(foot);

            Content = new Border { Background = Freeze(0x1C, 0x1C, 0x1C), Child = root };
        }

        private void BuildUninstallUi()
        {
            StackPanel root = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
            StackPanel hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            hdr.Children.Add(BuildOmenLogo());
            StackPanel titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = "卸载 OMEN 8F06 Hub", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
            titles.Children.Add(new TextBlock { Text = "将停止后台守护、移除快捷方式与开机计划任务，并恢复 BIOS 自动风扇", FontSize = 12, Foreground = Freeze(0xA8, 0xA8, 0xA8), Margin = new Thickness(0, 3, 0, 0) });
            hdr.Children.Add(titles);
            root.Children.Add(hdr);

            string curDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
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

            _chkRemoveUserData = MakeChk("同时删除用户配置与审计日志 (%LOCALAPPDATA%\\Omen8F06Hub)", false);
            _chkRemoveUserData.Margin = new Thickness(0, 0, 0, 16);
            root.Children.Add(_chkRemoveUserData);

            _progress = new ProgressBar { Height = 6, Maximum = 100, Value = 0, Background = Freeze(0x32, 0x32, 0x32), Foreground = Freeze(0xEF, 0x44, 0x44), BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 8) };
            root.Children.Add(_progress);
            _statusText = new TextBlock { Text = "点击「确认卸载」以彻底移除 OMEN 8F06 Hub（不会删除 PawnIO 驱动）。", FontSize = 11.5, Foreground = Freeze(0xA0, 0xA0, 0xA0), Margin = new Thickness(0, 0, 0, 20) };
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

        private void OnBrowseDir(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择 OMEN 8F06 Hub 安装目录";
                dlg.SelectedPath = _pathBox.Text;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    string sel = dlg.SelectedPath;
                    if (!sel.EndsWith("Omen8F06Hub", StringComparison.OrdinalIgnoreCase))
                        sel = System.IO.Path.Combine(sel, "Omen8F06Hub");
                    _pathBox.Text = sel;
                }
            }
        }

        private void OnOpenOghGuidePreview(object sender, RoutedEventArgs e)
        {
            try
            {
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OMEN8F06_OGH_Removal_Guide.md");
                SetupProgram.ExtractResource("Omen8F06Hub.Payload.OGH_REMOVAL_GUIDE.md", tmp);
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + tmp + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开指南失败: " + ex.Message, SetupProgram.AppName);
            }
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
                _statusText.Text = "正在停止旧版后台进程...";
                _progress.Value = 15;
                SetupProgram.StopRunningAppProcesses();

                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                _statusText.Text = "正在释放核心程序、图标与原版 OGH 卸载助手...";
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

                string mainExe = System.IO.Path.Combine(targetDir, "Omen8F06Hub.exe");
                string oghScript = System.IO.Path.Combine(targetDir, @"scripts\OGH-Cleanup-Tool.ps1");
                string oghGuide = System.IO.Path.Combine(targetDir, @"docs\OGH_REMOVAL_GUIDE.md");
                string iconLoc = mainExe + ",0";

                _statusText.Text = "正在创建快捷方式与控制面板卸载项...";
                _progress.Value = 70;

                if (_chkDesktop.IsChecked == true)
                {
                    string desktopLnk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "OMEN 8F06 Hub.lnk");
                    SetupProgram.CreateShortcut(desktopLnk, mainExe, "--wait-single-instance --unlock-live", targetDir, iconLoc, "OMEN 8F06 Hub 性能控制台 (管理员实机)", true);
                }

                if (_chkStartMenu.IsChecked == true)
                {
                    string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "OMEN 8F06 Hub");
                    if (!Directory.Exists(smDir)) Directory.CreateDirectory(smDir);
                    SetupProgram.CreateShortcut(System.IO.Path.Combine(smDir, "OMEN 8F06 Hub.lnk"), mainExe, "--wait-single-instance --unlock-live", targetDir, iconLoc, "启动 OMEN 8F06 Hub 控制台", true);
                    SetupProgram.CreateShortcut(System.IO.Path.Combine(smDir, "原版 OGH 停用与卸载助手.lnk"), "powershell.exe",
                        "-NoProfile -ExecutionPolicy Bypass -File \"" + oghScript + "\"", targetDir, "shell32.dll,31", "安全停用或卸载原版 OMEN Gaming Hub", true);
                    SetupProgram.CreateShortcut(System.IO.Path.Combine(smDir, "卸载 OMEN 8F06 Hub.lnk"), uninstExe, "--uninstall", targetDir, iconLoc, "卸载 OMEN 8F06 Hub", true);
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

                if (_chkAutoStart.IsChecked == true)
                {
                    _statusText.Text = "正在创建开机免 UAC 静默自启计划任务...";
                    _progress.Value = 85;
                    string taskArgs = string.Format("/Create /TN {0} /TR \"\\\"{1}\\\" --tray --unlock-live\" /SC ONLOGON /RL HIGHEST /F",
                        SetupProgram.AutoStartTaskName, mainExe);
                    SetupProgram.RunHidden("schtasks.exe", taskArgs);
                }

                _progress.Value = 100;
                _statusText.Text = "安装成功！文件已部署至 " + targetDir;

                if (_chkOpenOghHelper.IsChecked == true && File.Exists(oghScript))
                {
                    Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + oghScript + "\"")
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                }

                if (_chkLaunchAfter.IsChecked == true && File.Exists(mainExe))
                {
                    Process.Start(new ProcessStartInfo(mainExe, "--wait-single-instance --unlock-live")
                    {
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    });
                }

                MessageBox.Show(
                    "OMEN 8F06 Hub v" + SetupProgram.AppVersion + " 安装完成！\n\n" +
                    "• 安装路径：" + targetDir + "\n" +
                    "• 控制面板/Windows 设置「已安装的应用」中随时可标准卸载\n" +
                    "• 原版 OGH 处理指南位于：" + oghGuide,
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
                _statusText.Text = "正在停止后台守护并清理计划任务...";
                _progress.Value = 30;
                SetupProgram.StopRunningAppProcesses();
                SetupProgram.RunHidden("schtasks.exe", "/Delete /TN " + SetupProgram.AutoStartTaskName + " /F");

                _statusText.Text = "正在移除快捷方式与卸载注册表项...";
                _progress.Value = 60;
                string desktopLnk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "OMEN 8F06 Hub.lnk");
                try { if (File.Exists(desktopLnk)) File.Delete(desktopLnk); } catch { }
                string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "OMEN 8F06 Hub");
                try { if (Directory.Exists(smDir)) Directory.Delete(smDir, true); } catch { }
                try { Registry.LocalMachine.DeleteSubKeyTree(SetupProgram.UninstallRegPath, false); } catch { }

                if (_chkRemoveUserData != null && _chkRemoveUserData.IsChecked == true)
                {
                    string userDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omen8F06Hub");
                    try { if (Directory.Exists(userDir)) Directory.Delete(userDir, true); } catch { }
                }

                // 安全自删安装目录（仅当目录内确实存在 Omen8F06Hub.exe 且名称含 Omen8F06Hub）
                if (!string.IsNullOrEmpty(_installedDir)
                    && _installedDir.IndexOf("Omen8F06Hub", StringComparison.OrdinalIgnoreCase) >= 0
                    && File.Exists(System.IO.Path.Combine(_installedDir, "Omen8F06Hub.exe")))
                {
                    string cmd = "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + _installedDir + "\"";
                    Process.Start(new ProcessStartInfo("cmd.exe", cmd) { WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true });
                }

                _progress.Value = 100;
                _statusText.Text = "卸载完成。";
                MessageBox.Show("OMEN 8F06 Hub 已成功卸载。", SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                _primaryBtn.IsEnabled = true;
                MessageBox.Show("卸载异常：" + ex.Message, SetupProgram.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static Viewbox BuildOmenLogo()
        {
            Viewbox vb = new Viewbox { Width = 38, Height = 38 };
            Canvas cv = new Canvas { Width = 100, Height = 100 };
            LinearGradientBrush grad = new LinearGradientBrush { StartPoint = new Point(0, 0.79), EndPoint = new Point(0.98, 0.39) };
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x55, 0xE1), 0.0));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x04, 0x02), 0.46));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xB4, 0x02), 1.0));
            grad.Freeze();
            cv.Children.Add(new System.Windows.Shapes.Path { Fill = grad, Data = Geometry.Parse("M 3 47 L 50 3 L 97 47 L 70 47 L 50 30 L 30 47 Z") });
            cv.Children.Add(new System.Windows.Shapes.Path { Fill = grad, Data = Geometry.Parse("M 3 53 L 50 97 L 97 53 L 70 53 L 50 70 L 30 53 Z") });
            vb.Child = cv;
            return vb;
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
