using System;
using System.Collections.Generic;
using System.Diagnostics;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    /// <summary>
    /// 懒人全自动场景引擎：
    ///   1. 游戏自动加速感知：检测到游戏启动 -> 自动切预设/最高刷新率/锁 Win 键/弹浮窗；退出 5 秒后自动还原；
    ///   2. 插拔电自动联动：拔电自动省电静音 + 60Hz + EcoQoS，插电自动恢复均衡/最高刷新率；
    ///   3. 低电量自动护航：离电低于阈值自动切超静音 + 60Hz；
    ///   4. 一键快捷复合操作（一键开黑 / 一键图书馆静音 / 一键降温清理）。
    /// </summary>
    public class AutomationEngine
    {
        private readonly object _lock = new object();
        private bool _inGameBoost;
        private string _activeGameName = "";
        private string _preGamePresetId = "";
        private int _preGameHz = 0;
        private bool _preGameWinLock = false;
        private bool _preGameOverlay = false;
        private int _gameMissingSeconds = 0;
        private bool _lowBatteryTripped = false;

        public string ActiveGameProcess { get { lock (_lock) { return _activeGameName; } } }
        public bool InGameBoost { get { lock (_lock) { return _inGameBoost; } } }

        public void Tick(HardwareCoordinator coord, TelemetrySnapshot snap)
        {
            if (coord == null || snap == null) return;
            AutomationConfig ac = coord.Config.Automation;
            if (ac == null || !ac.Enabled)
            {
                if (_inGameBoost) ExitGameBoost(coord);
                return;
            }

            // 1. 低电量自动护航（离电且电量 <= 阈值）
            if (ac.LowBatteryGuardEnabled && !snap.PowerOnline)
            {
                if (!_lowBatteryTripped && snap.BatteryPercent > 0 && snap.BatteryPercent <= ac.LowBatteryThresholdPct)
                {
                    _lowBatteryTripped = true;
                    coord.ApplyPreset("eco", "低电量自动护航 (" + snap.BatteryPercent + "%)");
                    TrySwitchLowestRefreshRate(coord);
                }
                else if (_lowBatteryTripped && snap.BatteryPercent >= ac.LowBatteryThresholdPct + 6)
                {
                    _lowBatteryTripped = false;
                }
            }
            else if (snap.PowerOnline)
            {
                _lowBatteryTripped = false;
            }

            // 2. 游戏自动加速感知
            if (ac.GameAutoBoostEnabled && ac.GameProcessNames != null && ac.GameProcessNames.Count > 0)
            {
                string found = FindRunningGameProcess(ac.GameProcessNames);
                if (!string.IsNullOrEmpty(found))
                {
                    _gameMissingSeconds = 0;
                    if (!_inGameBoost)
                    {
                        EnterGameBoost(coord, ac, found, snap);
                    }
                    else
                    {
                        lock (_lock) { _activeGameName = found; }
                    }
                }
                else if (_inGameBoost)
                {
                    _gameMissingSeconds += 3; // Tick 每 3 秒调用一次
                    if (_gameMissingSeconds >= 6)
                    {
                        ExitGameBoost(coord);
                    }
                }
            }
            else if (_inGameBoost)
            {
                ExitGameBoost(coord);
            }
        }

        public void HandlePowerLineChanged(HardwareCoordinator coord, bool isOnline)
        {
            if (coord == null) return;
            AutomationConfig ac = coord.Config.Automation;
            if (ac == null || !ac.Enabled || !ac.AutoAcBatterySwitch) return;

            if (isOnline)
            {
                string target = string.IsNullOrEmpty(coord.Config.AcPresetId) ? "balanced" : coord.Config.AcPresetId;
                coord.ApplyPreset(target, "已接入电源 · 自动恢复");
                if (ac.AcAutoMaxHz) TrySwitchHighestRefreshRate(coord);
            }
            else
            {
                string target = string.IsNullOrEmpty(coord.Config.BatteryPresetId) ? "eco" : coord.Config.BatteryPresetId;
                coord.ApplyPreset(target, "已切换电池 · 自动续航");
                if (ac.BatteryAuto60Hz) TrySwitchLowestRefreshRate(coord);
                if (ac.BatteryAutoEcoQoS && !coord.Config.EcoQoS.Enabled)
                {
                    coord.Config.EcoQoS.Enabled = true;
                    coord.SaveConfigQuiet();
                }
            }
        }

        private void EnterGameBoost(HardwareCoordinator coord, AutomationConfig ac, string procName, TelemetrySnapshot snap)
        {
            lock (_lock)
            {
                _inGameBoost = true;
                _activeGameName = procName;
                _preGamePresetId = coord.Config.ActivePresetId;
                _preGameHz = snap.CurrentRefreshRateHz;
                _preGameWinLock = coord.Config.WinLockEnabled;
                _preGameOverlay = coord.Config.Overlay.Enabled;
            }

            string targetPreset = string.IsNullOrEmpty(ac.GamePresetId) ? "gpu_priority" : ac.GamePresetId;
            AppLogger.Audit("AUTO", string.Format("检测到游戏进程 [{0}] 启动，自动开启游戏加速 -> {1}", procName, targetPreset));
            coord.ApplyPreset(targetPreset, "游戏加速 · " + procName);
            if (ac.GameAutoMaxHz) TrySwitchHighestRefreshRate(coord);
            if (ac.GameAutoWinLock && !coord.Config.WinLockEnabled) coord.SetWinKeyLock(true);
            if (ac.GameAutoOverlay && !coord.Config.Overlay.Enabled) coord.SetOverlayEnabled(true);
        }

        private void ExitGameBoost(HardwareCoordinator coord)
        {
            string restorePreset;
            int restoreHz;
            bool restoreWinLock;
            bool restoreOverlay;
            string oldGame;
            lock (_lock)
            {
                if (!_inGameBoost) return;
                _inGameBoost = false;
                oldGame = _activeGameName;
                _activeGameName = "";
                restorePreset = _preGamePresetId;
                restoreHz = _preGameHz;
                restoreWinLock = _preGameWinLock;
                restoreOverlay = _preGameOverlay;
            }

            AppLogger.Audit("AUTO", string.Format("游戏进程 [{0}] 已退出，自动还原日常模式 -> {1}", oldGame, restorePreset));
            if (!string.IsNullOrEmpty(restorePreset))
                coord.ApplyPreset(restorePreset, "游戏结束 · 已自动还原");
            if (restoreHz > 0 && !coord.IsSimulationMode && !ShouldSkipRefreshSwitchForExternalMonitor(coord))
                SystemTelemetryClient.SetRefreshRateHz(restoreHz);
            if (coord.Config.WinLockEnabled != restoreWinLock)
                coord.SetWinKeyLock(restoreWinLock);
            if (coord.Config.Overlay.Enabled != restoreOverlay)
                coord.SetOverlayEnabled(restoreOverlay);
        }

        public static bool ShouldSkipRefreshSwitchForExternalMonitor(HardwareCoordinator coord)
        {
            if (coord != null && coord.Config != null && coord.Config.Automation != null
                && coord.Config.Automation.SkipRefreshSwitchWithExternalMonitor
                && SystemTelemetryClient.HasExternalDisplayConnected())
            {
                AppLogger.Info("DISPLAY", "检测到外接显示器（含仅第二屏幕/多屏模式），已自动跳过自动切换刷新率以防黑屏重握");
                return true;
            }
            return false;
        }

        public static void TrySwitchHighestRefreshRate(HardwareCoordinator coord)
        {
            if (coord.IsSimulationMode || ShouldSkipRefreshSwitchForExternalMonitor(coord)) return;
            List<int> rates = SystemTelemetryClient.GetSupportedRefreshRatesHz();
            if (rates.Count > 0) SystemTelemetryClient.SetRefreshRateHz(rates[rates.Count - 1]);
        }

        public static void TrySwitchLowestRefreshRate(HardwareCoordinator coord)
        {
            if (coord.IsSimulationMode || ShouldSkipRefreshSwitchForExternalMonitor(coord)) return;
            List<int> rates = SystemTelemetryClient.GetSupportedRefreshRatesHz();
            if (rates.Count > 0) SystemTelemetryClient.SetRefreshRateHz(SystemTelemetryClient.PickPreferredLowRefreshRateHz(rates));
        }

        private static string FindRunningGameProcess(List<string> watchList)
        {
            HashSet<string> targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < watchList.Count; i++)
            {
                string n = ProcessOptimizerService.NormalizeProcName(watchList[i]);
                if (!string.IsNullOrEmpty(n)) targets.Add(n);
            }
            if (targets.Count == 0) return null;

            Process[] procs = Process.GetProcesses();
            string hit = null;
            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    if (hit == null && targets.Contains(procs[i].ProcessName))
                        hit = procs[i].ProcessName;
                }
                catch { }
                finally { try { procs[i].Dispose(); } catch { } }
            }
            return hit;
        }
    }
}
