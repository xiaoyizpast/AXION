using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;
using Omen8F06Hub.Services;

namespace Omen8F06Hub.Tests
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

        public static bool RunAllInProcess(out string report)
        {
            List<TestCaseResult> results = new List<TestCaseResult>();
            RunTest(results, "1. SafetyGuard 功耗墙边界与 0xFF 哨兵防护", TestPowerLimitBounds);
            RunTest(results, "2. SafetyGuard 风扇 100-RPM 负值/低速反弹/5400 上限钳位", TestFanBounds);
            RunTest(results, "3. SafetyGuard 9955HX CPPC 边界与线性频率估算", TestCppcBounds);
            RunTest(results, "4. SafetyGuard RTX 5060 超频边界与官方枚举校验", TestGpuAndMuxBounds);
            RunTest(results, "5. SafetyGuard 9955HX CO 负压编码与双 CCD 分核位域", TestCoEncoding);
            RunTest(results, "6. SafetyGuard CleanCreek 5 项安全前置守卫", TestCleanCreekPreconditions);
            RunTest(results, "7. ChannelCircuitBreaker 连续 3 次失败防风暴熔断与恢复", TestCircuitBreaker);
            RunTest(results, "8. FanCurveEngine 官方三档迟滞表与 95°C/87°C 高温熔断", TestFanCurveAndEmergency);
            RunTest(results, "9. Lighting Dojo 40 组合位域黄金表与亮度映射", TestDojoLightingGoldenTable);
            RunTest(results, "10. AppConfig 越界净化、单调曲线校验与 JSON 往返", TestConfigSanitizeRoundTrip);
            RunTest(results, "11. HardwareCoordinator 全流程模拟模式集成（预设/除尘/CO/安全退出）", TestSimulatedCoordinatorFlow);
            RunTest(results, "12. 零 EC 抢占安全（AMD SMN 温度解码 / 4s 电源防抖 / 多屏防黑屏默认策略）", TestZeroEcConflictAndPowerDebounce);

            int pass = 0;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("======================================================================");
            sb.AppendLine("  OMEN 8F06 Hub 内置安全与核心算法自动化自检报告");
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
            Assert(c == HardwareConstants.GpuCoreOcMaxMhz, "RTX 5060 核心偏移必须硬钳 +200 MHz");
            Assert(m == HardwareConstants.GpuMemOcMaxMhz, "RTX 5060 显存偏移必须硬钳 +400 MHz");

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
            bool prevSuppress = ConfigStore.SuppressDiskWrites;
            ConfigStore.SuppressDiskWrites = true;
            try
            {
                AppConfig cfg = new AppConfig { ForceSimulationMode = true };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true))
                {
                    coord.Initialize();
                    Assert(coord.IsSimulationMode, "必须运行于安全模拟模式");
                    Assert(coord.ApplyPreset("gpu_priority").Success && coord.Latest.ActivePl1W == 45 && coord.Latest.GpuEnforcedLimitW == 115, "GPU优先预设模拟遥测不匹配");
                    Assert(coord.ApplyPreset("unleashed").Success, "模拟切大师预设失败");
                    Assert(coord.Latest.ActivePl1W == 105 && coord.Latest.GpuEnforcedLimitW == 115, "大师预设模拟遥测不匹配");
                    Assert(coord.ApplyGpuClockLimit(1800).Success && coord.Latest.GpuClockLimitMhz == 1800, "GPU 频率上限 1800 MHz 模拟设置失败");
                    Assert(coord.ApplyGpuClockLimit(0).Success && coord.Latest.GpuClockLimitMhz == 0, "GPU 频率上限还原失败");
                    Assert(coord.ExecuteQuickAction("game_ready").Success, "一键开黑快捷操作失败");
                    Assert(coord.AdjustFanSpeedStep(5).Success, "局内风扇 +500 RPM 调整失败");
                    Assert(coord.AdjustFanSpeedStep(-99).Success && coord.Config.GetActivePreset().ManualFanCpu100Rpm == HardwareConstants.FanMinNonZero100Rpm, "局内风扇降速下限钳位失败");
                    Assert(coord.ToggleMaxCoolFan().Success && coord.Config.GetActivePreset().ManualFanCpu100Rpm == 50, "一键强冷切换失败");
                    Assert(coord.ToggleMaxCoolFan().Success && coord.Config.GetActivePreset().FanModeInt != (int)FanControlMode.ManualFixed, "一键退出强冷恢复曲线失败");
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
            finally
            {
                ConfigStore.SuppressDiskWrites = prevSuppress;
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
            Assert(legacyV1.SchemaVersion == 2 && !legacyV1.Automation.BatteryAuto60Hz && !legacyV1.Automation.AcAutoMaxHz
                && !legacyV1.Automation.GameAutoMaxHz && legacyV1.Automation.SkipRefreshSwitchWithExternalMonitor
                && legacyV1.FindPreset("eco").TargetRefreshRateHz == 0, "旧版 v1 配置自动迁移防黑屏策略失败");
        }
    }
}