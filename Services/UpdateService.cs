using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AXION.Services
{
    public sealed class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseName { get; set; }
        public string ReleaseNotes { get; set; }
        public string ReleasePageUrl { get; set; }
        public string SetupAssetName { get; set; }
        public string SetupDownloadUrl { get; set; }
        public string SetupExpectedSha256 { get; set; }
        public string PortableAssetName { get; set; }
        public string PortableDownloadUrl { get; set; }
        public string PortableExpectedSha256 { get; set; }
        public string ChecksumsDownloadUrl { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class UpdateDownloadResult
    {
        public bool Success { get; set; }
        public bool IsInstaller { get; set; }
        public string FilePath { get; set; }
        public string VerifiedSha256 { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// GitHub Releases 软件内检查更新与 SHA-256 校验下载服务。
    /// 安全约束：仅允许 HTTPS 访问 GitHub 官方域名；下载安装前强制校验 SHA-256（来自 GitHub digest 或 SHA256SUMS.txt）。
    /// </summary>
    public static class UpdateService
    {
        public const string RepoSlug = "xiaoyizpast/AXION";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/" + RepoSlug + "/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/" + RepoSlug + "/releases";

        private static readonly string[] AllowedHosts = new string[]
        {
            "api.github.com",
            "github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com"
        };

        public static string GetCurrentVersion()
        {
            try
            {
                object[] attrs = typeof(UpdateService).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                if (attrs != null && attrs.Length > 0)
                {
                    AssemblyInformationalVersionAttribute info = attrs[0] as AssemblyInformationalVersionAttribute;
                    if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                        return info.InformationalVersion.Trim();
                }
                Version v = typeof(UpdateService).Assembly.GetName().Version;
                if (v != null) return string.Format("{0}.{1}.{2}", v.Major, v.Minor, v.Build);
            }
            catch { }
            return "1.1.1";
        }

        public static bool IsInstalledCopy(string exePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AXION", "AXION.exe");
                return string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool IsAllowedHttpsUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 0; i < AllowedHosts.Length; i++)
            {
                if (string.Equals(uri.Host, AllowedHosts[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool IsNewerVersion(string currentVersion, string latestTag)
        {
            Version cCore, lCore;
            string cPre, lPre;
            if (!TryParseSemVer(currentVersion, out cCore, out cPre)) return false;
            if (!TryParseSemVer(latestTag, out lCore, out lPre)) return false;
            int cmp = lCore.CompareTo(cCore);
            if (cmp != 0) return cmp > 0;
            bool cIsPre = !string.IsNullOrEmpty(cPre);
            bool lIsPre = !string.IsNullOrEmpty(lPre);
            if (cIsPre && !lIsPre) return true;
            if (!cIsPre && lIsPre) return false;
            if (cIsPre && lIsPre) return string.Compare(lPre, cPre, StringComparison.OrdinalIgnoreCase) > 0;
            return false;
        }

        private static bool TryParseSemVer(string raw, out Version core, out string prerelease)
        {
            core = null;
            prerelease = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            int plusIdx = s.IndexOf('+');
            if (plusIdx >= 0) s = s.Substring(0, plusIdx);
            int dashIdx = s.IndexOf('-');
            if (dashIdx >= 0)
            {
                prerelease = s.Substring(dashIdx + 1).Trim();
                s = s.Substring(0, dashIdx).Trim();
            }
            string[] parts = s.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return false;
            int major, minor, build = 0, rev = 0;
            if (!int.TryParse(parts[0], out major) || major < 0) return false;
            if (!int.TryParse(parts[1], out minor) || minor < 0) return false;
            if (parts.Length >= 3 && (!int.TryParse(parts[2], out build) || build < 0)) return false;
            if (parts.Length >= 4 && (!int.TryParse(parts[3], out rev) || rev < 0)) return false;
            core = new Version(major, minor, build, rev);
            return true;
        }

        public static string ParseSha256Sums(string text, string targetFileName)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(targetFileName)) return null;
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int sep = line.IndexOfAny(new char[] { ' ', '\t' });
                if (sep < 64) continue;
                string hash = line.Substring(0, sep).Trim().ToLowerInvariant();
                string name = line.Substring(sep).Trim();
                if (name.StartsWith("*")) name = name.Substring(1);
                if (hash.Length == 64 && IsHexString(hash) && string.Equals(name, targetFileName, StringComparison.OrdinalIgnoreCase))
                    return hash;
            }
            return null;
        }

        private static string ExtractDigestSha256(object digestObj)
        {
            string s = digestObj as string;
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                s = s.Substring("sha256:".Length).Trim().ToLowerInvariant();
            return (s.Length == 64 && IsHexString(s)) ? s : null;
        }

        private static bool IsHexString(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        public static UpdateCheckResult ParseLatestReleaseJson(string json, string currentVersion)
        {
            UpdateCheckResult res = new UpdateCheckResult
            {
                CurrentVersion = currentVersion,
                ReleasePageUrl = ReleasesPageUrl
            };
            if (string.IsNullOrWhiteSpace(json))
            {
                res.ErrorMessage = "GitHub 返回内容为空";
                return res;
            }
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(json);
                if (root == null)
                {
                    res.ErrorMessage = "无法解析更新信息";
                    return res;
                }
                string tag = GetStr(root, "tag_name");
                if (string.IsNullOrWhiteSpace(tag))
                {
                    res.ErrorMessage = "未在 GitHub Release 中找到版本号";
                    return res;
                }
                res.LatestVersion = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag.Substring(1) : tag;
                res.ReleaseName = GetStr(root, "name");
                res.ReleaseNotes = GetStr(root, "body");
                string htmlUrl = GetStr(root, "html_url");
                if (IsAllowedHttpsUrl(htmlUrl)) res.ReleasePageUrl = htmlUrl;

                object assetsObj;
                if (root.TryGetValue("assets", out assetsObj) && assetsObj is System.Collections.ArrayList)
                {
                    System.Collections.ArrayList assets = (System.Collections.ArrayList)assetsObj;
                    for (int i = 0; i < assets.Count; i++)
                    {
                        Dictionary<string, object> a = assets[i] as Dictionary<string, object>;
                        if (a == null) continue;
                        string name = GetStr(a, "name");
                        string url = GetStr(a, "browser_download_url");
                        if (!IsAllowedHttpsUrl(url)) continue;
                        object digestObj;
                        string digest = a.TryGetValue("digest", out digestObj) ? ExtractDigestSha256(digestObj) : null;
                        if (name.StartsWith("AXION-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            res.SetupAssetName = name;
                            res.SetupDownloadUrl = url;
                            res.SetupExpectedSha256 = digest;
                        }
                        else if (name.StartsWith("AXION-", StringComparison.OrdinalIgnoreCase) && name.IndexOf("Portable", StringComparison.OrdinalIgnoreCase) >= 0 && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            res.PortableAssetName = name;
                            res.PortableDownloadUrl = url;
                            res.PortableExpectedSha256 = digest;
                        }
                        else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            res.ChecksumsDownloadUrl = url;
                        }
                    }
                }

                res.HasUpdate = IsNewerVersion(currentVersion, tag);
                res.Success = true;
                return res;
            }
            catch (Exception ex)
            {
                res.ErrorMessage = "解析更新数据失败：" + ex.Message;
                return res;
            }
        }

        public static UpdateCheckResult CheckForUpdate(string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(currentVersion)) currentVersion = GetCurrentVersion();
            try
            {
                EnableTls12();
                string json = DownloadString(LatestReleaseApiUrl, 12000, currentVersion);
                return ParseLatestReleaseJson(json, currentVersion);
            }
            catch (WebException wex)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                string hint = (resp != null && (int)resp.StatusCode == 403)
                    ? "GitHub API 访问受限，请稍后再试或点击打开页面手动查看"
                    : "无法连接 GitHub（若处于内网或代理环境，请检查系统代理设置）";
                return new UpdateCheckResult { CurrentVersion = currentVersion, ErrorMessage = hint };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { CurrentVersion = currentVersion, ErrorMessage = "检查更新失败：" + ex.Message };
            }
        }

        public static UpdateDownloadResult DownloadAndVerify(UpdateCheckResult info, bool preferInstaller)
        {
            if (info == null || !info.Success || !info.HasUpdate)
                return new UpdateDownloadResult { ErrorMessage = "当前没有可用的新版本" };

            bool useInstaller = preferInstaller && !string.IsNullOrWhiteSpace(info.SetupDownloadUrl);
            string url = useInstaller ? info.SetupDownloadUrl : info.PortableDownloadUrl;
            string name = useInstaller ? info.SetupAssetName : info.PortableAssetName;
            string expectedHash = useInstaller ? info.SetupExpectedSha256 : info.PortableExpectedSha256;

            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(info.SetupDownloadUrl))
            {
                useInstaller = true;
                url = info.SetupDownloadUrl;
                name = info.SetupAssetName;
                expectedHash = info.SetupExpectedSha256;
            }
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(name))
                return new UpdateDownloadResult { ErrorMessage = "未在新版本中找到可下载的安装包或便携包" };
            if (!IsAllowedHttpsUrl(url))
                return new UpdateDownloadResult { ErrorMessage = "已拒绝非 GitHub HTTPS 下载地址" };

            // 仅保留纯净文件名，防止路径穿越
            string safeName = Path.GetFileName(name);
            if (string.IsNullOrWhiteSpace(safeName) || safeName != name)
                return new UpdateDownloadResult { ErrorMessage = "下载文件名异常，已中止" };

            try
            {
                EnableTls12();
                if (string.IsNullOrWhiteSpace(expectedHash) && !string.IsNullOrWhiteSpace(info.ChecksumsDownloadUrl) && IsAllowedHttpsUrl(info.ChecksumsDownloadUrl))
                {
                    string sumsText = DownloadString(info.ChecksumsDownloadUrl, 15000, info.CurrentVersion);
                    expectedHash = ParseSha256Sums(sumsText, safeName);
                }
                if (string.IsNullOrWhiteSpace(expectedHash))
                    return new UpdateDownloadResult { ErrorMessage = "缺少官方 SHA-256 校验值，已拒绝自动下载安装，请打开页面手动核对" };

                string tempDir = Path.Combine(Path.GetTempPath(), "AXION-Update");
                Directory.CreateDirectory(tempDir);
                string destPath = Path.Combine(tempDir, safeName);
                string partPath = destPath + ".part";
                if (File.Exists(partPath)) File.Delete(partPath);

                DownloadFile(url, partPath, 60000, info.CurrentVersion);
                string actualHash = ComputeSha256(partPath);
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(partPath); } catch { }
                    return new UpdateDownloadResult { ErrorMessage = "SHA-256 校验不匹配，已删除下载文件" };
                }
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(partPath, destPath);
                AppLogger.Audit("UPDATE", string.Format("已下载并校验 {0} (sha256={1})", safeName, actualHash));
                return new UpdateDownloadResult
                {
                    Success = true,
                    IsInstaller = useInstaller,
                    FilePath = destPath,
                    VerifiedSha256 = actualHash
                };
            }
            catch (Exception ex)
            {
                return new UpdateDownloadResult { ErrorMessage = "下载或校验失败：" + ex.Message };
            }
        }

        private static string ComputeSha256(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void EnableTls12()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        private static string DownloadString(string url, int timeoutMs, string currentVersion)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "AXION/" + currentVersion;
            req.Accept = "application/vnd.github+json";
            req.AllowAutoRedirect = true;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (!IsAllowedHttpsUrl(resp.ResponseUri.ToString()))
                    throw new InvalidOperationException("重定向至非受信任地址");
                using (Stream st = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                    return sr.ReadToEnd();
            }
        }

        private static void DownloadFile(string url, string destPath, int timeoutMs, string currentVersion)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "AXION/" + currentVersion;
            req.AllowAutoRedirect = true;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (!IsAllowedHttpsUrl(resp.ResponseUri.ToString()))
                    throw new InvalidOperationException("重定向至非受信任地址");
                using (Stream input = resp.GetResponseStream())
                using (FileStream output = File.Create(destPath))
                {
                    byte[] buf = new byte[65536];
                    int read;
                    while ((read = input.Read(buf, 0, buf.Length)) > 0)
                        output.Write(buf, 0, read);
                }
            }
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            object v;
            if (dict != null && dict.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }
    }
}
