using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StarStage.Models;

namespace StarStage.Services
{
    /// <summary>
    /// 外部程序联动：年会抽奖系统 / 音乐播放器 / PowerPoint / 任意窗口捕获与按键宏
    /// </summary>
    public sealed class ExternalLinkService
    {
        public static ExternalLinkService Instance { get; } = new ExternalLinkService();

        public event Action<string> CaptureRequested;
        public event Action<IntPtr, string> HandleCaptureRequested;
        public event Action<string> StatusMessage;

        #region Win32
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDC, int nWidth, int nHeight);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern int DeleteDC(IntPtr hDC);

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint SRCCOPY = 0x00CC0020;
        #endregion

        private ICaptureSource _capture;
        private readonly Dictionary<string, byte> _vkMap = BuildVkMap();

        private static Dictionary<string, byte> BuildVkMap()
        {
            var m = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            for (char c = 'A'; c <= 'Z'; c++) m[c.ToString()] = (byte)c;
            for (char c = '0'; c <= '9'; c++) m[c.ToString()] = (byte)c;
            m["SPACE"] = 0x20; m["ENTER"] = 0x0D; m["RETURN"] = 0x0D; m["ESC"] = 0x1B; m["ESCAPE"] = 0x1B;
            m["TAB"] = 0x09; m["BACKSPACE"] = 0x08; m["DELETE"] = 0x2E;
            m["LEFT"] = 0x25; m["UP"] = 0x26; m["RIGHT"] = 0x27; m["DOWN"] = 0x28;
            m["HOME"] = 0x24; m["END"] = 0x23; m["PGUP"] = 0x21; m["PGDN"] = 0x22;
            m["F1"] = 0x70; m["F2"] = 0x71; m["F3"] = 0x72; m["F4"] = 0x73; m["F5"] = 0x74;
            m["F6"] = 0x75; m["F7"] = 0x76; m["F8"] = 0x77; m["F9"] = 0x78; m["F10"] = 0x79;
            m["F11"] = 0x7A; m["F12"] = 0x7B;
            return m;
        }

        public List<string> FindWindows(string keyword)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(keyword)) return result;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                var sb = new StringBuilder(512);
                GetWindowText(h, sb, sb.Capacity);
                var title = sb.ToString();
                if (!string.IsNullOrWhiteSpace(title) &&
                    title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    result.Add(title);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        public IntPtr FindWindowByTitle(string keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                var sb = new StringBuilder(512);
                GetWindowText(h, sb, sb.Capacity);
                if (sb.ToString().IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>AttachThreadInput + Alt 辅助激活目标窗口（SetForegroundWindow 常被系统拒绝）</summary>
        public bool ActivateWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            try
            {
                ShowWindow(hWnd, 9); // SW_RESTORE
                uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
                uint targetThread = GetWindowThreadProcessId(hWnd, out _);
                uint current = GetCurrentThreadId();
                bool attachedFg = fgThread != 0 && fgThread != current && AttachThreadInput(current, fgThread, true);
                bool attachedTg = targetThread != 0 && targetThread != current && AttachThreadInput(current, targetThread, true);
                keybd_event(0x12, 0, 0, UIntPtr.Zero); // Alt down
                bool ok = SetForegroundWindow(hWnd);
                keybd_event(0x12, 0, KEYEVENTF_KEYUP, UIntPtr.Zero); // Alt up
                if (attachedTg) AttachThreadInput(current, targetThread, false);
                if (attachedFg) AttachThreadInput(current, fgThread, false);
                return ok;
            }
            catch { return false; }
        }

        public void SendKeySpec(string spec, IntPtr target = default)
        {
            if (string.IsNullOrWhiteSpace(spec)) return;
            if (target != IntPtr.Zero) ActivateWindow(target);
            foreach (var combo in spec.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = combo.Split('+');
                byte ctrl = 0, alt = 0, shift = 0, main = 0;
                for (int i = 0; i < parts.Length; i++)
                {
                    var token = parts[i].Trim().ToUpperInvariant();
                    if (token == "CTRL" || token == "CONTROL") ctrl = 0x11;
                    else if (token == "ALT") alt = 0x12;
                    else if (token == "SHIFT") shift = 0x10;
                    else if (_vkMap.TryGetValue(token, out var vk)) main = vk;
                }
                if (main == 0) continue;
                if (ctrl != 0) keybd_event(ctrl, 0, 0, UIntPtr.Zero);
                if (alt != 0) keybd_event(alt, 0, 0, UIntPtr.Zero);
                if (shift != 0) keybd_event(shift, 0, 0, UIntPtr.Zero);
                keybd_event(main, 0, 0, UIntPtr.Zero);
                Thread.Sleep(25);
                keybd_event(main, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                if (shift != 0) keybd_event(shift, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                if (alt != 0) keybd_event(alt, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                if (ctrl != 0) keybd_event(ctrl, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                Thread.Sleep(40);
            }
        }

        public string DetectLotteryExe()
        {
            string root = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'))?.FullName;
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(root))
            {
                candidates.Add(Path.Combine(root, "年会抽奖系统", "发布", "年会抽奖系统.exe"));
                candidates.Add(Path.Combine(root, "年会抽奖系统", "安装包", "年会抽奖系统.exe"));
                candidates.Add(Path.Combine(root, "年会抽奖系统", "年会抽奖系统", "bin", "Release", "net8.0-windows", "年会抽奖系统.exe"));
                candidates.Add(Path.Combine(root, "年会抽奖系统", "年会抽奖系统", "bin", "Debug", "net8.0-windows", "年会抽奖系统.exe"));
            }
            foreach (var c in candidates) if (File.Exists(c)) return c;
            return "";
        }

        public string DetectLotteryMusicDir()
        {
            string root = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'))?.FullName;
            if (!string.IsNullOrEmpty(root))
            {
                var dir = Path.Combine(root, "年会抽奖系统", "备选音乐");
                if (Directory.Exists(dir)) return dir;
            }
            return "";
        }

        public bool LaunchOrActivate(string exePath, string args = "")
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                StatusMessage?.Invoke("程序路径不存在：" + exePath);
                return false;
            }
            string name = Path.GetFileNameWithoutExtension(exePath);
            var procs = Process.GetProcessesByName(name);
            foreach (var p in procs)
            {
                if (p.MainWindowHandle != IntPtr.Zero)
                    return ActivateWindow(p.MainWindowHandle);
            }
            try
            {
                var psi = new ProcessStartInfo(exePath, args ?? "") { UseShellExecute = true };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                StatusMessage?.Invoke("启动失败：" + ex.Message);
                return false;
            }
        }

        public string MediaControl(string command)
        {
            byte vk;
            string label;
            switch ((command ?? "").Trim().ToLowerInvariant())
            {
                case "playpause": case "toggle": vk = 0xB3; label = "播放/暂停"; break;
                case "next": vk = 0xB0; label = "下一曲"; break;
                case "prev": vk = 0xB1; label = "上一曲"; break;
                case "stop": vk = 0xB2; label = "停止"; break;
                case "mute": vk = 0xAD; label = "静音"; break;
                case "volup": vk = 0xAF; label = "音量+"; break;
                case "voldown": vk = 0xAE; label = "音量-"; break;
                default: return "未知媒体控制：" + command;
            }
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            return "已向系统音乐播放器发送「" + label + "」";
        }

        #region PowerPoint COM
        [DllImport("oleaut32.dll", PreserveSig = false)]
        private static extern void GetActiveObject(ref Guid rclsid, IntPtr pvReserved,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

        private static object GetRunningCom(Type comType)
        {
            Guid clsid = comType.GUID;
            GetActiveObject(ref clsid, IntPtr.Zero, out object obj);
            return obj;
        }

        private static object GetPptApp()
        {
            var type = Type.GetTypeFromProgID("PowerPoint.Application");
            if (type == null) throw new Exception("未检测到 Microsoft PowerPoint（未安装或未注册 COM）");
            return GetRunningCom(type);
        }

        // ===== PPT 页记忆：放映中轮询页码，逐页记忆；重新放映自动恢复到上次位置 =====
        public event Action<int, int, string> PptPageChanged; // 当前页 / 总页数 / 文件路径

        private System.Windows.Threading.DispatcherTimer _pptTimer;
        private object _pptTrackApp;
        private string _pptTrackPath;
        private int _pptLastPage;

        private Dictionary<string, int> PageMemory
            => WorkspaceStore.Instance.Data.PptPageMemory ??= new Dictionary<string, int>();

        private void StartPptTracking(object app, string fullPath)
        {
            StopPptTracking();
            _pptTrackApp = app;
            _pptTrackPath = fullPath;
            _pptLastPage = PageMemory.TryGetValue(fullPath, out int p) ? p : 1;
            _pptTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(700)
            };
            _pptTimer.Tick += PptTrackTick;
            _pptTimer.Start();
        }

        public void StopPptTracking()
        {
            if (_pptTimer != null)
            {
                _pptTimer.Stop();
                _pptTimer.Tick -= PptTrackTick;
                _pptTimer = null;
            }
            _pptTrackApp = null;
            _pptTrackPath = null;
        }

        public bool PptTracking => _pptTimer != null;

        private void PptTrackTick(object sender, EventArgs e)
        {
            try
            {
                dynamic app = _pptTrackApp;
                if (app == null) { StopPptTracking(); return; }
                dynamic win = null;
                try { win = app.SlideShowWindow; } catch { }
                if (win == null)
                {
                    // 放映窗口已关闭
                    StopPptTracking();
                    StatusMessage?.Invoke("PPT 放映已结束（页码已记忆，下次放映自动恢复）");
                    return;
                }
                dynamic view = win.View;
                int pos = (int)view.CurrentShowPosition;
                int total = 0;
                try { dynamic pres = app.ActivePresentation; total = pres?.Slides?.Count ?? 0; } catch { }
                if (pos > 0 && pos != _pptLastPage)
                {
                    _pptLastPage = pos;
                    PageMemory[_pptTrackPath] = pos;
                    WorkspaceStore.Instance.Save();
                }
                if (pos > 0)
                    PptPageChanged?.Invoke(pos, total, _pptTrackPath);
            }
            catch
            {
                StopPptTracking();
            }
        }

        public string PptOpen(string filePath, string slideArg = "")
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return "PPT 文件不存在：" + filePath;
            try
            {
                var type = Type.GetTypeFromProgID("PowerPoint.Application");
                if (type == null) return "未检测到 Microsoft PowerPoint";
                dynamic app = null;
                try { app = GetRunningCom(type); }
                catch { app = Activator.CreateInstance(type); }
                app.Visible = true;
                var full = Path.GetFullPath(filePath);
                dynamic pres = null;
                foreach (dynamic p in app.Presentations)
                {
                    if (string.Equals(p.FullName, full, StringComparison.OrdinalIgnoreCase)) { pres = p; break; }
                }
                if (pres == null) pres = app.Presentations.Open(full, false, false, true);
                dynamic show = pres.SlideShowSettings.Run();
                string resume = "";
                if (int.TryParse(slideArg, out int slide) && slide > 0)
                {
                    show.View.GotoSlide(slide);
                }
                else if (PageMemory.TryGetValue(full, out int last) && last > 1)
                {
                    try
                    {
                        if (last <= pres.Slides.Count)
                        {
                            show.View.GotoSlide(last);
                            resume = $"（已恢复到上次第 {last} 页）";
                        }
                    }
                    catch { }
                }
                StartPptTracking(app, full);
                return "已放映 PPT：" + Path.GetFileName(filePath) + resume;
            }
            catch (Exception ex) { return "PPT 打开失败：" + ex.Message; }
        }

        public string PptControl(string command)
        {
            try
            {
                dynamic app = GetPptApp();
                dynamic view = app.SlideShowWindow.View;
                switch ((command ?? "").Trim().ToLowerInvariant())
                {
                    case "next": view.Next(); return "PPT 下一页";
                    case "prev": view.Previous(); return "PPT 上一页";
                    case "first": view.GotoSlide(1); return "PPT 回到首页";
                    case "last": view.GotoSlide(app.ActivePresentation.Slides.Count); return "PPT 跳到末页";
                    case "end": view.Exit(); return "已结束 PPT 放映";
                    case "start":
                        app.ActivePresentation.SlideShowSettings.Run();
                        return "已开始 PPT 放映";
                    default:
                        if (int.TryParse(command, out int n) && n > 0)
                        { view.GotoSlide(n); return $"PPT 跳转第 {n} 页"; }
                        return "未知 PPT 指令：" + command;
                }
            }
            catch (Exception ex) { return "PPT 控制失败：" + ex.Message; }
        }
        #endregion

        public string Execute(CueItem cue, WorkspaceData settings)
        {
            if (cue == null) return "";
            switch (cue.Action)
            {
                case CueAction.LaunchApp:
                {
                    bool ok = LaunchOrActivate(cue.ActionTarget, cue.ActionParam);
                    IntPtr hwnd = IntPtr.Zero;
                    if (ok)
                    {
                        Thread.Sleep(400);
                        try
                        {
                            string pname = Path.GetFileNameWithoutExtension(cue.ActionTarget);
                            foreach (var p in Process.GetProcessesByName(pname))
                                if (p.MainWindowHandle != IntPtr.Zero) { hwnd = p.MainWindowHandle; break; }
                        }
                        catch { }
                        if (hwnd == IntPtr.Zero)
                            hwnd = FindWindowByTitle(Path.GetFileNameWithoutExtension(cue.ActionTarget));
                    }
                    if (ok && hwnd != IntPtr.Zero && settings.ExternalAppAutoCapture)
                    {
                        HandleCaptureRequested?.Invoke(hwnd, Path.GetFileNameWithoutExtension(cue.ActionTarget));
                        return "已启动/激活：" + cue.ActionTarget + "（窗口已自动投屏到大屏）";
                    }
                    return ok ? "已启动/激活：" + cue.ActionTarget : "启动失败";
                }
                case CueAction.ActivateWindow:
                {
                    var hwnd = FindWindowByTitle(cue.ActionTarget);
                    bool ok = hwnd != IntPtr.Zero && ActivateWindow(hwnd);
                    if (ok && settings.ExternalAppAutoCapture)
                    {
                        HandleCaptureRequested?.Invoke(hwnd, cue.ActionTarget);
                        return "已激活窗口：" + cue.ActionTarget + "（窗口已自动投屏到大屏）";
                    }
                    return ok ? "已激活窗口：" + cue.ActionTarget : "未找到窗口：" + cue.ActionTarget;
                }
                case CueAction.SendKeys:
                {
                    var hwnd = FindWindowByTitle(cue.ActionTarget);
                    if (hwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(cue.ActionTarget) &&
                        File.Exists(cue.ActionTarget))
                        hwnd = LaunchOrActivateReturnHandle(cue.ActionTarget);
                    SendKeySpec(cue.ActionParam, hwnd);
                    return "已发送按键：" + cue.ActionParam;
                }
                case CueAction.MediaControl:
                    return MediaControl(cue.ActionParam);
                case CueAction.PptOpen:
                    return PptOpen(string.IsNullOrWhiteSpace(cue.ActionTarget) ? settings.DefaultPptPath : cue.ActionTarget,
                                   cue.ActionParam);
                case CueAction.PptControl:
                    return PptControl(cue.ActionParam);
                case CueAction.WindowCapture:
                    CaptureRequested?.Invoke(string.IsNullOrWhiteSpace(cue.ActionTarget) ? settings.CaptureTitleKeyword : cue.ActionTarget);
                    return "正在捕获窗口画面：" + cue.ActionTarget;
                case CueAction.LotteryControl:
                {
                    string exe = string.IsNullOrWhiteSpace(settings.LotteryExePath) ? DetectLotteryExe() : settings.LotteryExePath;
                    IntPtr hwnd = FindWindowByTitle("年会抽奖");
                    if (hwnd == IntPtr.Zero && !string.IsNullOrEmpty(exe))
                        hwnd = LaunchOrActivateReturnHandle(exe);
                    SendKeySpec(cue.ActionParam, hwnd);
                    if (settings.ExternalAppAutoCapture && hwnd != IntPtr.Zero)
                        HandleCaptureRequested?.Invoke(hwnd, "年会抽奖");
                    return "已向年会抽奖系统发送：" + cue.ActionParam +
                           (settings.ExternalAppAutoCapture && hwnd != IntPtr.Zero ? "（窗口已自动投屏到大屏）" : "");
                }
                default:
                    return "";
            }
        }

        private IntPtr LaunchOrActivateReturnHandle(string exePath)
        {
            if (LaunchOrActivate(exePath))
            {
                Thread.Sleep(500);
                string name = Path.GetFileNameWithoutExtension(exePath);
                foreach (var p in Process.GetProcessesByName(name))
                    if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
            }
            return IntPtr.Zero;
        }

        public void StartCapture(string titleKeyword, Action<BitmapSource> onFrame, Action<string> onStatus)
        {
            StopCapture();
            _capture = new WindowCapture(titleKeyword, onFrame, onStatus);
            _capture.Start();
        }

        /// <summary>免窗口投屏：直接由帧提供者（离屏渲染）产出画面，无需屏幕上真实存在窗口</summary>
        public void StartFrameCapture(Func<BitmapSource> frameProvider, Action<BitmapSource> onFrame, Action<string> onStatus = null)
        {
            StopCapture();
            _capture = new FrameCapture(frameProvider, onFrame, onStatus);
            _capture.Start();
        }

        /// <summary>按窗口句柄捕获：外部应用启动/激活后直接捕获该窗口（窗口重建时按关键字回退查找）</summary>
        public void StartCaptureByHandle(IntPtr hwnd, string fallbackKeyword, Action<BitmapSource> onFrame, Action<string> onStatus)
        {
            StopCapture();
            _capture = new WindowCapture(fallbackKeyword, onFrame, onStatus, hwnd);
            _capture.Start();
        }

        public void StopCapture()
        {
            _capture?.Dispose();
            _capture = null;
        }

        public bool IsCapturing => _capture != null;

        private interface ICaptureSource : IDisposable { void Start(); }

        private sealed class FrameCapture : ICaptureSource
        {
            private readonly Func<BitmapSource> _provider;
            private readonly Action<BitmapSource> _onFrame;
            private readonly Action<string> _onStatus;
            private readonly DispatcherTimer _timer;

            public FrameCapture(Func<BitmapSource> provider, Action<BitmapSource> onFrame, Action<string> onStatus)
            {
                _provider = provider;
                _onFrame = onFrame;
                _onStatus = onStatus;
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
                _timer.Tick += Tick;
            }

            public void Start() => _timer.Start();

            private void Tick(object s, EventArgs e)
            {
                try
                {
                    var img = _provider?.Invoke();
                    if (img != null) _onFrame?.Invoke(img);
                }
                catch { }
            }

            public void Dispose()
            {
                _timer.Stop();
                _timer.Tick -= Tick;
            }
        }

        private sealed class WindowCapture : ICaptureSource
        {
            private readonly string _keyword;
            private readonly Action<BitmapSource> _onFrame;
            private readonly Action<string> _onStatus;
            private readonly DispatcherTimer _timer;
            private IntPtr _hwnd;

            public WindowCapture(string keyword, Action<BitmapSource> onFrame, Action<string> onStatus,
                IntPtr initialHwnd = default)
            {
                _keyword = keyword;
                _onFrame = onFrame;
                _onStatus = onStatus;
                _hwnd = initialHwnd;
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                _timer.Tick += Tick;
            }

            public void Start() => _timer.Start();

            private void Tick(object s, EventArgs e)
            {
                // 固定句柄优先；句柄失效（窗口被关/重建）时按关键字回退查找
                if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd))
                {
                    if (!string.IsNullOrWhiteSpace(_keyword))
                        _hwnd = Instance.FindWindowByTitle(_keyword);
                    if (_hwnd == IntPtr.Zero)
                    {
                        _onStatus?.Invoke("未找到窗口：" + _keyword);
                        return;
                    }
                }
                var img = Grab(_hwnd);
                if (img != null) _onFrame?.Invoke(img);
            }

            private static BitmapSource Grab(IntPtr hwnd)
            {
                try
                {
                    GetWindowRect(hwnd, out RECT r);
                    int w = r.Right - r.Left, h = r.Bottom - r.Top;
                    if (w < 16 || h < 16) return null;
                    using (var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(w, h));
                        var hbmp = bmp.GetHbitmap();
                        try
                        {
                            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                                hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            src.Freeze();
                            return src;
                        }
                        finally { DeleteObject(hbmp); }
                    }
                }
                catch { return null; }
            }

            public void Dispose()
            {
                _timer.Stop();
                _timer.Tick -= Tick;
            }
        }
    }
}
