using AXION.Hardware;

namespace AXION.Services
{
    /// <summary>
    /// GM2A 功耗/温度读回缓存。未安装 PawnIO 时 CPU 温度只来自这里，
    /// 单次 WMI 瞬时失败不能把温度清零并触发会话中止：失败后下一秒重试，
    /// 期间沿用最近一次有效值，超过 MaxAgeMs 仍未恢复才判定为失联。
    /// </summary>
    internal sealed class PowerReadbackCache
    {
        internal const long MaxAgeMs = 5000;
        private HpWmiPowerReadback _value;
        private long _storedAtMs;

        internal bool NeedsRetry { get; private set; }

        internal void Store(bool success, HpWmiPowerReadback value, long nowMs)
        {
            NeedsRetry = !success || value == null;
            if (NeedsRetry) return;
            _value = value;
            _storedAtMs = nowMs;
        }

        internal HpWmiPowerReadback Get(long nowMs)
        {
            return _value != null && nowMs - _storedAtMs <= MaxAgeMs ? _value : null;
        }
    }
}
