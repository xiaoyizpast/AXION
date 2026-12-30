using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using AXION.Models;

namespace AXION.Services
{
    public sealed class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string TargetBoardId { get; set; }
        public string TargetChannel { get; set; }        // "verified" | "experimental"
        public bool IsBoardSpecificAsset { get; set; }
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
    /// GitHub Releases 分机型在线检查更新与 SHA-256 校验下载服务。
    /// 安全与分机型策略：
    ///   - 仅允许 HTTPS 访问 GitHub 官方域名；下载安装前强制校验 SHA-256（来自 GitHub digest 或 SHA256SUMS.txt）；
    ///   - 根据主板 ID 与 Release 元数据标记（axion-boards / axion-verified / axion-experimental）过滤：
    ///     已验证机型默认只接收 verified 正式版，不误推其他机型热修或实验性预发布；
    ///   - 若发布包同时包含单机型专属包（*-HP-&lt;BoardId&gt;-*）与通用包，优先选用当前主板专属资产。
    /// </summary>
    public static class UpdateService
    {
        public const string RepoSlug = "xiaoyizpast/AXION";
        public const string ReleasesApiUrl = "https://api.github.com/repos/" + RepoSlug + "/releases?per_page=10";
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
            return "1.4.1";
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
            string boardId = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.BoardId : HardwareConstants.ExpectedBoardId;
            return ParseReleasesJson(json, currentVersion, boardId, true);
        }

        public static UpdateCheckResult ParseReleasesJson(string json, string currentVersion, string boardId, bool includeExperimental)
        {
            string normBoard = string.IsNullOrWhiteSpace(boardId) ? HardwareConstants.ExpectedBoardId : boardId.Trim().ToUpperInvariant();
            UpdateCheckResult res = new UpdateCheckResult
            {
                CurrentVersion = currentVersion,
                TargetBoardId = normBoard,
                TargetChannel = includeExperimental ? "experimental" : "verified",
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
                object parsed = js.DeserializeObject(json);
                List<Dictionary<string, object>> releases = new List<Dictionary<string, object>>();
                if (parsed is object[])
                {
                    object[] arr = (object[])parsed;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        Dictionary<string, object> item = arr[i] as Dictionary<string, object>;
                        if (item != null) releases.Add(item);
                    }
                }
                else if (parsed is Dictionary<string, object>)
                {
                    releases.Add((Dictionary<string, object>)parsed);
                }

                if (releases.Count == 0)
                {
                    res.ErrorMessage = "无法解析更新信息";
                    return res;
                }

                UpdateCheckResult bestMatch = null;
                for (int i = 0; i < releases.Count; i++)
                {
                    UpdateCheckResult candidate = EvaluateSingleRelease(releases[i], currentVersion, normBoard, includeExperimental);
                    if (candidate == null || !candidate.Success) continue;
                    if (bestMatch == null || IsNewerVersion(bestMatch.LatestVersion, candidate.LatestVersion))
                    {
                        bestMatch = candidate;
                    }
                }

                if (bestMatch != null) return bestMatch;

                // 所有条目均被分机型策略过滤（例如仅面向其他主板或实验性通道），视为当前机型暂无新版本
                res.Success = true;
                res.HasUpdate = false;
                res.LatestVersion = currentVersion;
                return res;
            }
            catch (Exception ex)
            {
                res.ErrorMessage = "解析更新数据失败：" + ex.Message;
                return res;
            }
        }

        private static UpdateCheckResult EvaluateSingleRelease(Dictionary<string, object> root, string currentVersion, string boardId, bool includeExperimental)
        {
            if (root == null) return null;
            if (GetBool(root, "draft")) return null;
            bool prerelease = GetBool(root, "prerelease");

            string tag = GetStr(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string body = GetStr(root, "body");

            HashSet<string> boards = ParseBoardMarker(body, "axion-boards");
            HashSet<string> verifiedBoards = ParseBoardMarker(body, "axion-verified");
            HashSet<string> expBoards = ParseBoardMarker(body, "axion-experimental");

            // 若显式声明了目标主板集合且不包含当前主板，则跳过该 Release（防跨机型误推）
            if (boards.Count > 0 && !boards.Contains(boardId) && !boards.Contains("ALL"))
                return null;

            string channel;
            if (prerelease)
            {
                channel = "experimental";
            }
            else if (expBoards.Contains(boardId) && !verifiedBoards.Contains(boardId))
            {
                channel = "experimental";
            }
            else if (verifiedBoards.Contains(boardId))
            {
                channel = "verified";
            }
            else
            {
                // 旧版未标注元数据的正式 Release 默认视为 verified
                channel = "verified";
            }

            if (channel == "experimental" && !includeExperimental)
                return null;

            UpdateCheckResult res = new UpdateCheckResult
            {
                CurrentVersion = currentVersion,
                LatestVersion = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag.Substring(1) : tag,
                TargetBoardId = boardId,
                TargetChannel = channel,
                ReleaseName = GetStr(root, "name"),
                ReleaseNotes = body,
                ReleasePageUrl = ReleasesPageUrl
            };
            string htmlUrl = GetStr(root, "html_url");
            if (IsAllowedHttpsUrl(htmlUrl)) res.ReleasePageUrl = htmlUrl;

            string boardTokenA = "-HP-" + boardId + "-";
            string boardTokenB = "-" + boardId + "-";
            bool hasBoardSetup = false;
            bool hasBoardPortable = false;
            bool hasBoardSums = false;

            object assetsObj;
            object[] assetArray = null;
            if (root.TryGetValue("assets", out assetsObj))
            {
                if (assetsObj is object[]) assetArray = (object[])assetsObj;
                else if (assetsObj is System.Collections.ArrayList) assetArray = ((System.Collections.ArrayList)assetsObj).ToArray();
            }

            if (assetArray != null)
            {
                for (int i = 0; i < assetArray.Length; i++)
                {
                    Dictionary<string, object> a = assetArray[i] as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = GetStr(a, "name");
                    string url = GetStr(a, "browser_download_url");
                    if (!IsAllowedHttpsUrl(url)) continue;
                    object digestObj;
                    string digest = a.TryGetValue("digest", out digestObj) ? ExtractDigestSha256(digestObj) : null;

                    bool matchesBoard = name.IndexOf(boardTokenA, StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf(boardTokenB, StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isOtherBoardAsset = !matchesBoard && IsTaggedForAnotherBoard(name, boardId);
                    if (isOtherBoardAsset) continue;

                    if (name.StartsWith("AXION-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (matchesBoard || !hasBoardSetup)
                        {
                            res.SetupAssetName = name;
                            res.SetupDownloadUrl = url;
                            res.SetupExpectedSha256 = digest;
                            if (matchesBoard) { hasBoardSetup = true; res.IsBoardSpecificAsset = true; }
                        }
                    }
                    else if (name.StartsWith("AXION-", StringComparison.OrdinalIgnoreCase) && name.IndexOf("Portable", StringComparison.OrdinalIgnoreCase) >= 0 && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        if (matchesBoard || !hasBoardPortable)
                        {
                            res.PortableAssetName = name;
                            res.PortableDownloadUrl = url;
                            res.PortableExpectedSha256 = digest;
                            if (matchesBoard) { hasBoardPortable = true; res.IsBoardSpecificAsset = true; }
                        }
                    }
                    else if (string.Equals(name, "SHA256SUMS-HP-" + boardId + ".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        res.ChecksumsDownloadUrl = url;
                        hasBoardSums = true;
                    }
                    else if (!hasBoardSums && string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        res.ChecksumsDownloadUrl = url;
                    }
                }
            }

            res.HasUpdate = IsNewerVersion(currentVersion, tag);
            res.Success = true;
            return res;
        }

        private static bool IsTaggedForAnotherBoard(string assetName, string currentBoardId)
        {
            Match m = Regex.Match(assetName, @"-HP-([0-9A-Fa-f]{4})-", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            string found = m.Groups[1].Value.ToUpperInvariant();
            return !string.Equals(found, currentBoardId, StringComparison.OrdinalIgnoreCase);
        }

        private static HashSet<string> ParseBoardMarker(string body, string markerKey)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(body)) return set;
            Match m = Regex.Match(body, @"<!--\s*" + Regex.Escape(markerKey) + @"\s*:\s*([^>]+?)\s*-->", RegexOptions.IgnoreCase);
            if (!m.Success) return set;
            string[] parts = m.Groups[1].Value.Split(new char[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim().ToUpperInvariant();
                if (p.Length > 0) set.Add(p);
            }
            return set;
        }

        public static UpdateCheckResult CheckForUpdate(string currentVersion)
        {
            BoardProfile bp = BoardProfileRegistry.Active;
            string boardId = bp != null ? bp.BoardId : HardwareConstants.ExpectedBoardId;
            bool includeExp = bp != null && bp.IsExperimental;
            return CheckForUpdate(currentVersion, boardId, includeExp);
        }

        public static UpdateCheckResult CheckForUpdate(string currentVersion, string boardId, bool includeExperimental)
        {
            if (string.IsNullOrWhiteSpace(currentVersion)) currentVersion = GetCurrentVersion();
            if (string.IsNullOrWhiteSpace(boardId))
                boardId = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.BoardId : HardwareConstants.ExpectedBoardId;
            try
            {
                EnableTls12();
                string json = DownloadString(ReleasesApiUrl, 12000, currentVersion);
                return ParseReleasesJson(json, currentVersion, boardId, includeExperimental);
            }
            catch (WebException wex)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                string hint = (resp != null && (int)resp.StatusCode == 403)
                    ? "GitHub API 访问受限，请稍后再试或点击打开页面手动查看"
                    : "无法连接 GitHub（若处于内网或代理环境，请检查系统代理设置）";
                return new UpdateCheckResult { CurrentVersion = currentVersion, TargetBoardId = boardId, ErrorMessage = hint };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { CurrentVersion = currentVersion, TargetBoardId = boardId, ErrorMessage = "检查更新失败：" + ex.Message };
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
                if (IsReparsePoint(tempDir))
                    return new UpdateDownloadResult { ErrorMessage = "临时下载目录是重解析点，已中止下载" };
                string destPath = Path.Combine(tempDir, safeName);
                string partPath = destPath + ".part";
                // 预置的符号链接/接合点会让 File.Create 写到攻击者指定的位置，必须先拒绝
                if (IsReparsePoint(partPath) || IsReparsePoint(destPath))
                    return new UpdateDownloadResult { ErrorMessage = "下载目标路径是重解析点，已中止下载" };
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
                AppLogger.Audit("UPDATE", string.Format("已下载并校验 {0} (board={1}, sha256={2})", safeName, info.TargetBoardId ?? "-", actualHash));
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

        public static string ComputeSha256(string path)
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

        private static bool IsReparsePoint(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                FileAttributes attr = File.GetAttributes(path);
                return (attr & FileAttributes.ReparsePoint) != 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 把已通过 SHA-256 校验的安装包转存到仅管理员可写的安装目录。
        /// 目的：消除“校验通过后、真正启动前”这段窗口内，用户可写的 %TEMP% 文件被替换成
        /// 任意程序、随后被以管理员权限执行的提权路径。
        /// 返回受保护副本的完整路径；失败时返回 null 并通过 error 给出原因。
        /// </summary>
        public static string StageVerifiedInstaller(string verifiedPath, string expectedSha256, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(verifiedPath) || !File.Exists(verifiedPath))
                {
                    error = "待安装文件不存在，已中止安装";
                    return null;
                }
                if (string.IsNullOrWhiteSpace(expectedSha256))
                {
                    error = "缺少 SHA-256 校验值，拒绝转存安装包";
                    return null;
                }

                string installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AXION");
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.Equals(Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar),
                        Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                {
                    error = "当前不是安装版（未部署到 Program Files），无法使用受保护目录暂存安装包";
                    return null;
                }
                if (IsReparsePoint(installDir))
                {
                    error = "安装目录是重解析点，拒绝使用";
                    return null;
                }

                string stageDir = Path.Combine(installDir, "update");
                if (IsReparsePoint(stageDir))
                {
                    error = "更新暂存目录是重解析点，拒绝使用";
                    return null;
                }
                Directory.CreateDirectory(stageDir);
                if (IsReparsePoint(stageDir))
                {
                    error = "更新暂存目录是重解析点，拒绝使用";
                    return null;
                }

                string safeName = Path.GetFileName(verifiedPath);
                if (string.IsNullOrWhiteSpace(safeName))
                {
                    error = "安装包文件名异常，已中止安装";
                    return null;
                }

                string stagedPath = Path.Combine(stageDir, safeName);
                string tmpPath = stagedPath + ".part";
                if (IsReparsePoint(stagedPath) || IsReparsePoint(tmpPath))
                {
                    error = "暂存目标路径是重解析点，拒绝使用";
                    return null;
                }
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
                if (File.Exists(stagedPath)) File.Delete(stagedPath);
                File.Copy(verifiedPath, tmpPath, true);

                string stagedHash = ComputeSha256(tmpPath);
                if (!string.Equals(stagedHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tmpPath); } catch { }
                    error = "转存后 SHA-256 复校不匹配，已中止安装";
                    return null;
                }
                File.Move(tmpPath, stagedPath);

                // 受保护副本已就绪，删除用户可写目录中的原临时副本以缩小暴露面（失败不影响安装）
                try { File.Delete(verifiedPath); } catch { }

                AppLogger.Audit("UPDATE", string.Format("安装包已转存至受保护目录 {0} (sha256={1})", stagedPath, stagedHash));
                return stagedPath;
            }
            catch (Exception ex)
            {
                error = "转存安装包失败：" + ex.Message;
                return null;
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

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            object v;
            if (dict != null && dict.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToBoolean(v); } catch { }
            }
            return false;
        }
    }
}
