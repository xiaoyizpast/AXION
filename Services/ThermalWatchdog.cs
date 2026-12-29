using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using AXION.Hardware;
using AXION.Models;

namespace AXION.Services
{
    // One companion per live session. It never runs a competing fan curve.
    // Only the in-process controller gets to issue manual commands while healthy.
    internal sealed class ThermalWatchdog : IDisposable
    {
        private const int Ready=0, Beat=1, End=2, Trip=3, Manual=4, Cleaning=5;
        private const int Count=6;
        private readonly EventWaitHandle[] _signals = new EventWaitHandle[Count];
        private Process _worker;
        private volatile bool _closed;
        internal bool Tripped { get { return !_closed && _signals[Trip].WaitOne(0); } }
        internal bool Healthy { get { return !_closed && !Tripped && _worker != null && !_worker.HasExited; } }
        internal int WorkerId { get { return _worker.Id; } }
        internal bool OwnsFan { get { return !_closed && _signals[Manual].WaitOne(0); } }
        internal void Pulse() { if (!_closed) _signals[Beat].Set(); }
        internal void Arm() { if (!_closed) _signals[Manual].Set(); }
        internal void ArmCleaning() { Arm(); if (!_closed) _signals[Cleaning].Set(); }
        internal void EndCleaning() { if (!_closed) _signals[Cleaning].Reset(); }
        internal void Released() { if (!_closed) _signals[Manual].Reset(); }
        internal void Rescue() { if (!_closed) _signals[Trip].Set(); }

        private static string Name(string token,int index)
        {
            return @"Local\AXION.Watch." + token + "." + index;
        }

        private ThermalWatchdog() { }
        internal static ThermalWatchdog Start(bool dry)
        {
            var watch = new ThermalWatchdog();
            try
            {
                string token = Guid.NewGuid().ToString("N");
                for (int i=0;i<Count;i++)
                {
                    bool fresh;
                    watch._signals[i]=new EventWaitHandle(false,
                        i==Beat ? EventResetMode.AutoReset : EventResetMode.ManualReset, Name(token,i),out fresh);
                    if (!fresh) throw new InvalidOperationException("守护会话已被占用");
                }
                using (var self=Process.GetCurrentProcess())
                {
                    string args = (dry ? "--guard-test " : "--guard ") + self.Id + " " +
                        self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + " " + token;
                    watch._worker=Process.Start(new ProcessStartInfo(self.MainModule.FileName,args)
                    {
                        UseShellExecute=false, CreateNoWindow=true, WindowStyle=ProcessWindowStyle.Hidden
                    });
                }
                for (int i=0;i<80 && !watch._worker.HasExited;i++)
                    if (watch._signals[Ready].WaitOne(100)) return watch;
                throw new InvalidOperationException("守护进程未就绪或已有另一控制会话。未开启实机控制。");
            }
            catch { watch.Dispose(); throw; }
        }

        // Invocations without an authenticated, running instance of this same executable
        // and all per-session signals are rejected, with no hardware action.
        internal static int Run(string[] args)
        {
            bool dry = args[0]=="--guard-test";
            int pid; long ticks; Guid id;
            if (args.Length!=4 || !int.TryParse(args[1],out pid) || !long.TryParse(args[2],out ticks) ||
                !Guid.TryParseExact(args[3],"N",out id)) return 10;
            var signals=new EventWaitHandle[Count];
            try
            {
                using (var parent=Process.GetProcessById(pid))
                using (var self=Process.GetCurrentProcess())
                {
                    if (pid==self.Id || parent.HasExited || parent.SessionId!=self.SessionId ||
                        ticks!=parent.StartTime.ToUniversalTime().Ticks ||
                        !string.Equals(parent.MainModule.FileName,self.MainModule.FileName,StringComparison.OrdinalIgnoreCase))
                        return 11;
                    for (int i=0;i<Count;i++) signals[i]=EventWaitHandle.OpenExisting(Name(id.ToString("N"),i));
                    if (dry) return Watch(parent,signals,true);
                    if (!HardwareCoordinator.CheckIsAdministrator() || !SelectSupportedBoard()) return 12;
                    // Preserve the hardware ownership lock shared with installed 8F06 Hub builds.
                    using (var owner=new Mutex(false,@"Global\Omen8F06Hub.ThermalOwner"))
                    {
                        try { if (!owner.WaitOne(1500)) return 13; }
                        catch(AbandonedMutexException) { }
                        try { AppLogger.Initialize(); return Watch(parent,signals,false); }
                        finally { owner.ReleaseMutex(); }
                    }
                }
            }
            catch(Exception ex)
            {
                if (!dry) AppLogger.Error("GUARD","守护进程异常退出",ex.Message);
                return 14;
            }
            finally { foreach (var signal in signals) if (signal!=null) signal.Dispose(); }
        }

        internal static bool SelectSupportedBoard(string boardProductOverride = null)
        {
            string board = boardProductOverride != null
                ? boardProductOverride
                : new SystemTelemetryClient().ReadEnvironmentConflicts().BoardProduct;
            if (!HardwareCoordinator.IsSupportedBoard(board)) return false;
            BoardProfileRegistry.SelectBoard(board);
            return true;
        }

        internal static int Deadline(bool cleaning) { return cleaning ? 5 : 15; }

        private static int Watch(Process parent,EventWaitHandle[] s,bool dry)
        {
            s[Ready].Set();
            var wait=new WaitHandle[]{s[End],s[Trip],s[Beat]};
            int misses=0;
            for (;;)
            {
                int next=WaitHandle.WaitAny(wait,dry ? 70 : 1000);
                if (next==0) return 0;
                if (next==1 || parent.HasExited) break;
                if (next==2) misses=0;
                else if (++misses>=Deadline(s[Cleaning].WaitOne(0))) break;
            }
            s[Trip].Set();
            bool held=s[Manual].WaitOne(0), cleaning=s[Cleaning].WaitOne(0);
            if (dry) return cleaning ? 23 : held ? 22 : 21;
            AppLogger.Warn("GUARD","控制会话已中止或心跳超时，已撤销软件控扇");
            if (!held && !cleaning) return 0;
            // Do not issue a fan command until the board has been checked again.
            if (!SelectSupportedBoard()) return 15;
            using (var client=new HpBiosWmiClient())
            {
                for (int attempt=0;attempt<3;attempt++)
                {
                    Thread.Sleep(200 + attempt*450);
                    if (!client.Initialize()) continue;
                    bool stopped = !cleaning || client.StopCleanCreekReverse().Success;
                    if (stopped) cleaning=false;
                    // Use a known balanced / firmware-controlled mode only in rescue.
                    bool auto=client.SetThermalMode(ThermalMode.Balanced_L2,true).Success;
                    bool zero=client.SetFanSpeed100Rpm(0,0).Success;
                    bool released=client.SetMaxFanOrKeepalive(false).Success;
                    if (stopped && auto && zero && released)
                    {
                        AppLogger.Audit("GUARD","固件已接受平衡模式和自动控扇恢复请求");
                        return 0;
                    }
                }
                AppLogger.Error("GUARD","恢复请求失败，无法确认固件已接管风扇");
                return 16;
            }
        }

        internal int WaitForResult()
        {
            return _worker.WaitForExit(4500) ? _worker.ExitCode : -1;
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed=true;
            if (_signals[Trip]!=null && !_signals[Trip].WaitOne(0)) _signals[End].Set();
            if (_worker!=null)
            {
                try { _worker.WaitForExit(1800); } catch { }
                _worker.Dispose();
            }
            foreach (var signal in _signals) if (signal!=null) signal.Dispose();
        }
    }
}
