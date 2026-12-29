using System;
using System.Management;
using AXION.Models;
using AXION.Services;

namespace AXION.Hardware
{
    public class HpBiosSettingsSnapshot
    {
        public string BatteryHealthManager { get; set; }
        public string AdaptiveBatteryExtender { get; set; }
        public string AdaptiveBatteryStatus { get; set; }
        public string FanAlwaysOn { get; set; }
        public string KeyboardBacklightTimeout { get; set; }
    }

    /// <summary>
    /// root\HP\InstrumentedBIOS 客户端。
    /// 实机已验证：设置 Battery Health Manager 无需密码且实时翻转 EC 0x51.1 (EBHM)，无需重启！
    /// </summary>
    public class HpBiosSettingsClient
    {
        public const string SettingBatteryHealthManager = "Battery Health Manager";
        public const string ValueBhmOn = "Maximize my battery health On";
        public const string ValueBhmOff = "Maximize my battery health Off";
        public const string SettingFanAlwaysOn = "Fan Always On";
        public const string SettingKeyboardTimeout = "Keyboard Backlight Timeout";

        private readonly ChannelCircuitBreaker _breaker = new ChannelCircuitBreaker("HP_InstrumentedBIOS", 3);
        private readonly object _lock = new object();
        private bool _available;

        public ChannelCircuitBreaker Breaker { get { return _breaker; } }
        public bool IsAvailable { get { lock (_lock) { return _available; } } }

        public bool TryReadSnapshot(out HpBiosSettingsSnapshot snap)
        {
            snap = new HpBiosSettingsSnapshot
            {
                BatteryHealthManager = "--",
                AdaptiveBatteryExtender = "--",
                AdaptiveBatteryStatus = "--",
                FanAlwaysOn = "--",
                KeyboardBacklightTimeout = "--"
            };

            string blocked;
            if (!_breaker.AllowAttempt(out blocked)) return false;

            lock (_lock)
            {
                try
                {
                    ManagementScope scope = new ManagementScope(@"root\HP\InstrumentedBIOS");
                    scope.Options.Timeout = TimeSpan.FromSeconds(3);
                    scope.Connect();
                    EnumerationOptions opts = new EnumerationOptions
                    {
                        Timeout = TimeSpan.FromSeconds(3),
                        ReturnImmediately = true,
                        Rewindable = false
                    };
                    string query = "SELECT Name, CurrentValue, Value FROM HP_BIOSSetting WHERE " +
                        "Name = 'Battery Health Manager' OR " +
                        "Name = 'Adaptive Battery Extender' OR " +
                        "Name = 'Adaptive Battery Extender Status' OR " +
                        "Name = 'Fan Always On' OR " +
                        "Name = 'Keyboard Backlight Timeout'";
                    int found = 0;
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope, new ObjectQuery(query), opts))
                    using (ManagementObjectCollection col = s.Get())
                    {
                        foreach (ManagementObject mo in col)
                        {
                            using (mo)
                            {
                                string name = SafeString(mo, "Name");
                                string val = SafeString(mo, "CurrentValue");
                                if (string.IsNullOrEmpty(val)) val = SafeString(mo, "Value");
                                if (string.Equals(name, SettingBatteryHealthManager, StringComparison.OrdinalIgnoreCase))
                                { snap.BatteryHealthManager = val; found++; }
                                else if (string.Equals(name, "Adaptive Battery Extender", StringComparison.OrdinalIgnoreCase))
                                { snap.AdaptiveBatteryExtender = val; found++; }
                                else if (string.Equals(name, "Adaptive Battery Extender Status", StringComparison.OrdinalIgnoreCase))
                                { snap.AdaptiveBatteryStatus = val; found++; }
                                else if (string.Equals(name, SettingFanAlwaysOn, StringComparison.OrdinalIgnoreCase))
                                { snap.FanAlwaysOn = val; found++; }
                                else if (string.Equals(name, SettingKeyboardTimeout, StringComparison.OrdinalIgnoreCase))
                                { snap.KeyboardBacklightTimeout = val; found++; }
                            }
                        }
                    }
                    _available = (found > 0);
                    if (_available) _breaker.RecordSuccess();
                    return _available;
                }
                catch (Exception ex)
                {
                    _available = false;
                    _breaker.RecordFailure(ex.Message);
                    return false;
                }
            }
        }

        public HardwareOpResult SetBatteryHealthCare(bool enableMaxHealth)
        {
            string val = enableMaxHealth ? ValueBhmOn : ValueBhmOff;
            HardwareOpResult res = SetSetting(SettingBatteryHealthManager, val);
            if (res.Success)
            {
                AppLogger.Audit("BIOS", string.Format("Battery Health Manager 已设为 \"{0}\"（实时同步 EC 0x51.1 EBHM）", val));
            }
            return res;
        }

        public HardwareOpResult SetSetting(string name, string value)
        {
            string blocked;
            if (!_breaker.AllowAttempt(out blocked))
                return HardwareOpResult.Fail(blocked);

            lock (_lock)
            {
                try
                {
                    ManagementScope scope = new ManagementScope(@"root\HP\InstrumentedBIOS");
                    scope.Connect();
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM HP_BIOSSettingInterface")))
                    using (ManagementObjectCollection col = s.Get())
                    {
                        foreach (ManagementObject mo in col)
                        {
                            using (mo)
                            using (ManagementBaseObject inParams = mo.GetMethodParameters("SetBIOSSetting"))
                            {
                                inParams["Name"] = name;
                                inParams["Password"] = "<utf-16/>";
                                inParams["Value"] = value;
                                using (ManagementBaseObject outParams = mo.InvokeMethod("SetBIOSSetting", inParams, null))
                                {
                                    uint rc = Convert.ToUInt32(outParams["Return"]);
                                    if (rc == 0)
                                    {
                                        _available = true;
                                        _breaker.RecordSuccess();
                                        return HardwareOpResult.Ok(string.Format("BIOS 设置 {0} 已更新为 {1}", name, value));
                                    }
                                    string err = string.Format("SetBIOSSetting({0}={1}) 返回错误码 {2}", name, value, rc);
                                    AppLogger.Warn("BIOS", err);
                                    return HardwareOpResult.Fail("修改 BIOS 设置失败（请检查是否设置了 BIOS 密码）", err);
                                }
                            }
                        }
                    }
                    return HardwareOpResult.Fail("未找到 HP_BIOSSettingInterface 接口");
                }
                catch (Exception ex)
                {
                    _breaker.RecordFailure(ex.Message);
                    return HardwareOpResult.Fail("访问 root\\HP\\InstrumentedBIOS 异常", ex.Message);
                }
            }
        }

        private static string SafeString(ManagementObject mo, string prop)
        {
            try
            {
                object v = mo[prop];
                return v != null ? v.ToString() : "";
            }
            catch { return ""; }
        }
    }
}
