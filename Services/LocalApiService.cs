using System;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using AXION.Hardware;
using AXION.Models;

namespace AXION.Services
{
    /// <summary>
    /// 轻量本地只读 HTTP API 服务（默认关闭，仅监听 127.0.0.1，便于对接副屏/Rainmeter/外部工具）。
    /// </summary>
    public class LocalApiService : IDisposable
    {
        private readonly Func<TelemetrySnapshot> _getSnapshot;
        private readonly Func<AppConfig> _getConfig;
        private HttpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private int _port = 5055;

        public bool IsRunning { get { return _running; } }
        public int Port { get { return _port; } }

        public LocalApiService(Func<TelemetrySnapshot> getSnapshot, Func<AppConfig> getConfig)
        {
            _getSnapshot = getSnapshot;
            _getConfig = getConfig;
        }

        public HardwareOpResult Start(int port)
        {
            Stop();
            _port = (port >= 1024 && port <= 65535) ? port : 5055;
            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add(string.Format("http://127.0.0.1:{0}/", _port));
                _listener.Start();
                _running = true;
                _thread = new Thread(ListenLoop) { IsBackground = true, Name = "AXION_LocalApi" };
                _thread.Start();
                AppLogger.Audit("HTTP_API", string.Format("本地只读状态 API 已启动: http://127.0.0.1:{0}/api/status", _port));
                return HardwareOpResult.Ok(string.Format("本地 HTTP API 已监听 127.0.0.1:{0}", _port));
            }
            catch (Exception ex)
            {
                _running = false;
                AppLogger.Warn("HTTP_API", "启动本地 HTTP API 失败", ex.Message);
                return HardwareOpResult.Fail("启动本地 HTTP API 失败（端口可能被占用）", ex.Message);
            }
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) { _listener.Stop(); _listener.Close(); } } catch { }
            _listener = null;
        }

        private void ListenLoop()
        {
            while (_running && _listener != null)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    HandleRequest(ctx);
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            try
            {
                string path = (ctx.Request.Url != null ? ctx.Request.Url.AbsolutePath : "/").ToLowerInvariant();
                JavaScriptSerializer js = new JavaScriptSerializer();
                string body;
                if (path == "/api/presets")
                {
                    AppConfig c = _getConfig();
                    body = js.Serialize(c != null ? c.Presets : null);
                }
                else
                {
                    TelemetrySnapshot s = _getSnapshot();
                    BoardProfile bp = BoardProfileRegistry.Active;
                    body = js.Serialize(new
                    {
                        app = "AXION",
                        profile = bp != null ? bp.BoardId : HardwareConstants.ExpectedBoardId,
                        profileStatus = bp != null ? bp.Status : "verified",
                        simulation = s.IsSimulationMode,
                        admin = s.IsAdministrator,
                        cpuTempC = s.CpuTempC,
                        cpuWatts = s.CpuPackageWatts,
                        cpuFreqMhz = s.CpuEstFreqMhz,
                        cpuUsagePct = s.CpuUsagePct,
                        pl1W = s.ActivePl1W,
                        pl2W = s.ActivePl2W,
                        tppW = s.ActiveAtppW,
                        gpuName = s.GpuName,
                        gpuTempC = s.GpuTempC,
                        gpuWatts = s.GpuPowerWatts,
                        gpuClockMhz = s.GpuCoreClockMhz,
                        gpuUsagePct = s.GpuUsagePct,
                        fanCpuRpm = s.FanCpuRpm,
                        fanGpuRpm = s.FanGpuRpm,
                        fanThirdRpm = s.FanThirdRpm,
                        irTempC = s.IrTempC,
                        ramUsedGb = s.RamUsedGb,
                        ramTotalGb = s.RamTotalGb,
                        ramUsagePct = s.RamUsagePct,
                        batteryPct = s.BatteryPercent,
                        powerOnline = s.PowerOnline,
                        refreshHz = s.CurrentRefreshRateHz,
                        activeGame = s.ActiveGameProcess
                    });
                }

                byte[] buf = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.AddHeader("Access-Control-Allow-Origin", "*");
                ctx.Response.ContentLength64 = buf.Length;
                ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                ctx.Response.OutputStream.Close();
            }
            catch { }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
