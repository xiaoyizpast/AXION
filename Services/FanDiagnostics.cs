using System;

namespace AXION.Services
{
    // Check only successful, fresh RPM reads after the motors have had time to settle.
    internal sealed class FanReadback
    {
        private DateTime _sent;
        private int _misses;
        private int _retries;
        public bool Mismatch { get; private set; }
        public int Retries { get { return _retries; } }

        public void Reset(DateTime now)
        {
            _sent = now; _misses = _retries = 0;
            Mismatch = false;
        }

        public bool ShouldReassert(DateTime now, int cpu100, int gpu100, int cpuRpm, int gpuRpm)
        {
            if ((now - _sent).TotalSeconds < 5 || (cpu100 == 0 && gpu100 == 0)) return false;
            if ((cpu100 > 0 && cpuRpm < 0) || (gpu100 > 0 && gpuRpm < 0)) return false;
            bool slow = (cpu100 > 0 && cpuRpm + 650 < cpu100 * 100) ||
                        (gpu100 > 0 && gpuRpm + 650 < gpu100 * 100);
            bool fast = (cpu100 > 0 && cpuRpm - 650 > cpu100 * 100) ||
                        (gpu100 > 0 && gpuRpm - 650 > gpu100 * 100);
            if (!slow && !fast) { Reset(now); return false; }
            if (++_misses < 2) return false;
            Mismatch = true;
            // Do not fight a firmware decision to run faster. Bound retries per target.
            if (!slow || _retries >= 2) return false;
            _retries++; _misses = 0; _sent = now;
            return true;
        }
    }

}
