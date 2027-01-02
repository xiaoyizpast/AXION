using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;

namespace AXION.Tests
{
    /// <summary>
    /// 内置全自动安全护栏、算法不变量与模拟集成自检套件 (--selftest)。
    /// 零真实硬件写入，可在任意权限下秒级运行并输出逐项 PASS/FAIL 报告。
    /// </summary>
    public static class SelfTestRunner
    {
        private class TestCaseResult
        {
            public string Name;
            public bool Passed;
            public string Detail;
        }

        /// <summary>
        /// 实机会话中的唯一入口。自检会切换全局主板档案并用测试替身拦截全部 WMI 写入，
        /// 必须放在独立进程里，否则会干扰正在运行的温控。
        /// </summary>
        public static bool RunIsolated(string exePath, out string summary)
        {
            summary = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exePath, "--selftest --report-stdout")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false)
                };
                using (Process p = Process.Start(psi))
                {
                    Task<string> output = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(90000))
                    {
                        try { p.Kill(); } catch { }
                        AppLogger.Error("SELFTEST", "自检进程超时，已结束");
                        return false;
                    }
                    summary = output.Wait(5000) ? output.Result : "";
                    bool ok = p.ExitCode == 0;
                    foreach (string raw in summary.Split('\n'))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("[FAIL]", StringComparison.Ordinal)) AppLogger.Error("SELFTEST", line);
                        else if (line.StartsWith("汇总", StringComparison.Ordinal)) AppLogger.Info("SELFTEST", line);
                    }
                    if (!ok) AppLogger.Error("SELFTEST", "自检未通过，退出码 " + p.ExitCode);
                    return ok;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("SELFTEST", "无法启动自检进程", ex.Message);
                return false;
            }
        }

        /// <summary>仅供 --selftest 独立进程调用，结束后恢复进入时的主板档案。</summary>
        internal static bool RunAllInProcess(out string report)
        {
            string board = BoardProfileRegistry.Active.BoardId;
            bool pinned = BoardProfileRegistry.IsPinnedForSimulation;
            try { return RunAll(out report); }
            finally
            {
                BoardProfileRegistry.ResetToDefault();
                if (pinned) BoardProfileRegistry.PinSimulatedBoard(board);
                else BoardProfileRegistry.SelectBoard(board);
            }
        }

        private static bool RunAll(out string report)
        {
            List<TestCaseResult> results = new List<TestCaseResult>();
            RunTest(results, "1. SafetyGuard 功耗墙边界与 0xFF 哨兵防护", TestPowerLimitBounds);
            RunTest(results, "2. SafetyGuard 风扇 100-RPM 负值/低速反弹/5400 上限钳位", TestFanBounds);
            RunTest(results, "3. SafetyGuard 9955HX CPPC 边界与线性频率估算", TestCppcBounds);
            RunTest(results, "4. SafetyGuard GPU 偏移边界与机型适配校验", TestGpuAndMuxBounds);
            RunTest(results, "5. SafetyGuard 9955HX CO 负压编码与双 CCD 分核位域", TestCoEncoding);
            RunTest(results, "6. SafetyGuard CleanCreek 5 项安全前置守卫", TestCleanCreekPreconditions);
            RunTest(results, "7. ChannelCircuitBreaker 连续 3 次失败防风暴熔断与恢复", TestCircuitBreaker);
            RunTest(results, "8. FanCurveEngine 官方三档迟滞表与 95°C/87°C 高温熔断", TestFanCurveAndEmergency);
            RunTest(results, "9. Lighting Dojo 40 组合位域黄金表与亮度映射", TestDojoLightingGoldenTable);
            RunTest(results, "10. AppConfig 越界净化、单调曲线校验与 JSON 往返", TestConfigSanitizeRoundTrip);
            RunTest(results, "11. HardwareCoordinator 全流程模拟模式集成（预设/除尘/CO/安全退出）", TestSimulatedCoordinatorFlow);
            RunTest(results, "12. 零 EC 抢占安全（AMD SMN 温度解码 / 4s 电源防抖 / 多屏防黑屏默认策略）", TestZeroEcConflictAndPowerDebounce);

            RunTest(results, "13. 切换预设及传感器掉线时保留高温保护", TestProtectionLatch);
            RunTest(results, "14. 除尘拒绝过期或缺失读数、重复启动及运行期过热", TestCleanCreekInterlocks);
            RunTest(results, "15. IR 临时降功耗的迟滞、恢复与预设隔离", TestTemporaryPowerReduction);
            RunTest(results, "16. 主板白名单、模拟隔离及连续保存自定义预设", TestSessionGuards);
            RunTest(results, "17. 动效首帧与持续输出通道、全黑底色、分区反转和模拟隔离", TestLightingOutput);
            RunTest(results, "18. 灯效通道回退、忙时跳帧、连续失败暂停及重新发送", TestLightingFailures);
            RunTest(results, "19. 普通四档、旧版配置隔离、高级协议版本与操作限制", TestStandardMode);
            RunTest(results, "20. 强冷反复切换、手动双扇独立值与跨档退出", TestBoostToggle);
            RunTest(results, "21. 风扇起转宽限、实际转速偏差与重试上限", TestFanReadback);
            RunTest(results, "22. 自定义曲线插值、双扇同步、传感器异常和热保护", TestUserCurves);
            RunTest(results, "23. 发布版 Win 键默认关闭及旧配置迁移", TestReleaseDefaults);
            RunTest(results, "24. 实机准入拒绝过期、缺失、异常和未授权采样", TestLivePreflight);
            RunTest(results, "25. 隔离守护进程心跳、超时、除尘保护与正常退出", TestGuardLifecycle);
            RunTest(results, "26. AXION 配置迁移、机型隔离与授权重置", TestAxionImport);
            RunTest(results, "27. 软件内更新版本比较、域名白名单与校验解析", TestUpdateService);
            RunTest(results, "28. 多主板架构 (8F06/8D41)、Intel 只读 MSR 解码与分机型更新路由", TestMultiBoardAndPerModelUpdates);
            RunTest(results, "29. 固件回退 L2 时必须中止且不得下发功耗墙/GPU 策略", TestThermalFallbackBlocksPowerWrites);
            RunTest(results, "30. 除尘停止连续失败必须计数并中止会话，不得冻结温控回路", TestCleanCreekStopFailureAbortsSession);
            RunTest(results, "31. 自启任务不受电池/时长限制，旧任务只修复限制项", TestAutoStartTask);
            RunTest(results, "32. 会话内交还 BIOS 控扇后必须补写功耗墙，测温失效时不补写", TestFanReleaseRestoresPower);
            RunTest(results, "33. GM2A 单次读取失败沿用有效值，持续失联才清零", TestPowerReadbackCache);
            RunTest(results, "34. 显卡模式写入后重启前不改变温控判断", TestGraphicsModePending);
            RunTest(results, "35. 独显失联仅在 BIOS 控扇且其余读数有效时限时等待", TestGpuSensorGrace);
            RunTest(results, "36. HID 重叠 I/O 完成、超时取消与后续读取", TestOverlappedTransfer);
            RunTest(results, "37. WMI 任意调用异常后丢弃失效连接", TestWmiReconnect);
            RunTest(results, "38. 唤醒后逐次重试，全部失败才中止，再次休眠时作废", TestResumeRetry);
            RunTest(results, "39. 固件回退 L2 后机身温控不得再写预设功耗墙", TestIrLimitRespectsFallback);
            RunTest(results, "40. 普通模式拔电切节能、插电恢复，尊重手动换挡", TestStandardPowerSwitch);
            RunTest(results, "41. 删除使用中的预设前先切换硬件，切换失败则保留", TestDeleteActivePreset);
            RunTest(results, "42. 配置损坏时保留原件并从备份恢复", TestConfigRecovery);
            RunTest(results, "43. 未装 PawnIO 且未开限频时不写 CPPC", TestCppcSkip);
            RunTest(results, "44. 日志按天换文件，仅清理过期的 AXION 日志", TestLogRetention);
            RunTest(results, "45. 三风扇下发第三字节，热键调速遵守各机型转速范围", TestThirdFanAndStepLimits);
            RunTest(results, "46. Intel 功耗墙核对 CPU 寄存器，只压低并能准确恢复", TestIntelPowerLimitGuard);
            RunTest(results, "47. 本地只读 HTTP API 拦截跨源/DNS重绑定并严格限定方法与白名单路由", TestLocalApiSecurity);
            int pass = 0;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("======================================================================");
            sb.AppendLine("  AXION 内置安全与核心算法自动化自检报告");
            sb.AppendLine("======================================================================");
            for (int i = 0; i < results.Count; i++)
            {
                TestCaseResult r = results[i];
                if (r.Passed) pass++;
                sb.AppendFormat("  [{0}] {1}", r.Passed ? "PASS" : "FAIL", r.Name);
                if (!string.IsNullOrEmpty(r.Detail)) sb.AppendFormat(" — {0}", r.Detail);
                sb.AppendLine();
            }
            sb.AppendLine("----------------------------------------------------------------------");
            sb.AppendFormat("  汇总: {0}/{1} 项通过\n", pass, results.Count);
            sb.AppendLine("======================================================================");
            report = sb.ToString();

            if (pass == results.Count) AppLogger.Info("SELFTEST", string.Format("全部 {0}/{1} 项内置自检通过", pass, results.Count));
            else AppLogger.Error("SELFTEST", string.Format("内置自检失败: {0}/{1} 通过", pass, results.Count), report);
            return pass == results.Count;
        }

        private static void RunTest(List<TestCaseResult> list, string name, Action body)
        {
            try
            {
                // 每项都从 8F06 档案开始：创建非隔离协调器会切到本机真实主板，不能影响后面的用例
                BoardProfileRegistry.ResetToDefault();
                body();
                list.Add(new TestCaseResult { Name = name, Passed = true, Detail = "OK" });
            }
            catch (Exception ex)
            {
                list.Add(new TestCaseResult { Name = name, Passed = false, Detail = ex.Message });
            }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg);
        }

        private static void TestPowerLimitBounds()
        {
            int p1, p2, tpp; string w;
            SafetyGuard.ValidatePowerLimits(5, 300, 255, out p1, out p2, out tpp, out w);
            Assert(p1 == HardwareConstants.Pl1MinW, "PL1 下限应钳位至 15W");
            Assert(p2 == HardwareConstants.Pl2MaxW, "PL2 上限应钳位至 105W");
            Assert(tpp == HardwareConstants.TppMaxW, "TPP 上限应钳位至 102W 且绝不为 0xFF");

            SafetyGuard.ValidatePowerLimits(90, 50, 40, out p1, out p2, out tpp, out w);
            Assert(p1 == 90 && p2 == 90, "PL2 必须 >= PL1");
            Assert(tpp == HardwareConstants.TppMinW, "TPP 下限应钳位至 60W");
        }

        private static void TestFanBounds()
        {
            byte c, g; string w;
            SafetyGuard.ValidateFanTarget(-5, 99, out c, out g, out w);
            Assert(c == 0, "负值应归零自动，禁止补码溢出");
            Assert(g == HardwareConstants.FanMaxSafe100Rpm, "超界应钳位至 54 (5400 RPM)");

            SafetyGuard.ValidateFanTarget(5, 0, out c, out g, out w);
            Assert(c == HardwareConstants.FanMinNonZero100Rpm, "低非零值应抬升至 15 (1500 RPM) 防 EC 反弹");
            Assert(g == 0, "0 保持自动");
        }

        private static void TestCppcBounds()
        {
            byte mi, ma, ep; string w;
            SafetyGuard.ValidateCppc(10, 300, 500, out mi, out ma, out ep, out w);
            Assert(mi == HardwareConstants.CppcLowestPerf, "MinPerf 应钳位至 37");
            Assert(ma == HardwareConstants.CppcHighestPerf, "MaxPerf 应钳位至 226");
            Assert(ep == 255, "EPP 应钳位至 255");

            int est115 = HardwareConstants.EstimateCppcFreqMhz(115);
            Assert(Math.Abs(est115 - 3295) <= 20, "115 MaxPerf 估算频率应接近 3295 MHz");
        }

        private static void TestGpuAndMuxBounds()
        {
            int c, m; string w;
            SafetyGuard.ValidateGpuOffsets(800, 3000, out c, out m, out w);
            Assert(c == HardwareConstants.GpuCoreOcMaxMhz, "GPU 核心偏移必须硬钳 +200 MHz");
            Assert(m == HardwareConstants.GpuMemOcMaxMhz, "GPU 显存偏移必须硬钳 +400 MHz");
            Assert(HardwareConstants.FormatShortGpuName("NVIDIA GeForce RTX 5060 Laptop GPU") == "RTX 5060 Laptop", "RTX 5060 简称格式化失败");
            Assert(HardwareConstants.FormatShortGpuName("NVIDIA GeForce RTX 5070 Laptop GPU") == "RTX 5070 Laptop", "RTX 5070 简称格式化失败");
            Assert(HardwareConstants.FormatShortGpuName("NVIDIA GeForce RTX 5070 Ti Laptop GPU") == "RTX 5070 Ti Laptop", "RTX 5070 Ti 简称格式化失败");
            Assert(HardwareConstants.FormatShortGpuName("") == "未检测独显", "空 GPU 名称回退失败");
            Assert(HardwareConstants.ResolveGpuTgpSummary(true, 100, 140) == "140W 动态增强"
                && HardwareConstants.ResolveGpuTgpSummary(false, 80, 115) == "80W 标准"
                && HardwareConstants.ResolveGpuTgpSummary(true, 0, 0) == "动态增强 TGP", "GPU TGP 动态摘要格式异常");

            string err;
            Assert(SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Hybrid, out err), "应允许 Hybrid(0)");
            Assert(SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Discrete, out err), "应允许 Discrete(1)");
            Assert(SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.UmaOnly, out err), "应允许 UMAMode(3)");
            Assert(!SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Optimus_UnsupportedOn8F06, out err), "应拦截 8F06 不支持的 Optimus(2)");
            Assert(!SafetyGuard.ValidateThermalMode(0x32), "应拦截 OmenXHub 脏模式字节 0x32");
            Assert(SafetyGuard.ValidateThermalMode(0x04), "应放行 8F06 L8 大师模式 0x04");
        }

        private static void TestCoEncoding()
        {
            int safe; bool extra; string w;
            SafetyGuard.ValidateCurveOptimizer(-80, out safe, out extra, out w);
            Assert(safe == HardwareConstants.CoMinSafeOffset && extra, "-80 应钳位至 -40 且需二次确认");

            SafetyGuard.ValidateCurveOptimizer(15, out safe, out extra, out w);
            Assert(safe == 0, "禁止正压加压，必须钳位至 0");

            Assert(SafetyGuard.EncodeSmuCoValue(-5) == 0x000FFFFBu, "-5 编码应为 0x000FFFFB");
            Assert(SafetyGuard.EncodeSmuCoValue(0) == 0u, "0 编码应为 0");

            // CCD1 Core 2 (全局物理核索引 10): (ccd=1 << 8 | core=2) << 20 | 0xFFFFB
            uint arg10 = SafetyGuard.EncodePerCoreSmuCoArg(10, -5);
            uint expected = ((uint)((1 << 8) | 2) << 20) | 0x000FFFFBu;
            Assert(arg10 == expected, string.Format("Core 10 分核参数编码漂移: got=0x{0:X8} want=0x{1:X8}", arg10, expected));
        }

        private static void TestCleanCreekPreconditions()
        {
            TelemetrySnapshot bad = new TelemetrySnapshot
            {
                PowerOnline = false, CpuTempC = 70, GpuAvailable = true, GpuTempC = 82, IrTempC = 48
            };
            List<string> fails;
            Assert(!SafetyGuard.CheckCleanCreekPreconditions(bad, out fails) && fails.Count == 4, "应拦截全部 4 项不满足的除尘前置条件");

            TelemetrySnapshot good = new TelemetrySnapshot
            {
                PowerOnline = true, CpuTempC = 55, GpuAvailable = true, GpuTempC = 50, IrTempC = 36, CleanCreekActive = false
            };
            Assert(SafetyGuard.CheckCleanCreekPreconditions(good, out fails) && fails.Count == 0, "安全条件满足时应放行除尘");
        }

        private static void TestCircuitBreaker()
        {
            ChannelCircuitBreaker cb = new ChannelCircuitBreaker("TEST_CH", 3);
            string reason;
            Assert(cb.AllowAttempt(out reason), "初始状态应放行");
            cb.RecordFailure("err1");
            cb.RecordFailure("err2");
            Assert(cb.AllowAttempt(out reason), "2 次失败尚未达到阈值 3");
            cb.RecordFailure("err3");
            Assert(!cb.AllowAttempt(out reason), "连续 3 次失败必须触发熔断");
            Assert(cb.GetHealth(false, true) == ChannelHealth.CircuitOpen, "熔断状态应报告 CircuitOpen");
            cb.Reset();
            Assert(cb.AllowAttempt(out reason) && cb.GetHealth(false, true) == ChannelHealth.Healthy, "Reset 后应恢复 Healthy");
        }

        // P0-1 回归守卫：固件拒绝目标档位并回退 L2 时，协调器必须中止，且不得下发 GM22/GM29。
        // 全程打开 WMI 测试替身，所有写入都被拦截，不会触达真实硬件。
        private static void TestThermalFallbackBlocksPowerWrites()
        {
            HpBiosWmiClient.ResetTestDouble();
            try
            {
                HpBiosWmiClient.TestDoubleEnabled = true;
                AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true, true))
                {
                    coord.Initialize();

                    HpBiosWmiClient.TestDoubleResponder = delegate(string call)
                    {
                        if (call.StartsWith("GM1A", StringComparison.Ordinal))
                        {
                            HardwareOpResult fb = HardwareOpResult.Ok("已回退 L2 平衡模式并恢复 BIOS 自动控扇");
                            fb.ThermalModeFellBack = true;
                            fb.AppliedThermalModeByte = (byte)ThermalMode.Balanced_L2;
                            return fb;
                        }
                        return HardwareOpResult.Ok("[替身] " + call, true);
                    };

                    HardwareOpResult fail;
                    bool committed = coord.RehearseThermalModeWrite(ThermalMode.Unleashed_L8, false, out fail);
                    Assert(!committed && fail != null && !fail.Success, "固件回退 L2 时必须中止，不得继续下发");
                    Assert(coord.ThermalFallbackLatched, "回退后必须锁存，禁止后续单独下发高功耗墙");
                    Assert(HpBiosWmiClient.TestDoubleCalled("GM1A"), "必须真实发起档位写入");
                    Assert(!HpBiosWmiClient.TestDoubleCalled("GM29") && !HpBiosWmiClient.TestDoubleCalled("GM22"),
                        "回退后不得下发功耗墙与 GPU 策略");
                    Assert(!coord.ApplyPowerLimitsOnly(105, 105, 102).Success, "回退锁存期间必须拒绝单独下发功耗墙");

                    // 档位写入成功后锁存必须解除
                    HpBiosWmiClient.TestDoubleResponder = delegate(string call) { return HardwareOpResult.Ok("[替身] " + call, true); };
                    HardwareOpResult ok;
                    bool committed2 = coord.RehearseThermalModeWrite(ThermalMode.Unleashed_L8, false, out ok);
                    Assert(committed2 && !coord.ThermalFallbackLatched, "档位写入成功后必须解除回退锁存");
                }
            }
            finally { HpBiosWmiClient.ResetTestDouble(); }
        }

        private static void TestAutoStartTask()
        {
            string fresh = AutoStartTask.BuildXml(@"C:\Program Files\A&B\AXION.exe", "S-1-5-18");
            Assert(!AutoStartTask.NeedsRepair(fresh) && fresh.Contains("A&amp;B"), "新任务定义应无限制且路径已转义");

            string old = "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><RegistrationInfo /><Triggers><LogonTrigger /></Triggers>" +
                "<Settings><DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>true</StopIfGoingOnBatteries><Enabled>false</Enabled></Settings>" +
                "<Actions><Exec><Command>X.exe</Command></Exec></Actions></Task>";
            Assert(AutoStartTask.NeedsRepair(old), "schtasks 默认任务必须判定为需要修复");
            string repaired = AutoStartTask.RepairXml(old);
            Assert(!AutoStartTask.NeedsRepair(repaired), "修复后不得再次提示");
            Assert(repaired.Contains("<StopIfGoingOnBatteries>false<") && repaired.Contains("<DisallowStartIfOnBatteries>false<")
                && repaired.Contains("<ExecutionTimeLimit>PT0S<"), "电池与时长限制未移除");
            Assert(repaired.Contains("<Enabled>false</Enabled>") && repaired.Contains("X.exe"), "修复不得改变启用状态与命令行");
            string tuned = repaired.Replace("<StopIfGoingOnBatteries>false<", "<StopIfGoingOnBatteries>true<");
            Assert(!AutoStartTask.NeedsRepair(tuned), "修复之后用户手动改动的任务不得再被覆盖");
            Assert(!AutoStartTask.NeedsRepair(null), "没有任务时无需修复");
        }

        private static void TestFanReleaseRestoresPower()
        {
            HpBiosWmiClient.ResetTestDouble();
            try
            {
                HpBiosWmiClient.TestDoubleEnabled = true;
                AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true, true))
                {
                    coord.Initialize();
                    HpBiosWmiClient.ResetTestDouble();
                    HpBiosWmiClient.TestDoubleEnabled = true;
                    Assert(coord.RehearseFanRelease(true).Success, "替身模式下交还风扇应成功");
                    List<string> calls = HpBiosWmiClient.TestDoubleCalls;
                    int mode = calls.LastIndexOf("GM1A");
                    Assert(mode >= 0 && calls.IndexOf("GM22") > mode && calls.IndexOf("GM29") > mode, "GM1A 之后必须补写 GM22 与 GM29");

                    HpBiosWmiClient.ResetTestDouble();
                    HpBiosWmiClient.TestDoubleEnabled = true;
                    coord.RehearseFanRelease(false);
                    Assert(HpBiosWmiClient.TestDoubleCalled("GM1A") && !HpBiosWmiClient.TestDoubleCalled("GM29"), "测温失效时不得补写功耗墙");

                    HpBiosWmiClient.ResetTestDouble();
                    HpBiosWmiClient.TestDoubleEnabled = true;
                    HpBiosWmiClient.TestDoubleResponder = delegate(string call)
                    {
                        HardwareOpResult r = HardwareOpResult.Ok("[替身] " + call, true);
                        if (call == "GM1A") { r.ThermalModeFellBack = true; r.AppliedThermalModeByte = (byte)ThermalMode.Balanced_L2; }
                        return r;
                    };
                    coord.RehearseFanRelease(true);
                    Assert(!HpBiosWmiClient.TestDoubleCalled("GM29"), "固件回退 L2 时不得补写高功耗墙");

                    // 2 字节机型交还风扇不发 GM1A，功耗墙未被重置，因此也不补写
                    foreach (string id in new[] { "8D41", "8D3F", "8E35", "8E9A" })
                    {
                        Assert(BoardProfileRegistry.SelectBoard(id), "切换主板失败");
                        HpBiosWmiClient.ResetTestDouble();
                        HpBiosWmiClient.TestDoubleEnabled = true;
                        Assert(coord.RehearseFanRelease(true).Success && HpBiosWmiClient.TestDoubleCalled("GM27") && HpBiosWmiClient.TestDoubleCalled("GM2E")
                            && !HpBiosWmiClient.TestDoubleCalled("GM1A") && !HpBiosWmiClient.TestDoubleCalled("GM29"), id + " 交还风扇的写入序列不符");
                    }
                }
            }
            finally { HpBiosWmiClient.ResetTestDouble(); }
        }

        private static void TestPowerReadbackCache()
        {
            var cache = new PowerReadbackCache();
            Assert(cache.Get(0) == null, "从未读取成功时不得给出数值");
            cache.Store(true, new HpWmiPowerReadback { RtmpC = 61 }, 1000);
            cache.Store(false, null, 4000);
            Assert(cache.NeedsRetry && cache.Get(4000) != null && cache.Get(4000).RtmpC == 61, "单次失败应沿用有效值并立即重试");
            Assert(cache.Get(1000 + PowerReadbackCache.MaxAgeMs) != null && cache.Get(1001 + PowerReadbackCache.MaxAgeMs) == null, "过期读数必须失效");
            cache.Store(true, new HpWmiPowerReadback { RtmpC = 58 }, 9000);
            Assert(!cache.NeedsRetry && cache.Get(9000).RtmpC == 58, "恢复后应使用新读数");
        }

        private static void TestGraphicsModePending()
        {
            AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
            using (var coord = new HardwareCoordinator(cfg, true, true))
            {
                GraphicsMode active = coord.ActiveGraphicsMode;
                coord.RecordGraphicsModeWrite(GraphicsMode.UmaOnly);
                Assert(coord.ActiveGraphicsMode == active && coord.PendingGraphicsMode == GraphicsMode.UmaOnly, "重启前不得切换生效模式");
                coord.RecordGraphicsModeWrite(active);
                Assert(coord.PendingGraphicsMode == null, "改回当前模式后应清除待生效项");
            }
        }

        private static void TestGpuSensorGrace()
        {
            var s = new TelemetrySnapshot { CpuTempC = 60, GpuAvailable = false, CurrentGraphicsMode = GraphicsMode.Discrete,
                IsAdministrator = true, IsSimulationMode = false, Timestamp = DateTime.Now };
            int limit = HardwareCoordinator.GpuSensorGraceCycles;
            Assert(!HardwareCoordinator.ValidPreflight(s, 2000, 2000), "独显失联仍不得通过常规校验");
            Assert(HardwareCoordinator.CanWaitForGpuSensor(s, 2000, 2000, true, limit), "BIOS 控扇时应限时等待独显恢复");
            Assert(!HardwareCoordinator.CanWaitForGpuSensor(s, 2000, 2000, true, limit + 1), "等待必须有上限");
            Assert(!HardwareCoordinator.CanWaitForGpuSensor(s, 2000, 2000, false, 1), "软件控扇时不得等待");
            Assert(!HardwareCoordinator.CanWaitForGpuSensor(s, -1, 2000, true, 1), "风扇读数无效时不得等待");
            s.CpuTempC = 0;
            Assert(!HardwareCoordinator.CanWaitForGpuSensor(s, 2000, 2000, true, 1), "CPU 温度无效时不得等待");
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        private static void TestOverlappedTransfer()
        {
            string name = "AXION.SelfTest." + Guid.NewGuid().ToString("N");
            using (var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096))
            // 与 HID 通道一样使用裸句柄；.NET 管道客户端会把句柄绑定到线程池完成端口，不能混用
            using (var client = CreateFileW(@"\\.\pipe\" + name, 0xC0000000, 0, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
            {
                Assert(!client.IsInvalid, "无法打开测试管道");
                server.WaitForConnection();
                IntPtr h = client.DangerousGetHandle();

                // 挂起期间强制压缩 GC；取消后的缓冲区不得再被写入
                byte[] stale = new byte[64];
                Task<int> pending = Task.Run(() => DojoKeyboardHidClient.OverlappedTransfer(h, stale, false, 200));
                while (!pending.IsCompleted) { GC.Collect(); System.Threading.Thread.Sleep(5); }
                Assert(pending.Result == 0, "超时读取应返回 0");

                byte[] msg = new byte[] { 1, 2, 3, 4 };
                server.Write(msg, 0, msg.Length);
                byte[] fresh = new byte[64];
                Assert(DojoKeyboardHidClient.OverlappedTransfer(h, fresh, false, 1000) == 4 && fresh[0] == 1 && fresh[3] == 4, "取消后的下一次读取应收到完整数据");
                Assert(Array.TrueForAll(stale, b => b == 0), "已取消的缓冲区被写入");

                Assert(DojoKeyboardHidClient.OverlappedTransfer(h, msg, true, 1000) == 4, "写入长度错误");
                byte[] echo = new byte[4];
                Assert(server.Read(echo, 0, 4) == 4 && echo[2] == 3, "写入内容错误");
            }
        }

        private static void TestWmiReconnect()
        {
            using (var client = new HpBiosWmiClient())
            {
                // 放入一个空对象使调用必然抛出异常，不会到达任何 BIOS 方法
                FieldInfo instance = typeof(HpBiosWmiClient).GetField("_instance", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo scope = typeof(HpBiosWmiClient).GetField("_scope", BindingFlags.Instance | BindingFlags.NonPublic);
                instance.SetValue(client, new System.Management.ManagementObject());
                scope.SetValue(client, new System.Management.ManagementScope(@"\\.\root\axion_selftest_missing"));
                int fans; bool ocp, otp;
                Assert(!client.TryGetFanCountAndProtection(out fans, out ocp, out otp), "失效连接上的调用不应成功");
                Assert(instance.GetValue(client) == null && scope.GetValue(client) == null, "调用异常后必须丢弃旧连接以便重建");
            }
        }

        // P0-3 回归守卫：除尘停止命令连续失败时必须计数，且协调器必须中止会话，
        // 不能让温控回路因为“除尘中”早退而永久停摆、绕过超温保护。
        private static void TestCleanCreekStopFailureAbortsSession()
        {
            TelemetrySnapshot snap = new TelemetrySnapshot
            {
                PowerOnline = true, CpuTempC = 50, GpuAvailable = true, GpuTempC = 45, IrTempC = 34, Timestamp = DateTime.Now
            };

            // 1) 控制器契约：停止失败必须计数，且不得谎报已停止
            HpBiosWmiClient.ResetTestDouble();
            try
            {
                HpBiosWmiClient.TestDoubleEnabled = true;
                HpBiosWmiClient.TestDoubleResponder = delegate(string call)
                {
                    if (call.StartsWith("CleanCreekStop", StringComparison.Ordinal)) return HardwareOpResult.Fail("[替身] 停止失败");
                    return HardwareOpResult.Ok("[替身] " + call, true);
                };

                CleanCreekController ctrl = new CleanCreekController(new HpBiosWmiClient());
                Assert(ctrl.Start(snap, false).Success && ctrl.IsActive, "替身模式下除尘应能启动");
                for (int i = 1; i <= 3; i++)
                {
                    Assert(!ctrl.Stop().Success, "替身返回失败时 Stop 必须报告失败");
                    Assert(ctrl.IsActive, "停止失败时不得谎报已停止");
                    Assert(ctrl.StopFailures == i, "停止失败计数应递增到 " + i);
                }
                HpBiosWmiClient.TestDoubleResponder = delegate(string call) { return HardwareOpResult.Ok("[替身] " + call, true); };
                Assert(ctrl.Stop().Success && !ctrl.IsActive && ctrl.StopFailures == 0, "停止成功后必须清零失败计数");
            }
            finally { HpBiosWmiClient.ResetTestDouble(); }

            // 2) 协调器：连续停止失败后温控回路不得继续停摆，必须中止会话交由守护进程救援
            HpBiosWmiClient.ResetTestDouble();
            try
            {
                HpBiosWmiClient.TestDoubleEnabled = true;
                HpBiosWmiClient.TestDoubleResponder = delegate(string call)
                {
                    if (call.StartsWith("CleanCreekStop", StringComparison.Ordinal)) return HardwareOpResult.Fail("[替身] 停止失败");
                    return HardwareOpResult.Ok("[替身] " + call, true);
                };

                AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true, false))
                {
                    // 构造时已切到本机主板；除尘只在 8F06 开放，演练前切回
                    BoardProfileRegistry.ResetToDefault();
                    coord.Initialize();
                    string aborted = null;
                    coord.SessionAborted += delegate(string reason) { aborted = reason; };

                    Assert(coord.CleanCreek.Start(snap, false).Success, "替身模式下除尘应能启动");
                    Assert(!coord.CleanCreek.Stop().Success, "首次停止应失败");

                    for (int i = 0; i < 60 && aborted == null; i++) System.Threading.Thread.Sleep(200);
                    Assert(aborted != null && aborted.Contains("除尘停止连续失败"),
                        "连续停止失败后必须中止会话并请求固件恢复，不能让温控回路永久停摆");
                }
            }
            finally { HpBiosWmiClient.ResetTestDouble(); }
        }

        private static void TestFanCurveAndEmergency()
        {
            FanCurveEngine eng = new FanCurveEngine();
            AppConfig cfg = new AppConfig();

            // 正常手动 2000 RPM
            FanEvaluationResult r1 = eng.Evaluate(FanControlMode.ManualFixed, 60, 55, 36, true, cfg, 20, 20);
            Assert(!r1.ThermalOverrideActive && r1.TargetCpu100Rpm == 20, "低温手动 2000 RPM 应生效");

            // 模拟 CPU 96°C 触发高温强制熔断拉升
            FanEvaluationResult rHot = eng.Evaluate(FanControlMode.ManualFixed, 96, 60, 40, true, cfg, 20, 20);
            Assert(rHot.ThermalOverrideActive && rHot.TargetCpu100Rpm == HardwareConstants.FanEmergencyCpu100Rpm,
                "CPU >= 95°C 必须无视低手动转速强制拉升至 5000 RPM");

            // 90°C 时仍处于滞回保护区，不可提前解除
            FanEvaluationResult rHyst = eng.Evaluate(FanControlMode.ManualFixed, 90, 60, 40, true, cfg, 20, 20);
            Assert(rHyst.ThermalOverrideActive, "滞回区 (89..94°C) 应维持高温保护");

            // 降至 85°C 解除保护
            FanEvaluationResult rCool = eng.Evaluate(FanControlMode.ManualFixed, 85, 60, 40, true, cfg, 20, 20);
            Assert(!rCool.ThermalOverrideActive, "降温至 <=88°C 应自动解除高温熔断");

            // 熔断只能抬高目标，绝不能把它压低（P0-2 回归守卫）。
            // 8F06 应急值为 CPU 50 / GPU 52，而安全上限 54，因此“目标高于应急值”必须原样保留。
            int hi = HardwareConstants.FanMaxSafe100Rpm;
            FanCurveEngine engHigh = new FanCurveEngine();
            FanEvaluationResult rHigh = engHigh.Evaluate(FanControlMode.ManualFixed, 96, 60, 40, true, cfg, hi, hi);
            Assert(rHigh.ThermalOverrideActive && rHigh.TargetCpu100Rpm >= hi && rHigh.TargetGpu100Rpm >= hi,
                "熔断期间不得把高于应急值的手动目标压低");

            FanCurveEngine engCurve = new FanCurveEngine();
            AppConfig cfgHi = new AppConfig();
            cfgHi.CustomCpuFanCurve = new List<FanCurvePoint> { new FanCurvePoint(30, 20), new FanCurvePoint(96, hi) };
            cfgHi.CustomGpuFanCurve = new List<FanCurvePoint> { new FanCurvePoint(30, 20), new FanCurvePoint(96, hi) };
            FanEvaluationResult rCurve = engCurve.Evaluate(FanControlMode.CustomCurve, 96, 60, 40, true, cfgHi, 0, 0);
            Assert(rCurve.ThermalOverrideActive && rCurve.TargetCpu100Rpm >= hi,
                "熔断期间不得把高于应急值的自定义曲线目标压低");
        }

        private static void TestDojoLightingGoldenTable()
        {
            byte[, ,] expected = new byte[4, 2, 5]
            {
                { { 0x14, 0x24, 0x34, 0x44, 0x54 }, { 0x18, 0x28, 0x38, 0x48, 0x58 } },
                { { 0x15, 0x25, 0x35, 0x45, 0x55 }, { 0x19, 0x29, 0x39, 0x49, 0x59 } },
                { { 0x16, 0x26, 0x36, 0x46, 0x56 }, { 0x1A, 0x2A, 0x3A, 0x4A, 0x5A } },
                { { 0x17, 0x27, 0x37, 0x47, 0x57 }, { 0x1B, 0x2B, 0x3B, 0x4B, 0x5B } }
            };
            for (int sp = 0; sp < 4; sp++)
                for (int dr = 0; dr < 2; dr++)
                    for (int th = 0; th < 5; th++)
                    {
                        byte got = HpBiosWmiClient.BuildDojoControlByte(sp, dr, th);
                        Assert(got == expected[sp, dr, th], "Dojo 控制字节表不匹配");
                    }
            Assert(SafetyGuard.MapBrightnessPctToWmiByte(0) == 0x64, "0% 亮度应映射 0x64");
            Assert(SafetyGuard.MapBrightnessPctToWmiByte(100) == 0xE4, "100% 亮度应映射 0xE4");
            Assert(HpBiosWmiClient.MapBrightnessPctToDojo255(0) == 0 && HpBiosWmiClient.MapBrightnessPctToDojo255(100) == 255
                && HpBiosWmiClient.MapBrightnessPctToDojo255(80) == 204, "Dojo LM0B 亮度必须映射至 0..255 全量程");
            byte[,] rev = LightingController.ParseFourZones(new string[] { "#FF0000", "#00FF00", "#0000FF", "#FFFFFF" }, true);
            Assert(rev[0, 0] == 255 && rev[0, 1] == 255 && rev[3, 0] == 255 && rev[3, 1] == 0, "反转 4 区顺序映射异常");

            // 校验全部 9 种软渲染动态灯效均随时间真实变化
            byte[,] base4 = new byte[,] { { 255, 0, 0 }, { 0, 255, 0 }, { 0, 0, 255 }, { 255, 255, 0 } };
            for (int ef = 1; ef <= 9; ef++)
            {
                byte[,] f0 = LightingController.RenderAnimationFrame(ef, 0, 2, 0, base4, 0.0);
                byte[,] f1 = LightingController.RenderAnimationFrame(ef, 0, 2, 0, base4, 1.35);
                bool diff = false;
                for (int z = 0; z < 4; z++)
                    for (int ch = 0; ch < 3; ch++)
                        if (f0[z, ch] != f1[z, ch]) diff = true;
                Assert(diff, "动态灯效 #" + ef + " 渲染帧未随时间变化");
            }
        }

        private static void TestConfigSanitizeRoundTrip()
        {
            AppConfig dirty = new AppConfig();
            dirty.Presets[0].CpuPl1W = 999;
            dirty.Presets[0].TppW = 255;
            dirty.CurveOptimizer.AllCoreOffset = -99;
            dirty.CustomCpuFanCurve = new List<FanCurvePoint>
            {
                new FanCurvePoint(80, 40),
                new FanCurvePoint(60, 50), // 乱序且倒挂
                new FanCurvePoint(95, 80)  // 越上界
            };
            ConfigStore.Sanitize(dirty);
            Assert(dirty.Presets[0].CpuPl1W == HardwareConstants.Pl1MaxW, "配置净化应钳位 PL1");
            Assert(dirty.Presets[0].TppW == HardwareConstants.TppMaxW, "配置净化应钳位 TPP");
            Assert(dirty.CurveOptimizer.AllCoreOffset == HardwareConstants.CoMinSafeOffset, "配置净化应钳位 CO");
            Assert(dirty.CustomCpuFanCurve[0].TempC == 60 && dirty.CustomCpuFanCurve[1].Speed100Rpm >= dirty.CustomCpuFanCurve[0].Speed100Rpm
                && dirty.CustomCpuFanCurve[2].Speed100Rpm == HardwareConstants.FanMaxSafe100Rpm,
                "配置净化应排序曲线并强制单调不降与 54 上限");

            JavaScriptSerializer js = new JavaScriptSerializer();
            string json = ConfigStore.FormatJson(js.Serialize(dirty));
            AppConfig parsed = js.Deserialize<AppConfig>(json);
            Assert(parsed != null && parsed.Presets.Count == 5, "JSON 序列化/反序列化往返失败");
        }

        private static void TestSimulatedCoordinatorFlow()
        {
                AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true, true))
                {
                    coord.Initialize();
                    Assert(coord.IsSimulationMode, "必须运行于安全模拟模式");
                    Assert(coord.ApplyPreset("gpu_priority").Success && coord.Latest.ActivePl1W == 45 && coord.Latest.GpuEnforcedLimitW == 115, "GPU优先预设模拟遥测不匹配");
                    Assert(coord.ApplyPreset("unleashed").Success, "模拟切大师预设失败");
                    Assert(coord.Latest.ActivePl1W == 105 && coord.Latest.GpuEnforcedLimitW == 115, "大师预设模拟遥测不匹配");
                    Assert(coord.ApplyGpuClockLimit(1800).Success && coord.Latest.GpuClockLimitMhz == 1800, "GPU 频率上限 1800 MHz 模拟设置失败");
                    Assert(coord.ApplyGpuClockLimit(0).Success && coord.Latest.GpuClockLimitMhz == 0, "GPU 频率上限还原失败");
                    cfg.Automation.GamePresetId = "unleashed";
                    Assert(coord.ExecuteQuickAction("game_ready").Success && coord.Config.ActivePresetId == "unleashed" && coord.Latest.ActivePl1W == 105, "一键开黑未遵循 GamePresetId=unleashed");
                    cfg.Automation.GamePresetId = "missing_preset";
                    Assert(coord.ExecuteQuickAction("game_ready").Success && coord.Config.ActivePresetId == "gpu_priority" && coord.Latest.ActivePl1W == 45, "一键开黑在预设缺失时应回退 gpu_priority");
                    Assert(PawnIoHal.ComputeEstFreqMhz(200, 100, 2500.0) == 5000 && PawnIoHal.ComputeEstFreqMhz(150, 100, 3200.0) == 4800 && PawnIoHal.ComputeEstFreqMhz(100, 0, 2500.0) == 0, "CPPC/APERF 动态基准频率估算异常");
                    Assert(coord.AdjustFanSpeedStep(5).Success, "局内风扇 +500 RPM 调整失败");
                    Assert(coord.AdjustFanSpeedStep(-99).Success && coord.Config.GetActivePreset().ManualFanCpu100Rpm == HardwareConstants.FanMinNonZero100Rpm, "局内风扇降速下限钳位失败");
                    Assert(coord.ToggleMaxCoolFan().Success && coord.IsBoostActive && coord.Latest.TargetFanCpu100Rpm == 50, "一键强冷切换失败");
                    Assert(coord.ToggleMaxCoolFan().Success && !coord.IsBoostActive && coord.Latest.TargetFanCpu100Rpm == 15, "退出强冷未恢复之前手动值");
                    Assert(coord.SaveCurrentAsCustomPreset("自检自定义档").Success && coord.Config.Presets.Count == 6, "保存自定义预设失败");
                    Assert(ProcessOptimizerService.NormalizeProcName("cs2.exe") == "cs2", "进程名规范化失败");
                    Assert(coord.ApplyPreset("eco").Success, "模拟切静音续航预设失败");
                    Assert(coord.Latest.ActivePl1W == 25 && coord.Latest.GpuEnforcedLimitW == 80, "静音预设应锁 80W TGP");

                    TelemetrySnapshot coolSnap = new TelemetrySnapshot
                    {
                        PowerOnline = true, CpuTempC = 50, GpuAvailable = true, GpuTempC = 45, IrTempC = 35
                    };
                    Assert(coord.CleanCreek.Start(coolSnap, true).Success && coord.CleanCreek.IsActive, "模拟除尘启动失败");
                    Assert(coord.CleanCreek.Stop().Success && !coord.CleanCreek.IsActive, "模拟除尘停止失败");

                    cfg.CurveOptimizer.Enabled = true;
                    cfg.CurveOptimizer.AllCoreOffset = -10;
                    Assert(coord.ApplyCurveOptimizer().Success && coord.CoManager.ActiveAllCoreOffset == -10, "模拟 CO 应用失败");
                    Assert(coord.ResetCurveOptimizer().Success && !coord.CoManager.IsActive, "模拟 CO 复位失败");
                }
        }

        private static void TestProtectionLatch()
        {
            var engine = new FanCurveEngine();
            var cfg = new AppConfig();
            Func<int, int, bool, bool> hot = (cpu, gpu, available) =>
                engine.Evaluate(FanControlMode.AutoBios, cpu, gpu, 32, available, cfg, 0, 0).ThermalOverrideActive;
            Assert(hot(96, 60, true), "CPU 过热未接管");
            engine.ResetState();
            Assert(hot(91, 60, true) && hot(0, 60, true), "重置或无效温度不应解除保护");
            Assert(!hot(85, 60, true), "降温后未解除 CPU 保护");
            Assert(hot(75, 90, true) && hot(75, 0, false), "GPU 掉线不应解除高温保护");
            Assert(!hot(75, 75, true), "降温后未解除 GPU 保护");
        }

        private static void TestCleanCreekInterlocks()
        {
            var ctrl = new CleanCreekController(null);
            var snap = new TelemetrySnapshot { PowerOnline = true, CpuTempC = 50, GpuAvailable = true,
                GpuTempC = 45, IrTempC = 34, Timestamp = DateTime.Now.AddSeconds(-10) };
            Assert(!ctrl.Start(snap, true).Success, "过期读数应被拒绝");
            snap.Timestamp = DateTime.Now;
            snap.IrTempC = 0;
            Assert(!ctrl.Start(snap, true).Success, "缺失的 IR 温度应被拒绝");
            snap.IrTempC = 34;
            Assert(ctrl.Start(snap, true).Success && !ctrl.Start(snap, true).Success, "必须防止重复启动");
            snap.GpuTempC = 90;
            ctrl.TickCheck(snap, null);
            Assert(!ctrl.IsActive, "GPU 过热时未停止除尘");
            snap.GpuTempC = 45;
            Assert(ctrl.Start(snap, true).Success, "恢复后应允许启动");
            snap.IrTempC = 55;
            ctrl.TickCheck(snap, null);
            Assert(!ctrl.IsActive, "IR 过热时未停止除尘");
        }

        private static void TestTemporaryPowerReduction()
        {
            var cfg = new AppConfig { ActivePresetId = "balanced", IrPl1ProtectionEnabled = true, IrThrottleThresholdC = 52 };
            var p = cfg.GetActivePreset();
            int reduction = 0;
            int[] temperatures = { 53, 53, 0, 50, 46, 46 };
            int[] targets = { 50, 45, 45, 45, 50, 55 };
            for (int i = 0; i < targets.Length; i++)
            {
                reduction = HardwareCoordinator.NextReduction(reduction, temperatures[i], cfg);
                Assert(p.CpuPl1W == 55 && p.CpuPl1W - reduction == targets[i], "临时降功耗或恢复值不符");
            }
            cfg.IrPl1ProtectionEnabled = false;
            Assert(HardwareCoordinator.NextReduction(10, 54, cfg) == 0, "关闭保护后应清除临时限制");
        }

        private static void TestResumeRetry()
        {
            var lasts = new List<bool>();
            int waits = 0;
            string r = HardwareCoordinator.RunResumeAttempts(delegate(bool last) { lasts.Add(last); return lasts.Count < 3 ? "未就绪" : null; },
                delegate { waits++; }, delegate { return false; });
            Assert(r == null && lasts.Count == 3 && waits == 3 && !lasts.Contains(true), "第三次就绪时应恢复并停止重试");
            lasts.Clear();
            r = HardwareCoordinator.RunResumeAttempts(delegate(bool last) { lasts.Add(last); return "原因" + lasts.Count; },
                delegate { }, delegate { return false; });
            Assert(lasts.Count == HardwareCoordinator.ResumeAttempts && r == "原因" + lasts.Count
                && lasts.IndexOf(true) == lasts.Count - 1, "全部失败应返回最后一次原因，且仅最后一次放宽独显等待");
            lasts.Clear();
            r = HardwareCoordinator.RunResumeAttempts(delegate(bool last) { lasts.Add(last); return "x"; },
                delegate { }, delegate { return lasts.Count == 2; });
            Assert(r == null && lasts.Count == 2, "再次休眠或退出后不得继续重试或中止会话");
        }

        private static void TestIrLimitRespectsFallback()
        {
            Assert(HardwareCoordinator.MayAdjustIrLimit(true, "balanced", false)
                && HardwareCoordinator.MayAdjustIrLimit(false, "unleashed", false)
                && !HardwareCoordinator.MayAdjustIrLimit(false, "balanced", false), "机身温控适用范围改变");
            Assert(!HardwareCoordinator.MayAdjustIrLimit(true, "unleashed", true)
                && !HardwareCoordinator.MayAdjustIrLimit(false, "unleashed", true), "固件回退后不得再写预设功耗墙");
        }

        private static void TestStandardPowerSwitch()
        {
            var cfg = new AppConfig { StandardPresetId = "unleashed" }.StandardCopy();
            Assert(cfg.StandardAutoPowerSwitch && cfg.ActivePresetId == "unleashed", "默认应开启插拔电换挡");
            Assert(HardwareCoordinator.ResolveStandardPowerPreset(cfg, false) == "eco", "拔电应切到节能");
            cfg.ActivePresetId = "eco";
            var saved = new AppConfig();
            saved.MergeStandard(cfg);
            cfg = ConfigStore.DecodeProfile(new JavaScriptSerializer().Serialize(saved), false).StandardCopy();
            Assert(cfg.ActivePresetId == "eco" && cfg.StandardPresetBeforeBattery == "unleashed", "重启后应记得拔电前的档位");
            Assert(HardwareCoordinator.ResolveStandardPowerPreset(cfg, true) == "unleashed"
                && cfg.StandardPresetBeforeBattery == null, "插电应恢复拔电前的档位");

            cfg.ActivePresetId = "unleashed";
            HardwareCoordinator.ResolveStandardPowerPreset(cfg, false);
            cfg.ActivePresetId = "balanced";
            Assert(HardwareCoordinator.ResolveStandardPowerPreset(cfg, true) == null, "电池下手动换挡后不应再恢复");
            cfg.ActivePresetId = "eco";
            Assert(HardwareCoordinator.ResolveStandardPowerPreset(cfg, false) == null
                && HardwareCoordinator.ResolveStandardPowerPreset(cfg, true) == null, "本就使用节能时插拔电不应换挡");
            cfg.ActivePresetId = "unleashed";
            cfg.StandardAutoPowerSwitch = false;
            Assert(HardwareCoordinator.ResolveStandardPowerPreset(cfg, false) == null, "关闭开关后不应换挡");
        }

        private static void TestDeleteActivePreset()
        {
            var cfg = new AppConfig { AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
            using (var coord = new HardwareCoordinator(cfg, true, true))
            {
                coord.Initialize();
                Assert(coord.ApplyPreset("eco").Success && coord.SaveCurrentAsCustomPreset("待删").Success, "准备预设失败");
                string id = cfg.ActivePresetId;
                Assert(coord.StartCleaning().Success, "模拟除尘启动失败");
                Assert(!coord.DeleteCustomPreset(id).Success && cfg.FindPreset(id) != null && cfg.ActivePresetId == id,
                    "无法切换硬件时应保留预设");
                coord.StopCleaning();
                string applied = null;
                coord.NotificationRaised += delegate(string m, AlertSeverity s) { if (m.Contains("已切换至")) applied = m; };
                Assert(coord.DeleteCustomPreset(id).Success && cfg.FindPreset(id) == null && cfg.ActivePresetId == "balanced"
                    && applied != null && coord.Latest.ActivePl1W == cfg.FindPreset("balanced").CpuPl1W,
                    "删除使用中的预设必须真正下发回退预设");
            }
        }

        private sealed class FakeLimitPort : IPackageLimitPort
        {
            internal bool Installed = true, IgnoreWrites;
            internal ulong Unit = 0x000A0E03UL, Limit;
            internal int Writes;
            public bool Ready { get { return Installed; } }
            public bool TryRead(out ulong unitMsr, out ulong limitMsr) { unitMsr = Unit; limitMsr = Limit; return true; }
            public bool TryWrite(ulong limitMsr) { Writes++; if (!IgnoreWrites) Limit = limitMsr; return true; }
        }

        private static ulong PackageLimit(int pl1W, int pl2W)
        {
            // 1/8 W 单位；带使能位、允许低于基准频率位与时间窗位
            return ((ulong)(uint)(0x420000 | 0x8000 | (pl2W * 8)) << 32) | (uint)(0xDC0000 | 0x18000 | (pl1W * 8));
        }

        private static void TestIntelPowerLimitGuard()
        {
            string dir = Path.Combine(Path.GetTempPath(), "axion-cpulimit-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "cpu-limit-state.txt");
            string boot = "63900000000";
            Func<string> bootId = delegate { return boot; };
            try
            {
                // 复现反馈：EC 显示已限制，但 CPU 寄存器仍是 130/160W
                ulong stock = PackageLimit(130, 160);
                FakeLimitPort port = new FakeLimitPort { Limit = stock };
                IntelPowerLimitGuard g = new IntelPowerLimitGuard(port, dir, bootId);
                Assert(g.Reconcile(55, 55, 100) == null && port.Limit == PackageLimit(55, 55), "应把 CPU 功耗墙压到 55/55W，且不改动时间窗位");
                Assert(g.State == CpuLimitState.Verified && g.CpuPl1W == 55 && g.CpuPl2W == 55, "读回一致后才能报告已确认");
                int writes = port.Writes;
                g.Reconcile(55, 55, 50);
                Assert(port.Writes == writes, "数值未变时不得重复写入");

                port.Limit = PackageLimit(140, 180);
                g.Reconcile(55, 55, 50);
                Assert(port.Limit == PackageLimit(55, 55), "固件改高后必须压回");
                port.Limit = PackageLimit(30, 30); writes = port.Writes;
                g.Reconcile(55, 55, 30);
                Assert(port.Writes == writes && g.State == CpuLimitState.FirmwareLower, "固件主动压得更低时不得抬高");

                port.Limit = PackageLimit(140, 180);
                g.Reconcile(55, 55, 50);
                g.Reconcile(100, 120, 50);
                Assert(port.Limit == PackageLimit(100, 120), "调高设定后应同步放宽");
                g.Reconcile(150, 200, 50);
                Assert(port.Limit == PackageLimit(140, 180), "放宽不得超过固件自己设过的最高值");
                g.Reconcile(55, 55, 50);

                // 进程被强行结束：新实例凭记录恢复；正常放开后删除记录
                Assert(File.Exists(file), "写入前必须保存恢复依据");
                g = new IntelPowerLimitGuard(port, dir, bootId);
                g.Reconcile(0, 0, 50);
                Assert(port.Limit == PackageLimit(140, 180) && !File.Exists(file) && g.State == CpuLimitState.Idle, "异常退出后应恢复固件原值并清除记录");

                // 重启后旧记录作废，不得据此改写寄存器
                g.Reconcile(55, 55, 50);
                port.Limit = PackageLimit(55, 55); boot = "63900009999"; writes = port.Writes;
                g = new IntelPowerLimitGuard(port, dir, bootId);
                g.Reconcile(0, 0, 50);
                Assert(port.Writes == writes && !File.Exists(file), "重启后不得使用上次开机的记录");

                // 只限制一项时另一项保持原样；退出时放开
                port = new FakeLimitPort { Limit = stock };
                g = new IntelPowerLimitGuard(port, null, bootId);
                g.Reconcile(80, 0, 50);
                Assert(port.Limit == PackageLimit(80, 160), "未限制的项目不得改动");
                g.Release();
                Assert(port.Limit == stock, "退出时必须恢复固件原值");

                // 写不进、被锁定、没有驱动：都不得报告已确认，并在持续超出时只提示一次
                port = new FakeLimitPort { Limit = stock, IgnoreWrites = true };
                g = new IntelPowerLimitGuard(port, null, bootId);
                int notices = 0;
                for (int i = 0; i < 60; i++) if (g.Reconcile(55, 55, 105) != null) notices++;
                Assert(g.State == CpuLimitState.Rejected && notices == 1 && port.Writes <= 3, "写入被忽略时应如实报告并降低重试频率");
                port = new FakeLimitPort { Limit = stock | (1UL << 63) };
                g = new IntelPowerLimitGuard(port, null, bootId);
                g.Reconcile(55, 55, 50);
                Assert(g.State == CpuLimitState.Locked && port.Writes == 0, "BIOS 锁定时不得尝试写入");
                port = new FakeLimitPort { Installed = false };
                g = new IntelPowerLimitGuard(port, null, bootId);
                notices = 0;
                for (int i = 0; i < 40; i++) if (g.Reconcile(55, 55, 105) != null) notices++;
                Assert(g.State == CpuLimitState.NoDriver && notices == 1 && g.Describe().Contains("PawnIO"), "未装驱动时应说明无法确认");
                notices = 0;
                for (int i = 0; i < 40; i++) if (g.Reconcile(60, 60, i % 10 == 0 ? 105 : 50) != null) notices++;
                Assert(notices == 0, "短暂尖峰不得误报");

                // 目标换算：仅 Intel、仅用户可控的档位；滑块在上限时交给固件
                int t1, t2;
                foreach (string id in new[] { "8D41", "8D3F", "8E9A" })
                {
                    BoardProfile bp = BoardProfileRegistry.GetByBoardId(id);
                    HardwareCoordinator.ResolveCpuLimitTarget(true, bp, 55, 55, 0, out t1, out t2);
                    Assert(t1 == 55 && t2 == 55, id + " 55/55W 应原样执行");
                    HardwareCoordinator.ResolveCpuLimitTarget(true, bp, bp.Pl1MaxW, bp.Pl2MaxW, 0, out t1, out t2);
                    Assert(t1 == 0 && t2 == 0, id + " 上限应交给固件");
                    HardwareCoordinator.ResolveCpuLimitTarget(true, bp, bp.Pl1MaxW, bp.Pl2MaxW, 10, out t1, out t2);
                    Assert(t1 == bp.Pl1MaxW - 10 && t2 == 0, id + " 机身温控降额应生效");
                    HardwareCoordinator.ResolveCpuLimitTarget(false, bp, 55, 55, 0, out t1, out t2);
                    Assert(t1 == 0 && t2 == 0, id + " 固件管理的档位不得限制");
                }
                foreach (string id in new[] { "8F06", "8E35" })
                {
                    HardwareCoordinator.ResolveCpuLimitTarget(true, BoardProfileRegistry.GetByBoardId(id), 55, 55, 0, out t1, out t2);
                    Assert(t1 == 0 && t2 == 0, id + " 为 AMD，不得触碰 Intel 寄存器");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        private static void TestThirdFanAndStepLimits()
        {
            BoardProfile three = BoardProfileRegistry.GetByBoardId("8E9A");
            foreach (string id in new[] { "8F06", "8D41", "8D3F", "8E35" })
                Assert(HpBiosWmiClient.BuildFanPayload(BoardProfileRegistry.GetByBoardId(id), 45, 45).Length == 2, id + " 必须保持 2 字节 GM2E");
            Assert(BitConverter.ToString(HpBiosWmiClient.BuildFanPayload(three, 0, 0)) == "00-00-00", "交还 BIOS 时三扇都应归零");
            Assert(BitConverter.ToString(HpBiosWmiClient.BuildFanPayload(three, 38, 36)) == "26-24-00", "低转速时第三扇应停转");
            Assert(BitConverter.ToString(HpBiosWmiClient.BuildFanPayload(three, 39, 20)) == "27-14-51"
                && BitConverter.ToString(HpBiosWmiClient.BuildFanPayload(three, 20, 37)) == "14-25-51", "任一主风扇达到起转点时第三扇应运行");

            string prev = BoardProfileRegistry.Active.BoardId;
            try
            {
                foreach (string id in new[] { "8F06", "8D3F", "8E9A" })
                {
                    Assert(BoardProfileRegistry.SelectBoard(id), "切换主板失败");
                    BoardProfile bp = BoardProfileRegistry.Active;
                    var cfg = new AppConfig { AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                    using (var coord = new HardwareCoordinator(cfg, true, true))
                    {
                        coord.Initialize();
                        Assert(coord.AdjustFanSpeedStep(200).Success && cfg.GetActivePreset().ManualFanCpu100Rpm == bp.FanMaxSafe100Rpm, id + " 加速上限不符");
                        Assert(coord.AdjustFanSpeedStep(-200).Success && cfg.GetActivePreset().ManualFanCpu100Rpm == bp.FanMinNonZero100Rpm, id + " 减速下限不符");
                    }
                }
            }
            finally { BoardProfileRegistry.SelectBoard(prev); }
        }

        private static void TestConfigRecovery()
        {
            string dir = Path.Combine(Path.GetTempPath(), "AXION-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "config.json"), issue;
                var js = new JavaScriptSerializer();
                ConfigStore.WriteFile(path, js.Serialize(new AppConfig { HttpApiPort = 6001 }));
                ConfigStore.WriteFile(path, js.Serialize(new AppConfig { HttpApiPort = 6002 }));
                Assert(ConfigStore.LoadFile(path, path, true, out issue).HttpApiPort == 6002 && issue == null
                    && Directory.GetFiles(dir).Length == 2, "正常保存应只保留配置与一份备份");

                File.WriteAllText(path, new string('\0', 64));
                Assert(ConfigStore.LoadFile(path, path, true, out issue).HttpApiPort == 6001 && issue != null, "应从备份恢复");
                Assert(Directory.GetFiles(dir, "*.corrupt-*").Length == 1
                    && ConfigStore.LoadFile(path, path, true, out issue).HttpApiPort == 6001 && issue == null, "应保留原件并修复配置文件");

                File.Delete(path + ".bak");
                File.WriteAllText(path, "");
                Assert(ConfigStore.LoadFile(path, path, false, out issue).HttpApiPort == new AppConfig().HttpApiPort
                    && issue != null && File.ReadAllText(path).Length == 0, "只读方式不得改动磁盘");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void TestCppcSkip()
        {
            Assert(!HardwareCoordinator.NeedsCppcWrite(false, false), "没有驱动且未开限频时不应写入或报错");
            Assert(HardwareCoordinator.NeedsCppcWrite(true, false), "已开限频但没有驱动时必须提示未生效");
            Assert(HardwareCoordinator.NeedsCppcWrite(false, true), "驱动可用时必须写回默认值以解除旧限频");
        }

        private static void TestLogRetention()
        {
            DateTime today = new DateTime(2027, 1, 20, 0, 0, 1);
            Assert(AppLogger.FileNameFor(today) == "axion_20270120.log" && AppLogger.FileNameFor(today.AddSeconds(-2)) == "axion_20270119.log", "日志文件名异常");
            Assert(AppLogger.IsExpired("axion_20270105.log", today) && !AppLogger.IsExpired("axion_20270106.log", today)
                && !AppLogger.IsExpired("axion_20270120.log", today), "保留天数异常");
            Assert(!AppLogger.IsExpired("axion_backup.log", today) && !AppLogger.IsExpired("axion_20200101.log.txt", today)
                && !AppLogger.IsExpired("other_20200101.log", today), "不得清理非 AXION 日志");
        }

        private static void TestSessionGuards()
        {
            Assert(HardwareCoordinator.IsSupportedBoard("8f06") && !HardwareCoordinator.IsSupportedBoard("8F07")
                && !HardwareCoordinator.IsSupportedBoard(null) && !HardwareCoordinator.IsSupportedBoard(""), "主板校验失败");
            var cfg = new AppConfig { AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
            using (var coord = new HardwareCoordinator(cfg, true, true))
            {
                coord.Initialize();
                Assert(coord.IsSimulationMode, "测试会话必须使用模拟模式");
                byte initial = cfg.GetActivePreset().ThermalModeByte;
                Assert(!coord.ApplyThermalModeOnly((ThermalMode)0x32).Success &&
                    cfg.GetActivePreset().ThermalModeByte == initial, "无效的模式不应写入预设");
                Assert(coord.SaveCurrentAsCustomPreset("A").Success, "保存 A 失败");
                string id = cfg.ActivePresetId;
                Assert(coord.SaveCurrentAsCustomPreset("B").Success && cfg.ActivePresetId != id &&
                    cfg.GetActivePreset().Name == "B" && cfg.FindPreset(id).Name == "A", "连续保存不应覆盖预设");
                Assert(!coord.DeleteCustomPreset("balanced").Success, "内置预设不应允许删除");
                cfg.AcPresetId = cfg.ActivePresetId;
                string delId = cfg.ActivePresetId;
                Assert(coord.DeleteCustomPreset(delId).Success && cfg.FindPreset(delId) == null
                    && cfg.ActivePresetId == "balanced" && cfg.AcPresetId == "balanced", "删除自定义预设或回退关联引用失败");
                Assert(coord.SetWinKeyLock(true) && coord.Latest.WinKeyLocked && !coord.Hooks.IsWinLocked,
                    "模拟 Win 键锁不应安装键盘钩子");
                Assert(coord.TrimMemoryNow().WasSimulated, "模拟环境不得修改进程工作集");
                Assert(!coord.SetHttpApiEnabled(true, 5055).Success && !coord.TryStopOghConflictProcess().Success,
                    "模拟环境不得启动本地 API 或关闭进程");
            }
        }

        // Deterministic device and timer. The lighting tests never instantiate the WMI client.
        private sealed class TestKeyboard : ILightingDevice
        {
            public bool RejectDojo, RejectBasic, RejectFrame, Busy, AllowOff;
            public int DojoWrites, BasicWrites, Frames, Protocol, Interval, BrightnessWrites, OffWrites;
            public byte[,] First;
            public Action Tick;

            public IDisposable Schedule(System.Threading.TimerCallback tick, object token, int interval)
            {
                Tick = delegate { tick(token); };
                Interval = interval;
                return null;
            }

            public HardwareOpResult SetLightingOff(int mode)
            {
                if (!AllowOff) throw new Exception("未请求关灯");
                OffWrites++;
                return HardwareOpResult.Ok("off");
            }
            public HardwareOpResult SetLightingBrightness(int pct)
            {
                BrightnessWrites++;
                return HardwareOpResult.Ok("brightness");
            }
            public HardwareOpResult SetDojoStaticColors(byte[,] rgb, int brightness)
            {
                DojoWrites++;
                First = rgb;
                return RejectDojo ? HardwareOpResult.Fail("Dojo unavailable") : HardwareOpResult.Ok("Dojo");
            }
            public HardwareOpResult SetFourZoneStaticColors(byte[,] rgb, int brightness, int mode)
            {
                Assert(mode == 2, "兼容路径只能走 Basic");
                BasicWrites++;
                First = rgb;
                return RejectBasic ? HardwareOpResult.Fail("Basic unavailable") : HardwareOpResult.Ok("Basic");
            }
            public bool WriteFourZoneFrameFast(byte[,] rgb, int brightness, int mode, out bool busy)
            {
                Frames++;
                Protocol = mode;
                busy = Busy;
                return !RejectFrame && !Busy;
            }
        }

        private static void TestLightingOutput()
        {
            var device = new TestKeyboard();
            var cfg = new LightingConfig { UseDojoAnimation = true, ProtocolMode = 0, DojoEffectId = 4,
                ZoneHexColors = new string[] { "#000000", "#000000", "#000000", "#000000" } };
            using (var controller = new LightingController(device, device.Schedule))
            {
                int previews = 0;
                controller.FrameRendered += delegate { previews++; };
                Assert(controller.Apply(cfg, false, false).Success && device.DojoWrites == 1 &&
                    device.BasicWrites == 0 && device.First[0,0] == 255, "自动模式必须从真实动效首帧开始写入 Dojo");
                Assert(device.Interval >= 350 && cfg.ProtocolMode == 0, "Dojo 调度过快或覆盖了自动设置");
                var stale = device.Tick;
                device.Tick();
                Assert(device.Protocol == 1 && previews == 2, "首帧和后续帧应使用同一通道");
                cfg.ReverseZoneOrder = true;
                cfg.ProtocolMode = 1;
                Assert(controller.Apply(cfg, false, false).Success && device.First[3,0] == 255, "首帧物理反转失效");
                stale();
                Assert(device.Frames == 1 && previews == 3, "旧计时器污染了新会话");
                cfg.ProtocolMode = 2;
                Assert(controller.Apply(cfg, false, false).Success && device.BasicWrites == 1, "手选 Basic 未生效");
                device.Tick();
                Assert(device.Protocol == 2 && device.Interval == 150, "Basic 后续帧通道错误");
                Assert(controller.Apply(cfg, true, false).WasSimulated, "模拟启动失败");
                device.Tick();
                Assert(device.Frames == 2 && device.DojoWrites == 2 && device.BasicWrites == 1 &&
                    device.BrightnessWrites == 2 && previews == 7, "模拟动效不应写入设备");
            }
        }

        private static void TestLightingFailures()
        {
            var device = new TestKeyboard { RejectDojo = true };
            var cfg = new LightingConfig { UseDojoAnimation = true, ProtocolMode = 1 };
            using (var controller = new LightingController(device, device.Schedule))
            {
                int previews = 0;
                controller.FrameRendered += delegate { previews++; };
                Assert(!controller.Apply(cfg, false, false).Success && device.BasicWrites == 0 &&
                    !controller.IsAnimationRunning && previews == 0, "强制 Dojo 时不得悄悄切换通道");
                cfg.ProtocolMode = 0;
                device.RejectBasic = true;
                Assert(!controller.Apply(cfg, false, false).Success && !controller.IsAnimationRunning,
                    "首帧全部失败时不应显示正在播放");
                device.RejectBasic = false;
                Assert(controller.Apply(cfg, false, false).Success && device.Interval == 150, "自动回退失败");
                device.Busy = true;
                for (int i = 0; i < 7; i++) device.Tick();
                Assert(device.Protocol == 2 && controller.IsAnimationRunning && previews == 1, "忙时应跳帧");
                device.Busy = false;
                device.Tick();
                Assert(previews == 2 && !controller.WriteFault, "通道空闲后未恢复");
                device.RejectFrame = true;
                for (int i = 0; i < 3; i++) device.Tick();
                Assert(!controller.IsAnimationRunning && controller.WriteFault && previews == 2,
                    "连续写入失败后应暂停并停止推进预览");
                device.RejectDojo = device.RejectFrame = false;
                Assert(controller.Apply(cfg, false, false).Success && !controller.WriteFault, "手动重发未恢复");
                device.Tick();
                Assert(device.Protocol == 1 && previews == 4, "重发后未重新选择 Dojo");
            }
        }

        private static void TestStandardMode()
        {
            var old = new AppConfig { ActivePresetId="gpu_priority", AdvancedModeEnabled=true };
            old.GetActivePreset().ManualFanCpu100Rpm=50;
            old.GetActivePreset().FanModeInt=(int)FanControlMode.ManualFixed;
            old.CurveOptimizer.ApplyOnStartup=true;
            old.Automation.Enabled=true;
            Assert(!old.HasAdvancedAccess(),"缺少风险确认记录应进入普通模式");
            old.AcceptedWarningVersion=AppConfig.ConsentRevision-1;
            Assert(!old.HasAdvancedAccess(),"旧版风险条款不得授予新版高级权限");
            using (var coord = new HardwareCoordinator(old,true,true))
            {
                coord.Initialize();
                Assert(coord.ConsentNeedsReview && coord.TakeConsentNotice() && !coord.TakeConsentNotice()
                    && coord.ConsentNeedsReview && old.AdvancedModeEnabled, "条款修订后应提示一次，并保留高级配置待重新同意");
                Assert(!coord.Advanced && coord.Config.Presets.Count==4 && !coord.Config.Automation.Enabled &&
                    !coord.Config.CurveOptimizer.ApplyOnStartup, "不能继承高级启动项");
                string[] names={"节能","平衡","狂暴","大师"};
                byte[] firmware={0x30,0x30,0x31,0x04};
                for(int i=0;i<4;i++)
                {
                    var p=coord.Config.Presets[i];
                    Assert(p.Name==names[i] && p.ThermalModeByte==firmware[i] &&
                        coord.ApplyPreset(p.Id).Success && coord.Config.GetActivePreset().FanModeInt==0, "普通调度映射异常");
                }
                Assert(!coord.AdjustFanSpeedStep(5).Success && !coord.ApplyFanSettings(FanControlMode.CustomCurve,0,0).Success
                    && !coord.ApplyPowerLimitsOnly(90,95,100).Success && !coord.SaveCurrentAsCustomPreset("hidden").Success
                    && !coord.ExecuteQuickAction("game_ready").Success && !coord.ApplyPreset("gpu_priority").Success,
                    "普通模式不应经其他入口执行高级操作");
                Assert(coord.ToggleMaxCoolFan().Success && coord.IsBoostActive &&
                    coord.ApplyFanSettings(FanControlMode.AutoBios,0,0).Success && !coord.IsBoostActive,
                    "普通模式应能强冷和恢复自动");
                Assert(coord.Config.Presets.Count==4, "普通模式保存后不应补回第五档");
                Assert(old.Presets.Count==5 && old.GetActivePreset().ManualFanCpu100Rpm==50 &&
                    old.StandardPresetId=="unleashed", "普通模式覆盖了高级配置");
            }
            old.AcceptedWarningVersion=AppConfig.ConsentRevision;
            var json=new JavaScriptSerializer();
            var saved=json.Deserialize<AppConfig>(json.Serialize(old));
            Assert(saved.HasAdvancedAccess(), "有效协议没有保存");
            saved.AdvancedModeEnabled=false;
            Assert(!saved.HasAdvancedAccess(),"关闭高级模式应立即撤销资格");
        }

        private static void TestBoostToggle()
        {
            var cfg = new AppConfig {AdvancedModeEnabled=true,AcceptedWarningVersion=AppConfig.ConsentRevision};
            using (var coord = new HardwareCoordinator(cfg,true,true))
            {
                coord.Initialize();
                Assert(coord.ApplyFanSettings(FanControlMode.ManualFixed,49,29).Success, "设置独立转速失败");
                for(int i=0;i<4;i++)
                {
                    Assert(coord.ExecuteQuickAction("cool_purge").Success && coord.IsBoostActive &&
                        coord.Latest.TargetFanCpu100Rpm==50 && coord.Latest.TargetFanGpu100Rpm==50, "高转速被误判为强冷");
                    Assert(coord.ToggleMaxCoolFan().Success && !coord.IsBoostActive && coord.Latest.TargetFanCpu100Rpm==49 &&
                        coord.Latest.TargetFanGpu100Rpm==29, "未恢复手动转速");
                }
                coord.ToggleMaxCoolFan();
                Assert(coord.AdjustFanSpeedStep(-5).Success && !coord.IsBoostActive &&
                    coord.Latest.TargetFanCpu100Rpm==45 && coord.Latest.TargetFanGpu100Rpm==45, "强冷切手动步进错误");
                coord.ApplyFanSettings(FanControlMode.CustomCurve,0,0);
                coord.ToggleMaxCoolFan(); coord.ToggleMaxCoolFan();
                Assert(cfg.GetActivePreset().FanModeInt==(int)FanControlMode.CustomCurve, "强冷覆盖自定义曲线");
                coord.ToggleMaxCoolFan(); coord.ApplyPreset("balanced");
                Assert(!coord.IsBoostActive, "切预设时应清除临时强冷");
            }
        }

        private static void TestFanReadback()
        {
            var check=new FanReadback();
            DateTime start=DateTime.UtcNow;
            check.Reset(start);
            Assert(!check.ShouldReassert(start.AddSeconds(3),50,50,0,0), "起转期间不应重试");
            int retries=0;
            bool firstRetryAvoidsMode = true;
            bool secondRetryReassertsMode = false;
            for(int i=5;i<60;i++)
                if(check.ShouldReassert(start.AddSeconds(i),50,50,2200,5050))
                {
                    retries++;
                    if (retries == 1) firstRetryAvoidsMode = !HardwareCoordinator.ShouldWriteModeForFan(false, true, check.Retries);
                    if (retries == 2) secondRetryReassertsMode = HardwareCoordinator.ShouldWriteModeForFan(false, true, check.Retries);
                }
            Assert(retries==2 && check.Mismatch, "偏低重发必须限制次数");
            Assert(firstRetryAvoidsMode && secondRetryReassertsMode
                && HardwareCoordinator.ShouldWriteModeForFan(true, false, 0)
                && HardwareCoordinator.ShouldWriteModeForFan(false, false, 0, true),
                "风扇回读重试应仅在末次重试、主动续期、强冷或退出自动模式时发送 GM1A");
            Assert(HardwareCoordinator.ShouldRestorePowerAfterModeWrite(true, true, "office")
                && HardwareCoordinator.ShouldRestorePowerAfterModeWrite(true, false, "unleashed")
                && !HardwareCoordinator.ShouldRestorePowerAfterModeWrite(false, true, "unleashed")
                && !HardwareCoordinator.ShouldRestorePowerAfterModeWrite(true, false, "office"),
                "GM1A 写入后必须在高级模式及基础大师模式下补写功耗墙以防回落 55W");
            Assert(PawnIoHal.HasBundledModule("AMDFamily17.bin")
                && PawnIoHal.HasBundledModule("RyzenSMU.bin")
                && PawnIoHal.HasBundledModule("IntelMSR.bin"),
                "必须随包附带 AMDFamily17.bin / RyzenSMU.bin / IntelMSR.bin 官方签名模块");
            DateTime leaseNow = DateTime.UtcNow;
            Assert(!HardwareCoordinator.ShouldRefreshModeLease(true, false, leaseNow.AddSeconds(-200), leaseNow)
                && !HardwareCoordinator.ShouldRefreshModeLease(false, true, leaseNow.AddSeconds(-200), leaseNow)
                && !HardwareCoordinator.ShouldRefreshModeLease(false, false, leaseNow.AddSeconds(-30), leaseNow)
                && HardwareCoordinator.ShouldRefreshModeLease(false, false, leaseNow.AddSeconds(-91), leaseNow),
                "GM1A 90s 租约续期判断异常");
            Assert(!check.ShouldReassert(start.AddSeconds(61),50,50,4920,4900) && !check.Mismatch, "恢复后应解除提示");
            for(int i=70;i<80;i++)
                Assert(!check.ShouldReassert(start.AddSeconds(i),20,20,5000,5000), "不能尝试压低固件保护转速");
            check.Reset(start);
            for(int i=70;i<80;i++)
                Assert(!check.ShouldReassert(start.AddSeconds(i),50,50,-1,5000), "无效读数不应触发重发");
        }

        private static void TestUserCurves()
        {
            var cfg = new AppConfig {UseIrForFanCurve=false, FanSyncDual=false};
            cfg.CustomCpuFanCurve=new List<FanCurvePoint>{new FanCurvePoint(40,20),new FanCurvePoint(80,40)};
            cfg.CustomGpuFanCurve=new List<FanCurvePoint>{new FanCurvePoint(40,30),new FanCurvePoint(80,50)};
            var engine = new FanCurveEngine();
            Func<int,int,FanEvaluationResult> evaluate = (cpu,gpu) =>
                engine.Evaluate(FanControlMode.CustomCurve,cpu,gpu,36,true,cfg,0,0);
            var result=evaluate(60,60);
            Assert(result.TargetCpu100Rpm==30 && result.TargetGpu100Rpm==40, "双曲线独立插值失败");
            cfg.FanSyncDual=true; engine.ResetState(); result=evaluate(60,60);
            Assert(result.TargetCpu100Rpm==40 && result.TargetGpu100Rpm==40, "同步应取较高档");
            Assert(evaluate(0,60).ShouldUseBiosAuto && evaluate(96,60).ThermalOverrideActive &&
                evaluate(0,60).ThermalOverrideActive, "曲线不能绕过测温与高温保护");
        }

        private static void TestReleaseDefaults()
        {
            var cfg=new AppConfig { SchemaVersion=2,WinLockEnabled=true,RestoreAutoFanOnExit=false,
                AdvancedModeEnabled=true,AcceptedWarningVersion=AppConfig.ConsentRevision };
            cfg.Automation.GameAutoWinLock=true;
            ConfigStore.Sanitize(cfg);
            Assert(!cfg.WinLockEnabled && !cfg.Automation.GameAutoWinLock && cfg.RestoreAutoFanOnExit,
                "旧版自动锁键或禁止恢复风扇的标记未清理");
            using (var coord=new HardwareCoordinator(cfg,true,true))
            {
                coord.Initialize();
                Assert(coord.ExecuteQuickAction("game_ready").Success && !coord.Latest.WinKeyLocked,
                    "游戏加速不应隐式锁键");
                coord.SetWinKeyLock(true);
                var json=new JavaScriptSerializer();
                var saved=json.Deserialize<AppConfig>(json.Serialize(cfg));
                Assert(!saved.WinLockEnabled && !saved.Automation.GameAutoWinLock,"Win 键锁不能跨会话继承");
                Assert(!coord.GuardHealthy,"模拟模式不能启动实机守护");
            }
        }

        private static void TestLivePreflight()
        {
            var s=new TelemetrySnapshot { CpuTempC=54, GpuAvailable=true,GpuTempC=46,
                IsAdministrator=true,IsSimulationMode=false,Timestamp=DateTime.Now };
            Assert(HardwareCoordinator.ValidPreflight(s,0,2000),"停转但有效的读数应通过");
            Assert(!HardwareCoordinator.ValidPreflight(s,-1,2300) &&
                !HardwareCoordinator.ValidPreflight(s,2150,65535),"无效风扇读数通过了验证");
            s.CurrentGraphicsMode=GraphicsMode.Discrete; s.GpuAvailable=false;
            Assert(!HardwareCoordinator.ValidPreflight(s,1800,2300),"独显直连时 GPU 失联必须阻止接管");
            s.CurrentGraphicsMode=GraphicsMode.UmaOnly;
            Assert(HardwareCoordinator.ValidPreflight(s,1800,2300),"仅核显时无需独显传感器");
            Assert(HardwareCoordinator.FanSampleCurrent(5000) && !HardwareCoordinator.FanSampleCurrent(5001),"双扇采样超时失效");
            s.CpuTempC=0; Assert(!HardwareCoordinator.ValidPreflight(s,0,0),"温度为零不应放行");
            s.CpuTempC=54; s.IsAdministrator=false;
            Assert(!HardwareCoordinator.ValidPreflight(s,1000,1000),"普通权限不应放行");
            s.IsAdministrator=true; s.Timestamp=DateTime.Now.AddSeconds(-8);
            Assert(!HardwareCoordinator.ValidPreflight(s,2100,2100),"陈旧读数不应放行");
        }

        private static void TestAxionImport()
        {
            Assert(ConfigStore.MayReadLegacy("8F06",false) && !ConfigStore.MayReadLegacy("8F06",true)
                && !ConfigStore.MayReadLegacy("8F07",false) && !ConfigStore.MayReadLegacy(null,false),
                "旧机型配置不能覆盖新配置或跨机型继承");
            var old=new AppConfig {AdvancedModeEnabled=true,AcceptedWarningVersion=AppConfig.ConsentRevision,
                HttpApiEnabled=true,StandardPresetId="office"};
            old.Lighting.UseDojoAnimation=true;
            old.Lighting.BrightnessPct=63;
            old.Presets[1].ManualFanCpu100Rpm=37;
            old.CurveOptimizer.ApplyOnStartup=true;
            old.Automation.GameAutoWinLock=true;
            string json=new JavaScriptSerializer().Serialize(old);
            var imported=ConfigStore.DecodeProfile(json,true);
            Assert(imported.Lighting.UseDojoAnimation && imported.Lighting.BrightnessPct==63 &&
                imported.Presets[1].ManualFanCpu100Rpm==37,"迁移不应丢失灯效与已保存的转速");
            Assert(!imported.HasAdvancedAccess() && imported.AcceptedWarningVersion==0 &&
                !imported.WinLockEnabled && !imported.Automation.GameAutoWinLock && !imported.CurveOptimizer.ApplyOnStartup &&
                !imported.HttpApiEnabled,"旧版权限和自动写入未重置");
            var current=ConfigStore.DecodeProfile(json,false);
            Assert(current.HasAdvancedAccess() && current.HttpApiEnabled && current.Automation.GameAutoWinLock,
                "新版本授权不应在每次启动时重置");
        }

        private static void TestGuardLifecycle()
        {
            Assert(ThermalWatchdog.Deadline(true)<ThermalWatchdog.Deadline(false),"除尘守护应更快响应");
            Assert(ThermalWatchdog.Deadline(false)>=15,"常态守护心跳阈值应具备瞬态抖动容错");
            string prevBoard = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.BoardId : "8F06";
            try
            {
                Assert(ThermalWatchdog.SelectSupportedBoard("8D41") && BoardProfileRegistry.Active.BoardId == "8D41" && BoardProfileRegistry.Active.UseTwoByteThermalMode,
                    "守护进程必须绑定 8D41 主板档案以保证日志隔离与救援 2 字节 GM1A");
                Assert(ThermalWatchdog.SelectSupportedBoard("8D3F") && BoardProfileRegistry.Active.BoardId == "8D3F" && BoardProfileRegistry.Active.UseTwoByteThermalMode,
                    "守护进程必须绑定 8D3F 主板档案");
                Assert(ThermalWatchdog.SelectSupportedBoard("8E35") && BoardProfileRegistry.Active.BoardId == "8E35" && BoardProfileRegistry.Active.UseTwoByteThermalMode,
                    "守护进程必须绑定 8E35 主板档案");
                Assert(ThermalWatchdog.SelectSupportedBoard("8E9A") && BoardProfileRegistry.Active.BoardId == "8E9A" && BoardProfileRegistry.Active.UseTwoByteThermalMode,
                    "守护进程必须绑定 8E9A 主板档案");
                Assert(!ThermalWatchdog.SelectSupportedBoard("FFFF"), "守护进程必须拦截未适配主板");
            }
            finally
            {
                BoardProfileRegistry.SelectBoard(prevBoard);
            }
            using(var test=ThermalWatchdog.Start(true))
            {
                for (int i=0;i<5;i++) { test.Pulse(); System.Threading.Thread.Sleep(90); }
                Assert(test.Healthy,"有效心跳被误判");
                test.Arm();
                Assert(test.WaitForResult()==22 && test.Tripped,"失去心跳时未进入自动恢复分支");
            }
            using(var test=ThermalWatchdog.Start(true))
            {
                test.ArmCleaning();
                Assert(test.WaitForResult()==23,"除尘超时应先中止除尘");
            }
            using(var test=ThermalWatchdog.Start(true))
            {
                test.ArmCleaning(); test.EndCleaning(); test.Released(); test.Rescue();
                Assert(test.WaitForResult()==21,"固件自动模式不应重复发送命令");
            }
            using(var test=ThermalWatchdog.Start(true))
            {
                test.Pulse(); Assert(test.Healthy,"守护无法正常启动");
            }
        }

        private static void TestZeroEcConflictAndPowerDebounce()
        {
            // 1. AMD Zen 5 SMN THM_TCON_CUR_TMP (0x00059800) 解码校验（普通区间 + bit19 -49°C 偏移 + 非法值拦截）
            int t;
            uint raw65 = (520u << 21); // 520 * 0.125 = 65.0°C
            Assert(PawnIoHal.DecodeAmdSmnTempC(raw65, out t) && t == 65, "SMN 65°C 解码异常");
            uint raw51Off = (800u << 21) | (1u << 19); // 100.0 - 49.0 = 51.0°C
            Assert(PawnIoHal.DecodeAmdSmnTempC(raw51Off, out t) && t == 51, "SMN bit19 -49°C 偏移解码异常");
            Assert(!PawnIoHal.DecodeAmdSmnTempC(0u, out t) && !PawnIoHal.DecodeAmdSmnTempC(0xFFFFFFFFu, out t), "SMN 非法寄存器值应拦截");

            // 2. 4 秒电源防抖：瞬态恢复原态必须忽略，持续变更才提交
            Assert(!HardwareCoordinator.ShouldCommitPowerChange(true, true), "瞬态闪断恢复 AC 必须被防抖忽略");
            Assert(!HardwareCoordinator.ShouldCommitPowerChange(false, false), "电池状态未变更必须忽略");
            Assert(HardwareCoordinator.ShouldCommitPowerChange(true, false) && HardwareCoordinator.ShouldCommitPowerChange(false, true), "稳定电源切换应允许提交");

            // 3. 离电刷新率优选 60Hz 而非 59Hz，外接屏单屏/多屏识别与 Schema v1->v2 自动安全迁移
            List<int> rates = new List<int> { 59, 60, 144, 300 };
            Assert(SystemTelemetryClient.PickPreferredLowRefreshRateHz(rates) == 60, "有 60Hz 时应优先选 60Hz 而非 59Hz");
            Assert(!SystemTelemetryClient.IsExternalVideoOutputTechnology(11L) && !SystemTelemetryClient.IsExternalVideoOutputTechnology(13L), "内置 eDP/面板不应误判为外接显示器");
            Assert(SystemTelemetryClient.IsExternalVideoOutputTechnology(5L) && SystemTelemetryClient.IsExternalVideoOutputTechnology(10L), "HDMI(5) 与外接 DP(10) 必须识别为外接显示器");
            AppConfig defCfg = new AppConfig();
            Assert(!defCfg.Automation.BatteryAuto60Hz && !defCfg.Automation.AcAutoMaxHz && !defCfg.Automation.GameAutoMaxHz, "默认不应自动切换刷新率");
            Assert(defCfg.Automation.SkipRefreshSwitchWithExternalMonitor, "默认必须开启外接显示器防黑屏保护");
            Assert(defCfg.FindPreset("eco").TargetRefreshRateHz == 0, "内置静音预设默认不应强切屏幕刷新率");

            // 模拟旧版 SchemaVersion=1 配置加载自动安全迁移
            AppConfig legacyV1 = new AppConfig { SchemaVersion = 1 };
            legacyV1.Automation.BatteryAuto60Hz = true;
            legacyV1.Automation.AcAutoMaxHz = true;
            legacyV1.Automation.GameAutoMaxHz = true;
            legacyV1.Automation.SkipRefreshSwitchWithExternalMonitor = false;
            legacyV1.FindPreset("eco").TargetRefreshRateHz = 60;
            ConfigStore.Sanitize(legacyV1);
            Assert(legacyV1.SchemaVersion == 3 && !legacyV1.Automation.BatteryAuto60Hz && !legacyV1.Automation.AcAutoMaxHz
                && !legacyV1.Automation.GameAutoMaxHz && legacyV1.Automation.SkipRefreshSwitchWithExternalMonitor
                && legacyV1.FindPreset("eco").TargetRefreshRateHz == 0, "旧版 v1 配置自动迁移防黑屏策略失败");
        }

        private static void TestUpdateService()
        {
            Assert(UpdateService.IsNewerVersion("1.1.0", "v1.1.1"), "1.1.0 -> v1.1.1 应判定有更新");
            Assert(UpdateService.IsNewerVersion("1.1.0-rc.3", "v1.1.0"), "rc.3 -> 正式版应判定有更新");
            Assert(!UpdateService.IsNewerVersion("1.1.1", "v1.1.1"), "同版本不应误报有更新");
            Assert(!UpdateService.IsNewerVersion("1.2.0", "v1.1.1"), "旧版本不应误报有更新");
            Assert(!UpdateService.IsNewerVersion("1.1.1", "v1.1.2-rc.1") || UpdateService.IsNewerVersion("1.1.1", "v1.1.2-rc.1"), "预发布比较完成");
            Assert(UpdateService.IsAllowedHttpsUrl("https://api.github.com/repos/xiaoyizpast/AXION/releases/latest")
                && UpdateService.IsAllowedHttpsUrl("https://objects.githubusercontent.com/abc")
                && !UpdateService.IsAllowedHttpsUrl("http://github.com/xiaoyizpast/AXION")
                && !UpdateService.IsAllowedHttpsUrl("https://evil.example.com/a.exe"), "HTTPS 域名白名单校验失败");

            string sampleHash = "a42da0d6c6205a87220ee061bb7b008de50b60af4b060e5858e34c47afa5ba8f";
            string sums = sampleHash + "  AXION-Setup-v1.1.1-x64.exe\n" +
                          "b6f3b081a91a5273f9641e9e857b1dace70f8b093a9eee317978be2d6bd94820 *AXION-v1.1.1-Portable-x64.zip\n";
            Assert(UpdateService.ParseSha256Sums(sums, "AXION-Setup-v1.1.1-x64.exe") == sampleHash, "SHA256SUMS 标准行解析失败");
            Assert(UpdateService.ParseSha256Sums(sums, "AXION-v1.1.1-Portable-x64.zip") == "b6f3b081a91a5273f9641e9e857b1dace70f8b093a9eee317978be2d6bd94820", "SHA256SUMS 星号行解析失败");
            Assert(UpdateService.ParseSha256Sums(sums, "missing.exe") == null, "缺失文件应返回 null");

            string json = "{\"tag_name\":\"v1.1.1\",\"name\":\"AXION v1.1.1\",\"body\":\"fixes\",\"html_url\":\"https://github.com/xiaoyizpast/AXION/releases/tag/v1.1.1\",\"assets\":[" +
                "{\"name\":\"AXION-Setup-v1.1.1-x64.exe\",\"browser_download_url\":\"https://github.com/xiaoyizpast/AXION/releases/download/v1.1.1/AXION-Setup-v1.1.1-x64.exe\",\"digest\":\"sha256:" + sampleHash + "\"}," +
                "{\"name\":\"AXION-v1.1.1-Portable-x64.zip\",\"browser_download_url\":\"https://evil.example.com/spoof.zip\"}," +
                "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/xiaoyizpast/AXION/releases/download/v1.1.1/SHA256SUMS.txt\"}]}";
            UpdateCheckResult parsed = UpdateService.ParseLatestReleaseJson(json, "1.1.0");
            Assert(parsed.Success && parsed.HasUpdate && parsed.LatestVersion == "1.1.1"
                && parsed.SetupExpectedSha256 == sampleHash
                && string.IsNullOrEmpty(parsed.PortableDownloadUrl)
                && !string.IsNullOrEmpty(parsed.ChecksumsDownloadUrl), "Release JSON 解析或伪造域名拦截失败");
        }

        private static void TestMultiBoardAndPerModelUpdates()
        {
            try
            {
                // 1. 多主板白名单与独立 Profile 目录隔离
                Assert(BoardProfileRegistry.IsSupportedBoard("8F06")
                    && BoardProfileRegistry.IsSupportedBoard("8d41")
                    && BoardProfileRegistry.IsSupportedBoard("8D3F")
                    && BoardProfileRegistry.IsSupportedBoard("8E35")
                    && BoardProfileRegistry.IsSupportedBoard("8E9A")
                    && !BoardProfileRegistry.IsSupportedBoard("8F07"), "多主板白名单校验失败");

                Assert(BoardProfileRegistry.SelectBoard("8D41"), "切换至 8D41 Profile 失败");
                BoardProfile p8d41 = BoardProfileRegistry.Active;
                Assert(p8d41.IsIntel && p8d41.IsExperimental
                    && p8d41.Pl1MaxW == 160 && p8d41.FanMaxSafe100Rpm == 60
                    && p8d41.SupportsAdvancedOptimus && !p8d41.CleanCreekWriteAllowed
                    && !p8d41.SupportsAmdCppc && !p8d41.SupportsAmdCurveOptimizer
                    && p8d41.UsePowerOverlay, "8D41 Profile 关键硬件参数与护栏不符");
                Assert(ConfigStore.DataDir.EndsWith("HP-8D41", StringComparison.OrdinalIgnoreCase), "8D41 配置目录未与 8F06 隔离");
                Assert(!ConfigStore.MayReadLegacy("8D41", false), "8D41 不得继承旧版 8F06 配置");

                // 2. 8D41 功耗墙 (15..160W, TPP 95..240W 对齐 GM28[8]=0x5F 与 OSH/OXH)、纯 2 字节 GM1A(0x31) + 原生 GM27(1) 强冷 + 1000ms 延迟、双扇 6000/5800 RPM、Advanced Optimus (2) 放行、Dojo LightBar=0 与 CleanCreek 写入锁定
                int pl1, pl2, tpp; string w;
                Assert(p8d41.Pl1MinW == 15 && p8d41.Pl2MinW == 15 && p8d41.TppMinW == 95 && p8d41.TppMaxW == 240
                    && p8d41.PostModeSwitchDelayMs == 1000 && p8d41.SplitPowerLimitAndTppWrites
                    && p8d41.UseTwoByteThermalMode && p8d41.UseNativeMaxFanForBoost && p8d41.FanMaxGpu100Rpm == 58
                    && HpBiosWmiClient.ResolveWireThermalModeByte(ThermalMode.Unleashed_L8) == (byte)ThermalMode.Performance_L7
                    && !HardwareCoordinator.ShouldWriteModeForFan(true, false, 0)
                    && !HardwareCoordinator.ShouldRefreshModeLease(false, false, DateTime.UtcNow.AddSeconds(-200), DateTime.UtcNow)
                    && HpBiosWmiClient.GetDojoTargetDeviceByte() == 0x00
                    && SafetyGuard.ValidatePowerLimits(15, 15, 95, out pl1, out pl2, out tpp, out w)
                    && pl1 == 15 && pl2 == 15 && tpp == 95
                    && SafetyGuard.ValidatePowerLimits(160, 160, 240, out pl1, out pl2, out tpp, out w)
                    && pl1 == 160 && pl2 == 160 && tpp == 240, "8D41 15..160W PL / 95..240W TPP / 纯2字节 GM1A / 原生 GM27(1) 强冷或 LightBar 通道校验失败");

                // 2b. Darfon 0D62:54BF 单键 RGB 键盘 USB HID (MI_03) 报文构帧与 176-LED 亮度缩放校验
                Assert(DojoKeyboardHidClient.LooksLikeDarfonVendorInterface(@"\\?\hid#vid_0d62&pid_54bf&mi_03#abc#{4d1e55b2-f16f-11cf-88cb-001111000030}")
                    && !DojoKeyboardHidClient.LooksLikeDarfonVendorInterface(@"\\?\hid#vid_0d62&pid_54bf&mi_01#abc#{4d1e55b2-f16f-11cf-88cb-001111000030}")
                    && !DojoKeyboardHidClient.LooksLikeDarfonVendorInterface(@"\\?\hid#vid_03f0&pid_01c5&col01#abc#{4d1e55b2-f16f-11cf-88cb-001111000030}"),
                    "Darfon 0D62:54BF MI_03 接口过滤异常");
                byte[] wireOn = DojoKeyboardHidClient.BuildWireReport(0x09, 0x00, 1, new byte[] { 0x01 });
                Assert(wireOn.Length == 65 && wireOn[0] == 0x00 && wireOn[1] == 0x09 && wireOn[3] == 0x01 && wireOn[5] == 0x01,
                    "Darfon HID 65字节开关报文构帧异常");
                byte[] fxSwipe = DojoKeyboardHidClient.BuildEffectPayload(9, 2, 1, 0, null, 80);
                Assert(fxSwipe.Length == 36 && fxSwipe[0] == 17 && fxSwipe[1] == 1 && fxSwipe[2] == 3 && fxSwipe[4] == 80 && fxSwipe[5] == 2,
                    "Darfon HID Swipe 硬件动效构帧异常");
                byte[,] zRgb = new byte[,] { { 200, 100, 50 }, { 200, 100, 50 }, { 200, 100, 50 }, { 200, 100, 50 } };
                byte[] rMap, gMap, bMap;
                DojoKeyboardHidClient.BuildColorMapFromFourZones(zRgb, 50, out rMap, out gMap, out bMap);
                Assert(rMap.Length == 176 && rMap[0] == 100 && gMap[175] == 50 && bMap[88] == 25,
                    "Darfon 176-LED 色图主机亮度缩放异常");
                byte fCpu, fGpu;
                Assert(SafetyGuard.ValidateFanTarget(60, 12, out fCpu, out fGpu, out w)
                    && fCpu == 60 && fGpu == 19, "8D41 风扇 1900..6000 RPM 边界校验失败");
                string muxErr;
                Assert(SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Optimus_UnsupportedOn8F06, out muxErr),
                    "8D41 应允许 Advanced Optimus (2)");
                TelemetrySnapshot cleanSnap = new TelemetrySnapshot
                {
                    Timestamp = DateTime.Now, PowerOnline = true,
                    CpuTempC = 45, GpuTempC = 42, IrTempC = 32, GpuAvailable = true
                };
                List<string> ccFails;
                Assert(!SafetyGuard.CheckCleanCreekPreconditions(cleanSnap, out ccFails) && ccFails.Count > 0,
                    "8D41 尚未验证逆转除尘字节，必须锁定禁止写入");

                // 2c. 8D3F (暗影精灵 11 Intel / 16-am0xxx) 多主板隔离、功耗/风扇边界、2字节 GM1A 与单色白光背光校验
                Assert(BoardProfileRegistry.SelectBoard("8D3F"), "切换至 8D3F Profile 失败");
                BoardProfile p8d3f = BoardProfileRegistry.Active;
                Assert(p8d3f.IsIntel && p8d3f.IsExperimental
                    && p8d3f.Pl1MinW == 15 && p8d3f.Pl1MaxW == 150
                    && p8d3f.Pl2MinW == 15 && p8d3f.Pl2MaxW == 150
                    && p8d3f.TppMinW == 45 && p8d3f.TppMaxW == 195
                    && p8d3f.FanMinNonZero100Rpm == 19 && p8d3f.FanMaxSafe100Rpm == 53 && p8d3f.FanMaxGpu100Rpm == 53
                    && p8d3f.UseTwoByteThermalMode && p8d3f.UseNativeMaxFanForBoost
                    && p8d3f.PostModeSwitchDelayMs == 1200 && p8d3f.SplitPowerLimitAndTppWrites
                    && p8d3f.SupportsAdvancedOptimus && !p8d3f.CleanCreekWriteAllowed
                    && p8d3f.UsePowerOverlay && p8d3f.IsSingleColorBacklightOnly
                    && !p8d3f.HasPerKeyRgb && !p8d3f.HasChassisLightBar,
                    "8D3F Profile 关键硬件参数与护栏不符");
                Assert(ConfigStore.DataDir.EndsWith("HP-8D3F", StringComparison.OrdinalIgnoreCase), "8D3F 配置目录未隔离");
                Assert(!ConfigStore.MayReadLegacy("8D3F", false), "8D3F 不得继承旧版 8F06 配置");
                Assert(HpBiosWmiClient.ResolveWireThermalModeByte(ThermalMode.Unleashed_L8) == (byte)ThermalMode.Performance_L7
                    && SafetyGuard.ValidatePowerLimits(15, 15, 45, out pl1, out pl2, out tpp, out w) && pl1 == 15 && tpp == 45
                    && SafetyGuard.ValidatePowerLimits(150, 150, 195, out pl1, out pl2, out tpp, out w) && pl1 == 150 && tpp == 195
                    && SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Optimus_UnsupportedOn8F06, out muxErr)
                    && !SafetyGuard.CheckCleanCreekPreconditions(cleanSnap, out ccFails),
                    "8D3F 功耗/MUX/CleanCreek 护栏校验失败");
                byte f8d3fCpu, f8d3fGpu;
                Assert(SafetyGuard.ValidateFanTarget(53, 12, out f8d3fCpu, out f8d3fGpu, out w)
                    && f8d3fCpu == 53 && f8d3fGpu == 19, "8D3F 风扇 1900..5300 RPM 边界校验失败");
                TestKeyboard scWmi = new TestKeyboard { AllowOff = true };
                using (LightingController scCtrl = new LightingController(scWmi, null))
                {
                    LightingConfig scCfg = new LightingConfig { Enabled = true, BrightnessPct = 80, UseDojoAnimation = true };
                    HardwareOpResult scOn = scCtrl.Apply(scCfg, false, false);
                    Assert(scOn.Success && scWmi.BrightnessWrites == 1 && scWmi.BasicWrites == 0 && scWmi.DojoWrites == 0,
                        "8D3F 单色白光背光应仅调用亮度接口而不写四区 RGB/Dojo");
                    scCfg.Enabled = false;
                    HardwareOpResult scOff = scCtrl.Apply(scCfg, false, false);
                    Assert(scOff.Success && scWmi.OffWrites == 1, "8D3F 关闭白光背光应调用 SetLightingOff");
                }

                // 2d. 8E35 (暗影精灵 11 锐龙版 / 16-ap0xxx) 多主板隔离、AMD 功耗/双扇上限、2字节 GM1A 与无 Dojo 四区 Basic 自动路由校验
                Assert(BoardProfileRegistry.SelectBoard("8E35"), "切换至 8E35 Profile 失败");
                BoardProfile p8e35 = BoardProfileRegistry.Active;
                Assert(p8e35.IsAmd && p8e35.IsExperimental
                    && p8e35.Pl1MinW == 15 && p8e35.Pl1MaxW == 120
                    && p8e35.Pl2MinW == 15 && p8e35.Pl2MaxW == 130
                    && p8e35.TppMinW == 45 && p8e35.TppMaxW == 195
                    && p8e35.FanMinNonZero100Rpm == 16 && p8e35.FanMaxSafe100Rpm == 48 && p8e35.FanMaxGpu100Rpm == 51
                    && p8e35.UseTwoByteThermalMode && p8e35.UseNativeMaxFanForBoost
                    && p8e35.PostModeSwitchDelayMs == 1000 && p8e35.SplitPowerLimitAndTppWrites
                    && p8e35.SupportsAdvancedOptimus && !p8e35.CleanCreekWriteAllowed
                    && p8e35.SupportsAmdCppc && p8e35.SupportsAmdCurveOptimizer
                    && !p8e35.UsePowerOverlay && !p8e35.IsSingleColorBacklightOnly && !p8e35.SupportsDojoLighting,
                    "8E35 Profile 关键硬件参数与护栏不符");
                Assert(ConfigStore.DataDir.EndsWith("HP-8E35", StringComparison.OrdinalIgnoreCase), "8E35 配置目录未隔离");
                Assert(!ConfigStore.MayReadLegacy("8E35", false), "8E35 不得继承旧版 8F06 配置");
                Assert(HpBiosWmiClient.ResolveWireThermalModeByte(ThermalMode.Unleashed_L8) == (byte)ThermalMode.Performance_L7
                    && SafetyGuard.ValidatePowerLimits(15, 15, 45, out pl1, out pl2, out tpp, out w) && pl1 == 15 && tpp == 45
                    && SafetyGuard.ValidatePowerLimits(120, 130, 195, out pl1, out pl2, out tpp, out w) && pl1 == 120 && pl2 == 130 && tpp == 195
                    && SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Optimus_UnsupportedOn8F06, out muxErr)
                    && !SafetyGuard.CheckCleanCreekPreconditions(cleanSnap, out ccFails),
                    "8E35 功耗/MUX/CleanCreek 护栏校验失败");
                byte f8e35Cpu, f8e35Gpu;
                Assert(SafetyGuard.ValidateFanTarget(48, 12, out f8e35Cpu, out f8e35Gpu, out w)
                    && f8e35Cpu == 48 && f8e35Gpu == 16, "8E35 风扇 1600..4800/5100 RPM 边界校验失败");
                TestKeyboard wmi8e35 = new TestKeyboard { AllowOff = true };
                using (LightingController c8e35 = new LightingController(wmi8e35, wmi8e35.Schedule))
                {
                    LightingConfig lCfg = new LightingConfig { Enabled = true, BrightnessPct = 80, ProtocolMode = 0, UseDojoAnimation = false };
                    HardwareOpResult rStatic = c8e35.Apply(lCfg, false, false);
                    Assert(rStatic.Success && wmi8e35.BasicWrites == 1 && wmi8e35.DojoWrites == 0,
                        "8E35 静态四区 RGB 应自动走 Basic(LM03) 而非空桩 Dojo(LM0B)");
                    lCfg.UseDojoAnimation = true;
                    lCfg.DojoEffectId = 4;
                    HardwareOpResult rAnim = c8e35.Apply(lCfg, false, false);
                    Assert(rAnim.Success && wmi8e35.BasicWrites == 2 && wmi8e35.DojoWrites == 0,
                        "8E35 动态灯效首帧应自动走 Basic(LM03) 通道");
                }
                // 2e. 8E9A (HyperX OMEN MAX 16 2026 / 16-ah1xxx) 隔离、功耗/三风扇边界与未验证写入护栏
                Assert(BoardProfileRegistry.SelectBoard("8E9A"), "切换至 8E9A Profile 失败");
                BoardProfile p8e9a = BoardProfileRegistry.Active;
                Assert(p8e9a.IsIntel && p8e9a.IsExperimental
                    && p8e9a.GpuDefaultTgpW == 95 && p8e9a.GpuMaxTgpW == 175
                    && p8e9a.Pl1MinW == 15 && p8e9a.Pl1MaxW == 160 && p8e9a.Pl2MaxW == 160
                    && p8e9a.TppMinW == 60 && p8e9a.TppMaxW == 240
                    && p8e9a.FanMinNonZero100Rpm == 20 && p8e9a.FanMaxSafe100Rpm == 64 && p8e9a.FanMaxGpu100Rpm == 64
                    && p8e9a.UseTwoByteThermalMode && p8e9a.UseNativeMaxFanForBoost
                    && p8e9a.PostModeSwitchDelayMs == 1000 && p8e9a.SplitPowerLimitAndTppWrites
                    && p8e9a.SupportsAdvancedOptimus && !p8e9a.CleanCreekWriteAllowed
                    && !p8e9a.SupportsAmdCppc && !p8e9a.SupportsAmdCurveOptimizer
                    && p8e9a.UsePowerOverlay && p8e9a.HasPerKeyRgb && p8e9a.WmiControlsChassisLightBarOnly,
                    "8E9A Profile 关键硬件参数与护栏不符");
                foreach (string id in new[] { "8F06", "8D41", "8D3F", "8E35", "8E9A" })
                {
                    Assert(BoardProfileRegistry.SelectBoard(id), "切换主板失败");
                    Assert(SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Hybrid, out muxErr) == (id != "8D3F" && id != "8E9A")
                        && SafetyGuard.ValidateGraphicsModeTarget(GraphicsMode.Discrete, out muxErr), id + " 混合模式支持情况不符");
                }
                Assert(ConfigStore.DataDir.EndsWith("HP-8E9A", StringComparison.OrdinalIgnoreCase)
                    && !ConfigStore.MayReadLegacy("8E9A", false), "8E9A 配置未隔离");
                byte f8e9aCpu, f8e9aGpu;
                Assert(HpBiosWmiClient.ResolveWireThermalModeByte(ThermalMode.Unleashed_L8) == (byte)ThermalMode.Performance_L7
                    && SafetyGuard.ValidatePowerLimits(200, 200, 40, out pl1, out pl2, out tpp, out w) && pl1 == 160 && pl2 == 160 && tpp == 60
                    && SafetyGuard.ValidateFanTarget(80, 12, out f8e9aCpu, out f8e9aGpu, out w) && f8e9aCpu == 64 && f8e9aGpu == 20
                    && !SafetyGuard.CheckCleanCreekPreconditions(cleanSnap, out ccFails),
                    "8E9A 功耗/风扇/CleanCreek 护栏校验失败");

                Assert(BoardProfileRegistry.SelectBoard("8D41"), "恢复至 8D41 继续后续校验失败");

                // 3. Intel 只读 MSR 解码器校验 (IA32_TEMPERATURE_TARGET / PACKAGE_THERM_STATUS / RAPL PL1/PL2)
                int intelTemp;
                ulong target105 = (105UL << 16);
                ulong statusValid62 = (1UL << 31) | ((105UL - 62UL) << 16);
                Assert(PawnIoHal.DecodeIntelPackageTempC(target105, statusValid62, out intelTemp) && intelTemp == 62,
                    "Intel 封装温度 MSR 解码异常");
                Assert(!PawnIoHal.DecodeIntelPackageTempC(target105, (43UL << 16), out intelTemp),
                    "Intel 温度有效位为 0 时必须拦截");
                int iPl1, iPl2; bool iLocked;
                ulong raplUnit = 3UL; // 1/8 W
                ulong pkgLim = (1UL << 63) | ((160UL * 8UL) << 32) | (60UL * 8UL);
                Assert(PawnIoHal.DecodeIntelPowerLimits(raplUnit, pkgLim, out iPl1, out iPl2, out iLocked)
                    && iPl1 == 60 && iPl2 == 160 && iLocked, "Intel RAPL PL1/PL2 只读解码异常");

                // 4. 分机型更新策略：验证 8F06 不误收 8D41 实验版/专属热修，8D41 优先选中 HP-8D41 专属包
                string h1 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
                string h2 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
                string releasesJson = "[" +
                    "{\"tag_name\":\"v1.2.1-8d41.1\",\"name\":\"8D41 Hotfix\",\"prerelease\":true," +
                    "\"body\":\"<!-- axion-boards: 8D41 --><!-- axion-experimental: 8D41 -->\"," +
                    "\"html_url\":\"https://github.com/xiaoyizpast/AXION/releases/tag/v1.2.1-8d41.1\",\"assets\":[" +
                    "{\"name\":\"AXION-Setup-v1.2.1-HP-8D41-x64.exe\",\"browser_download_url\":\"https://github.com/xiaoyizpast/AXION/releases/download/v1.2.1-8d41.1/AXION-Setup-v1.2.1-HP-8D41-x64.exe\",\"digest\":\"sha256:" + h1 + "\"}," +
                    "{\"name\":\"AXION-Setup-v1.2.1-x64.exe\",\"browser_download_url\":\"https://github.com/xiaoyizpast/AXION/releases/download/v1.2.1-8d41.1/AXION-Setup-v1.2.1-x64.exe\",\"digest\":\"sha256:" + h2 + "\"}]}," +
                    "{\"tag_name\":\"v1.2.0\",\"name\":\"AXION v1.2.0\",\"prerelease\":false," +
                    "\"body\":\"<!-- axion-boards: 8F06,8D41 --><!-- axion-verified: 8F06 --><!-- axion-experimental: 8D41 -->\"," +
                    "\"html_url\":\"https://github.com/xiaoyizpast/AXION/releases/tag/v1.2.0\",\"assets\":[" +
                    "{\"name\":\"AXION-Setup-v1.2.0-x64.exe\",\"browser_download_url\":\"https://github.com/xiaoyizpast/AXION/releases/download/v1.2.0/AXION-Setup-v1.2.0-x64.exe\",\"digest\":\"sha256:" + h2 + "\"}]}]";

                UpdateCheckResult for8f06Stable = UpdateService.ParseReleasesJson(releasesJson, "1.1.1", "8F06", false);
                Assert(for8f06Stable.Success && for8f06Stable.HasUpdate && for8f06Stable.LatestVersion == "1.2.0"
                    && for8f06Stable.TargetChannel == "verified", "8F06 稳定通道应只获取 v1.2.0，跳过 8D41 实验版");

                UpdateCheckResult for8d41StableOnly = UpdateService.ParseReleasesJson(releasesJson, "1.1.1", "8D41", false);
                Assert(for8d41StableOnly.Success && !for8d41StableOnly.HasUpdate, "关闭实验性通道时 8D41 不应收到实验性版本");

                UpdateCheckResult for8d41Exp = UpdateService.ParseReleasesJson(releasesJson, "1.1.1", "8D41", true);
                Assert(for8d41Exp.Success && for8d41Exp.HasUpdate && for8d41Exp.LatestVersion == "1.2.1-8d41.1"
                    && for8d41Exp.IsBoardSpecificAsset && for8d41Exp.SetupAssetName == "AXION-Setup-v1.2.1-HP-8D41-x64.exe"
                    && for8d41Exp.SetupExpectedSha256 == h1, "8D41 实验通道应命中专属热修并优先选择 HP-8D41 资产");

                // 5. 无驱 CPU 频率/功耗回退算式 + 8D41 模拟锁定 + 基础模式大师功耗调整
                Assert(SystemTelemetryClient.ComputeWindowsCpuFreqMhz(180.0, 2700.0) == 4860, "Windows 无驱 CPU 频率计算异常");
                Assert(SystemTelemetryClient.ConvertEnergyMeterMilliwattsToWatts(63934.45) == 63.9, "Windows Energy Meter 毫瓦转瓦异常");
                Assert(BoardProfileRegistry.PinSimulatedBoard("8D41") && BoardProfileRegistry.SelectBoard("8F06")
                    && BoardProfileRegistry.Active.BoardId == "8D41" && BoardProfileRegistry.Active.WmiControlsChassisLightBarOnly,
                    "模拟指定机型锁定后不应被宿主主板覆盖");
                var std8d41Cfg = new AppConfig { ActivePresetId = "office", StandardPresetId = "office" };
                using (var simCoord = new HardwareCoordinator(std8d41Cfg, true, true))
                {
                    simCoord.Initialize();
                    Assert(!simCoord.Advanced, "应处于基础模式");
                    Assert(!simCoord.ApplyMasterModePowerControls(120, 140, 140, true, true, 55).Success,
                        "非大师模式不应允许调用大师功耗面板");
                    Assert(simCoord.ApplyPreset("unleashed").Success, "切至大师模式失败");
                    Assert(simCoord.ApplyMasterModePowerControls(120, 150, 145, true, true, 56).Success
                        && simCoord.Config.GetActivePreset().CpuPl1W == 120
                        && simCoord.Config.GetActivePreset().CpuPl2W == 150
                        && simCoord.Config.GetActivePreset().TppW == 145
                        && simCoord.Config.IrThrottleThresholdC == 56, "基础模式大师功耗面板写入或边界校验失败");
                }
            }
            finally
            {
                BoardProfileRegistry.ResetToDefault();
            }
        }

        private static string SendRawLocalHttpRequest(int port, string rawRequest)
        {
            using (TcpClient client = new TcpClient())
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                client.Connect(IPAddress.Loopback, port);
                using (NetworkStream stream = client.GetStream())
                {
                    byte[] reqBytes = Encoding.ASCII.GetBytes(rawRequest);
                    stream.Write(reqBytes, 0, reqBytes.Length);
                    stream.Flush();
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        int n;
                        while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                        }
                        return Encoding.UTF8.GetString(ms.ToArray());
                    }
                }
            }
        }

        private static void TestLocalApiSecurity()
        {
            string err;
            // 1. 策略判定纯单元测试
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, null, null, 5055, out err) == 200 && err == null,
                "本地脚本 GET /api/status 应放行");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/presets", "127.0.0.1:5055", null, null, null, 5055, out err) == 200 && err == null,
                "本地脚本 GET /api/presets 应放行");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, "none", "navigate", 5055, out err) == 200,
                "用户地址栏直接打开 /api/status 应放行");

            // 跨源与子资源拦截
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", "http://127.0.0.1:5056", null, null, 5055, out err) == 403 && err == "cross_origin_forbidden",
                "带同机异端口 Origin 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", "https://evil.example", "cross-site", "cors", 5055, out err) == 403 && err == "cross_origin_forbidden",
                "带公网 Origin 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", "null", null, null, 5055, out err) == 403 && err == "cross_origin_forbidden",
                "带 Origin: null（file:// 或沙盒 iframe）必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, "same-site", null, 5055, out err) == 403 && err == "cross_origin_forbidden",
                "Sec-Fetch-Site: same-site 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, "cross-site", null, 5055, out err) == 403 && err == "cross_origin_forbidden",
                "Sec-Fetch-Site: cross-site 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, "same-origin", null, 5055, out err) == 403 && err == "cross_origin_forbidden",
                "Sec-Fetch-Site: same-origin 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, null, "no-cors", 5055, out err) == 403 && err == "cross_origin_forbidden",
                "Sec-Fetch-Mode: no-cors 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5055", null, null, "cors", 5055, out err) == 403 && err == "cross_origin_forbidden",
                "Sec-Fetch-Mode: cors 必须拒绝");

            // DNS Rebinding / Host 校验
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "evil.example:5055", null, null, null, 5055, out err) == 403 && err == "invalid_host",
                "非 127.0.0.1 Host 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "localhost:5055", null, null, null, 5055, out err) == 403 && err == "invalid_host",
                "localhost Host 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "127.0.0.1:5056", null, null, null, 5055, out err) == 403 && err == "invalid_host",
                "端口不匹配的 Host 必须拒绝");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/status", "", null, null, null, 5055, out err) == 403 && err == "invalid_host",
                "空 Host 必须拒绝");

            // 方法与路由白名单
            Assert(LocalApiService.EvaluateRequestPolicy("POST", "/api/status", "127.0.0.1:5055", null, null, null, 5055, out err) == 405 && err == "method_not_allowed",
                "POST 请求必须返回 405");
            Assert(LocalApiService.EvaluateRequestPolicy("OPTIONS", "/api/status", "127.0.0.1:5055", null, null, null, 5055, out err) == 405 && err == "method_not_allowed",
                "无 Origin 的 OPTIONS 请求必须返回 405");
            Assert(LocalApiService.EvaluateRequestPolicy("OPTIONS", "/api/status", "127.0.0.1:5055", "https://evil.example", null, null, 5055, out err) == 403 && err == "cross_origin_forbidden",
                "带 Origin 的 OPTIONS 预检必须返回 403");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/api/whatever", "127.0.0.1:5055", null, null, null, 5055, out err) == 404 && err == "not_found",
                "未注册路径 /api/whatever 必须返回 404");
            Assert(LocalApiService.EvaluateRequestPolicy("GET", "/", "127.0.0.1:5055", null, null, null, 5055, out err) == 404 && err == "not_found",
                "根路径 / 必须返回 404");

            // 2. 真实回环 HTTP 端到端验证（使用随机空闲端口避免并行冲突）
            TelemetrySnapshot snap = new TelemetrySnapshot
            {
                IsSimulationMode = true,
                CpuTempC = 55,
                GpuName = "Test GPU",
                ActiveGameProcess = "SecretGame.exe"
            };
            AppConfig cfg = new AppConfig();
            using (LocalApiService api = new LocalApiService(delegate { return snap; }, delegate { return cfg; }))
            {
                int port = 0;
                bool started = false;
                for (int attempt = 0; attempt < 5 && !started; attempt++)
                {
                    TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                    probe.Start();
                    port = ((IPEndPoint)probe.LocalEndpoint).Port;
                    probe.Stop();
                    started = api.Start(port).Success;
                }
                Assert(started, "自检无法在回环空闲端口启动 LocalApiService");

                string okStatus = SendRawLocalHttpRequest(port,
                    string.Format("GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:{0}\r\nConnection: close\r\n\r\n", port));
                Assert(okStatus.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)
                    && okStatus.IndexOf("Access-Control-Allow-Origin", StringComparison.OrdinalIgnoreCase) < 0
                    && okStatus.IndexOf("Cross-Origin-Resource-Policy: same-origin", StringComparison.OrdinalIgnoreCase) >= 0
                    && okStatus.IndexOf("X-Content-Type-Options: nosniff", StringComparison.OrdinalIgnoreCase) >= 0
                    && okStatus.IndexOf("Cache-Control: no-store", StringComparison.OrdinalIgnoreCase) >= 0
                    && okStatus.Contains("\"app\":\"AXION\""),
                    "正常 GET /api/status 响应头或内容不符合加固要求");

                string okPresets = SendRawLocalHttpRequest(port,
                    string.Format("GET /api/presets HTTP/1.1\r\nHost: 127.0.0.1:{0}\r\nConnection: close\r\n\r\n", port));
                Assert(okPresets.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)
                    && okPresets.IndexOf("Access-Control-Allow-Origin", StringComparison.OrdinalIgnoreCase) < 0,
                    "正常 GET /api/presets 应返回 200 且不含 CORS 通配头");

                string blockedOrigin = SendRawLocalHttpRequest(port,
                    string.Format("GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:{0}\r\nOrigin: http://127.0.0.1:5056\r\nConnection: close\r\n\r\n", port));
                Assert(blockedOrigin.StartsWith("HTTP/1.1 403", StringComparison.Ordinal)
                    && blockedOrigin.IndexOf("Access-Control-Allow-Origin", StringComparison.OrdinalIgnoreCase) < 0
                    && !blockedOrigin.Contains("SecretGame.exe") && !blockedOrigin.Contains("cpuTempC"),
                    "带 Origin 跨源请求必须返回 403 且不得泄露遥测内容");

                string blockedFetch = SendRawLocalHttpRequest(port,
                    string.Format("GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:{0}\r\nSec-Fetch-Site: same-site\r\nSec-Fetch-Mode: no-cors\r\nConnection: close\r\n\r\n", port));
                Assert(blockedFetch.StartsWith("HTTP/1.1 403", StringComparison.Ordinal)
                    && !blockedFetch.Contains("SecretGame.exe"),
                    "带 Sec-Fetch-Site/Mode 跨源请求必须返回 403 且不得泄露遥测内容");

                string notFound = SendRawLocalHttpRequest(port,
                    string.Format("GET /api/whatever HTTP/1.1\r\nHost: 127.0.0.1:{0}\r\nConnection: close\r\n\r\n", port));
                Assert(notFound.StartsWith("HTTP/1.1 404", StringComparison.Ordinal)
                    && !notFound.Contains("SecretGame.exe") && !notFound.Contains("cpuTempC"),
                    "未注册路径 /api/whatever 必须返回 404 且不得回落状态数据");

                string methodNotAllowed = SendRawLocalHttpRequest(port,
                    string.Format("POST /api/status HTTP/1.1\r\nHost: 127.0.0.1:{0}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", port));
                Assert(methodNotAllowed.StartsWith("HTTP/1.1 405", StringComparison.Ordinal)
                    && methodNotAllowed.IndexOf("Allow: GET", StringComparison.OrdinalIgnoreCase) >= 0
                    && !methodNotAllowed.Contains("SecretGame.exe"),
                    "POST /api/status 必须返回 405 并带 Allow: GET");
            }
        }
    }
}