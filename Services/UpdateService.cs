using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace StarStage.Services
{
    /// <summary>
    /// 自动更新：关联 GitHub Releases（amygoTV/{RepoName}）。
    /// 启动可静默检查；发现新版本后在设置里一键下载并替换重启（自包含单文件 exe 直接覆盖）。
    /// </summary>
    public sealed class UpdateService
    {
        public static UpdateService Instance { get; } = new UpdateService();

        public const string RepoOwner = "amygoTV";
        public const string RepoName = "StageDeck";
        public const string RepoUrl = "https://github.com/amygoTV/StageDeck";

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        public event Action<string> StatusMessage;

        public string LatestVersion { get; private set; } = "";
        public string LatestNotes { get; private set; } = "";
        public string AssetUrl { get; private set; } = "";
        public long AssetSize { get; private set; }
        public bool UpdateAvailable { get; private set; }
        public bool Busy { get; private set; }

        private static Version CurrentVersion
        {
            get
            {
                try { return Assembly.GetExecutingAssembly().GetName().Version; }
                catch { return new Version(0, 0, 0); }
            }
        }

        public static string CurrentVersionText => "v" + CurrentVersion.ToString(3);

        private UpdateService() { }

        /// <summary>检查 GitHub 最新 Release；silent=true 时不打扰用户，仅在发现新版时提示。返回结果描述供设置界面显示</summary>
        public async Task<string> CheckAsync(bool silent)
        {
            if (Busy) return "正在检查中，请稍候…";
            Busy = true;
            try
            {
                if (!silent) StatusMessage?.Invoke("正在检查更新（GitHub Releases）…");
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest");
                req.Headers.UserAgent.ParseAdd("StageDeck-Updater");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                {
                    string msg = $"检查更新失败：GitHub 返回 {(int)resp.StatusCode}";
                    if (!silent) StatusMessage?.Invoke(msg);
                    return msg;
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                LatestNotes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                LatestVersion = tag.TrimStart('v', 'V');

                AssetUrl = "";
                AssetSize = 0;
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                            name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            AssetUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                            AssetSize = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long sz) ? sz : 0;
                            break;
                        }
                    }
                }

                if (Version.TryParse(LatestVersion, out var latest) && latest > CurrentVersion)
                {
                    UpdateAvailable = true;
                    StatusMessage?.Invoke($"发现新版本 v{LatestVersion}（当前 {CurrentVersionText}），请在 设置 → 检查更新 中下载安装");
                    return $"发现新版本 v{LatestVersion}（当前 {CurrentVersionText}）";
                }
                else
                {
                    UpdateAvailable = false;
                    if (!silent) StatusMessage?.Invoke($"已是最新版本（{CurrentVersionText}）");
                    return $"已是最新版本（{CurrentVersionText}）";
                }
            }
            catch (Exception ex)
            {
                if (!silent) StatusMessage?.Invoke("检查更新失败：" + ex.Message);
                AppLog.Write("UpdateService.Check: " + ex.Message);
                return "检查更新失败：" + ex.Message;
            }
            finally { Busy = false; }
        }

        /// <summary>下载新版 exe 并在退出后替换重启（自愈式更新）</summary>
        public async void DownloadAndInstallAsync()
        {
            if (Busy || string.IsNullOrEmpty(AssetUrl))
            {
                StatusMessage?.Invoke("没有可下载的更新：请先检查更新");
                return;
            }
            Busy = true;
            try
            {
                // 单文件发布下 Assembly.Location 为空，用 MainModule 定位自身 exe（自动更新替换目标）
                string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrEmpty(exePath))
                    exePath = Path.Combine(AppContext.BaseDirectory,
                        Process.GetCurrentProcess().ProcessName + ".exe");
                string tmp = Path.Combine(Path.GetTempPath(), "StageDeck-update.exe");

                StatusMessage?.Invoke($"正在下载新版本（{AssetSize / 1024 / 1024} MB）…");
                using (var resp = await Http.GetAsync(AssetUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(tmp);
                    await src.CopyToAsync(dst);
                }

                string bat = Path.Combine(Path.GetTempPath(), "stagedeck_update.cmd");
                // 中文 Windows cmd 按 ANSI(GBK) 解析批处理，路径含中文须用系统默认编码
                File.WriteAllText(bat,
                    "@echo off\r\n" +
                    "timeout /t 2 /nobreak >nul\r\n" +
                    $"copy /y \"{tmp}\" \"{exePath}\"\r\n" +
                    $"start \"\" \"{exePath}\"\r\n" +
                    "del \"%~f0\"\r\n", Encoding.Default);
                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"") { CreateNoWindow = true });

                StatusMessage?.Invoke("下载完成，正在重启升级…");
                AppLog.Write($"自更新：{CurrentVersionText} -> v{LatestVersion}");
                Application.Current?.Shutdown();
            }
            catch (Exception ex)
            {
                StatusMessage?.Invoke("自动更新失败：" + ex.Message);
                AppLog.Write("UpdateService.Install: " + ex);
            }
            finally { Busy = false; }
        }
    }
}
