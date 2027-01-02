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
    /// 不开放跨源 CORS，并拦截浏览器跨站/子资源请求与异常 Host（防 DNS Rebinding）。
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

        internal static bool IsAllowedHost(string hostHeader, int expectedPort)
        {
            if (string.IsNullOrWhiteSpace(hostHeader)) return false;
            string expected = string.Format("127.0.0.1:{0}", expectedPort);
            return string.Equals(hostHeader.Trim(), expected, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 评估本地只读 API 的访问策略：
        /// 1. Host 必须精确匹配 127.0.0.1:&lt;port&gt;（防 DNS Rebinding）；
        /// 2. 拒绝带 Origin 或非 none 的 Sec-Fetch-Site 或非 navigate 的 Sec-Fetch-Mode（阻断网页 fetch/XHR/子资源跨源读取）；
        /// 3. 仅允许 GET 方法；
        /// 4. 仅白名单放行 /api/status 与 /api/presets。
        /// </summary>
        internal static int EvaluateRequestPolicy(
            string method,
            string path,
            string hostHeader,
            string originHeader,
            string secFetchSiteHeader,
            string secFetchModeHeader,
            int expectedPort,
            out string errorCode)
        {
            if (!IsAllowedHost(hostHeader, expectedPort))
            {
                errorCode = "invalid_host";
                return 403;
            }

            if (!string.IsNullOrWhiteSpace(originHeader))
            {
                errorCode = "cross_origin_forbidden";
                return 403;
            }

            if (!string.IsNullOrWhiteSpace(secFetchSiteHeader) &&
                !string.Equals(secFetchSiteHeader.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            {
                errorCode = "cross_origin_forbidden";
                return 403;
            }

            if (!string.IsNullOrWhiteSpace(secFetchModeHeader) &&
                !string.Equals(secFetchModeHeader.Trim(), "navigate", StringComparison.OrdinalIgnoreCase))
            {
                errorCode = "cross_origin_forbidden";
                return 403;
            }

            string normalizedMethod = method != null ? method.Trim() : "";
            if (!string.Equals(normalizedMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                errorCode = "method_not_allowed";
                return 405;
            }

            string normalizedPath = string.IsNullOrEmpty(path) ? "/" : path.Trim().ToLowerInvariant();
            if (normalizedPath != "/api/status" && normalizedPath != "/api/presets")
            {
                errorCode = "not_found";
                return 404;
            }

            errorCode = null;
            return 200;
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
                if (ctx.Request.RemoteEndPoint != null &&
                    !IPAddress.IsLoopback(ctx.Request.RemoteEndPoint.Address))
                {
                    WriteJsonResponse(ctx.Response, 403, "{\"error\":\"loopback_only\"}", false);
                    return;
                }

                string path = (ctx.Request.Url != null ? ctx.Request.Url.AbsolutePath : "/").ToLowerInvariant();
                string errorCode;
                int statusCode = EvaluateRequestPolicy(
                    ctx.Request.HttpMethod,
                    path,
                    ctx.Request.Headers["Host"],
                    ctx.Request.Headers["Origin"],
                    ctx.Request.Headers["Sec-Fetch-Site"],
                    ctx.Request.Headers["Sec-Fetch-Mode"],
                    _port,
                    out errorCode);

                if (statusCode != 200)
                {
                    string errJson = string.Format("{{\"error\":\"{0}\"}}", errorCode ?? "forbidden");
                    WriteJsonResponse(ctx.Response, statusCode, errJson, statusCode == 405);
                    return;
                }

                JavaScriptSerializer js = new JavaScriptSerializer();
                string body;
                if (path == "/api/presets")
                {
                    AppConfig c = _getConfig();
                    body = js.Serialize(c != null ? c.Presets : null);
                }
                else
                {
                    TelemetrySnapshot s = _getSnapshot() ?? new TelemetrySnapshot();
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

                WriteJsonResponse(ctx.Response, 200, body, false);
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        private static void WriteJsonResponse(HttpListenerResponse response, int statusCode, string body, bool addAllowGet)
        {
            try
            {
                byte[] buf = Encoding.UTF8.GetBytes(body ?? "{}");
                response.StatusCode = statusCode;
                response.ContentType = "application/json; charset=utf-8";
                response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
                response.Headers["X-Content-Type-Options"] = "nosniff";
                response.Headers["Cache-Control"] = "no-store";
                response.Headers["Pragma"] = "no-cache";
                response.Headers["Referrer-Policy"] = "no-referrer";
                response.Headers["Vary"] = "Origin, Sec-Fetch-Site, Sec-Fetch-Mode";
                if (addAllowGet) response.Headers["Allow"] = "GET";
                response.ContentLength64 = buf.Length;
                response.OutputStream.Write(buf, 0, buf.Length);
            }
            finally
            {
                try { response.OutputStream.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
