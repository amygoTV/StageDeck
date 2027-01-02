using System;
using System.IO;
using System.Windows.Media.Imaging;
using StarStage.Models;
using StarStage.Views;

namespace StarStage.Services
{
    /// <summary>
    /// vMix 风格 Preview / Program 双总线：
    /// 预览选源 → CUT/空格推上节目输出；支持 GO 一键直推、硬切/淡入淡出/滑动转场、黑场、声音跟随/锁定
    /// </summary>
    public sealed class VideoBus
    {
        public static VideoBus Instance { get; } = new VideoBus();

        public event Action<CueItem> PreviewChanged;
        public event Action<CueItem> ProgramChanged;
        public event Action<string> StatusMessage;

        private VideoSurface _monitor;
        private VideoSurface _output;
        private VideoSurface _previewSurface;
        private OutputWindow _outputWindow;
        private bool _monitorEndSub, _outputEndSub;
        private int _showSerial;        // 每次节目上屏（ShowToSurfaces）递增，用于同一节目结束事件去重
        private int _lastEndedSerial = -1;

        // ===== 音频演出联动：音乐播出期间大屏定格联动画面，曲终统一切回主 KV =====
        private CueItem _linkageImage;  // 联动画面 cue（无联动图片时为 null）
        private CueItem _linkageAudio;  // 触发联动的音频 cue
        private CueItem _linkagePrevCue; // 联动开始时的节目画面（曲终画面未被其它素材接管才回收）

        private TransitionType _transition = TransitionType.Fade;
        private int _transitionMs = 450;
        private int _masterVolume = 90;
        private bool _audioFollowVideo = false;
        private bool _ducked = false;
        private int _duckLevel = 25;

        public CueItem PreviewCue { get; private set; }
        public CueItem ProgramCue { get; private set; }
        public bool IsOutputOpen => _outputWindow != null && _outputWindow.IsLoaded;
        public bool IsCapturing { get; private set; }

        private VideoBus()
        {
            ExternalLinkService.Instance.CaptureRequested += OnCaptureRequested;
            ExternalLinkService.Instance.HandleCaptureRequested += OnHandleCaptureRequested;
        }

        private void OnHandleCaptureRequested(IntPtr hwnd, string keyword)
        {
            IsCapturing = true;
            ExternalLinkService.Instance.StartCaptureByHandle(hwnd, keyword, OnCaptureFrame,
                msg => StatusMessage?.Invoke(msg));
            StatusMessage?.Invoke($"开始投屏外部应用窗口：{keyword}");
        }

        private void OnCaptureRequested(string keyword)
        {
            if (string.IsNullOrEmpty(keyword))
                StopCapture();
            else
                StartCapture(keyword);
        }

        public void StartCapture(string titleKeyword)
        {
            IsCapturing = true;
            ExternalLinkService.Instance.StartCapture(titleKeyword, OnCaptureFrame,
                msg => StatusMessage?.Invoke(msg));
            StatusMessage?.Invoke($"开始捕获窗口画面：{titleKeyword}");
        }

        /// <summary>免窗口投屏：由离屏渲染直接产出画面帧（不弹窗、不被遮挡）</summary>
        public void StartFrameCapture(Func<BitmapSource> frameProvider)
        {
            IsCapturing = true;
            ExternalLinkService.Instance.StartFrameCapture(frameProvider, OnCaptureFrame,
                msg => StatusMessage?.Invoke(msg));
            StatusMessage?.Invoke("开始投屏：抽奖画面（免窗口直接渲染）");
        }

        public void StopCapture()
        {
            IsCapturing = false;
            ExternalLinkService.Instance.StopCapture();
            _monitor?.ClearCapture();
            _output?.ClearCapture();
            StatusMessage?.Invoke("已停止窗口捕获");
        }

        private void OnCaptureFrame(BitmapSource frame)
        {
            _monitor?.SetCapture(frame);
            _output?.SetCapture(frame);
        }

        public void Bind(VideoSurface monitor, VideoSurface previewSurface)
        {
            _monitor = monitor;
            _previewSurface = previewSurface;
            if (_monitor != null)
            {
                _monitor.MediaError += msg => StatusMessage?.Invoke(msg);
                if (!_monitorEndSub) { _monitor.ProgramEnded += OnSurfaceEnded; _monitorEndSub = true; }
            }
            if (_previewSurface != null) _previewSurface.MediaError += msg => StatusMessage?.Invoke(msg);
            _monitor?.Clear();
            _previewSurface?.Clear();
        }

        public void BindOutput(OutputWindow window, VideoSurface outputSurface)
        {
            _outputWindow = window;
            _output = outputSurface;
            if (_output != null)
            {
                if (!_outputEndSub) { _output.ProgramEnded += OnSurfaceEnded; _outputEndSub = true; }
                _output.Show(ProgramCue, TransitionType.Cut, 0, false, _masterVolume, _audioFollowVideo, _ducked, _duckLevel);
                _outputWindow.UpdateOverlay(ProgramCue);
            }
        }

        public void UnbindOutput()
        {
            _outputWindow = null;
            _output = null;
        }

        public void ApplySettings(WorkspaceData d)
        {
            _transition = d.Transition;
            _transitionMs = d.TransitionMs;
            _masterVolume = d.VideoVolume;
            _audioFollowVideo = d.AudioFollowVideo;
            RefreshAudio();
        }

        public void SetVideoVolume(int volume)
        {
            _masterVolume = Math.Max(0, Math.Min(100, volume));
            RefreshAudio();
        }

        public void SetAudioFollowVideo(bool on)
        {
            _audioFollowVideo = on;
            RefreshAudio();
        }

        public void SetDuck(bool on, int duckLevel, int fadeMs = 0)
        {
            _ducked = on;
            _duckLevel = duckLevel;
            RefreshAudio(fadeMs);
        }

        public void RefreshAudio(int fadeMs = 0)
        {
            _monitor?.ApplyAudio(_masterVolume, _audioFollowVideo, _ducked, _duckLevel, fadeMs);
            _output?.ApplyAudio(_masterVolume, _audioFollowVideo, _ducked, _duckLevel, fadeMs);
        }

        public void SetPreview(CueItem cue)
        {
            if (cue == null || cue.Locked) return;
            if (cue.Type != CueType.Video && cue.Type != CueType.Image && cue.Type != CueType.Color) return;
            PreviewCue = cue;
            _previewSurface?.Show(cue, TransitionType.Cut, 0, false, _masterVolume, false, false, 100);
            PreviewChanged?.Invoke(cue);
        }

        /// <summary>空格 / CUT：把预览推上节目输出</summary>
        public CueItem Take()
        {
            if (PreviewCue == null)
            {
                StatusMessage?.Invoke("预览区为空：先点选视频/图片/纯色按钮加载到预览");
                return null;
            }
            return QuickPlay(PreviewCue);
        }

        /// <summary>GO：直接把指定源推上节目输出</summary>
        public CueItem QuickPlay(CueItem cue)
        {
            if (cue == null || cue.Locked) return null;
            if (cue.Type != CueType.Video && cue.Type != CueType.Image && cue.Type != CueType.Color) return null;
            ProgramCue = cue;
            PreviewCue = cue;
            ShowToSurfaces(cue, true);
            _previewSurface?.Show(cue, TransitionType.Cut, 0, false, _masterVolume, false, false, 100);
            ProgramChanged?.Invoke(cue);
            PreviewChanged?.Invoke(cue);
            return cue;
        }

        public void Blackout()
        {
            StageModeService.Instance.StopWarmup("手动黑场，暖场已停止");
            var black = new CueItem { Title = "黑场", Type = CueType.Color, ColorHex = "#000000" };
            ProgramCue = black;
            ShowToSurfaces(black, true);
            ProgramChanged?.Invoke(black);
            StatusMessage?.Invoke("已切至黑场");
        }

        /// <summary>一键待机图：把待机图片推上节目输出（开场前 / 间隙画面）；内置待机图自动跟随当前场景主题配色</summary>
        public CueItem GoStandby()
        {
            var d = WorkspaceStore.Instance.Data;
            string path = d.StandbyImagePath;
            // 内置宣传待机图跟随主题：路径位于 Data\待机图 目录内（或未设置）时，按当前主题选择对应配色变体
            string builtinDir = Path.Combine(AppContext.BaseDirectory, "Data", "待机图");
            if (string.IsNullOrWhiteSpace(path) ||
                path.StartsWith(builtinDir, StringComparison.OrdinalIgnoreCase))
            {
                string themed = Path.Combine(builtinDir, ThemeService.Instance.CurrentKey + ".png");
                if (File.Exists(themed)) path = themed;
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                StatusMessage?.Invoke("未设置待机图：请在 设置 → 待机图 中选择图片文件");
                return null;
            }
            StageModeService.Instance.StopWarmup("手动待机，暖场已停止");
            var cue = new CueItem
            {
                Title = "待机图",
                Type = CueType.Image,
                FilePath = path,
                Volume = 100
            };
            var shown = QuickPlay(cue);
            if (shown != null) StatusMessage?.Invoke("已切至待机图（当前主题：" + ThemeService.Instance.CurrentKey + "）");
            return shown;
        }

        public void RefreshProgram()
        {
            if (ProgramCue == null) return;
            ShowToSurfaces(ProgramCue, false);
        }

        /// <summary>
        /// 登记音频演出联动（音频触发成功后调用）：联动图片上屏期间大屏定格，
        /// 音频自然播完 / 手动停止后由 FinishAudioLinkage 统一切回主 KV（暖场则继续列表）。
        /// 必须在 QuickPlay 联动图之前登记，防止图片结束事件把画面提前切走。
        /// </summary>
        public void BeginAudioLinkage(CueItem imageCue, CueItem audioCue)
        {
            _linkageImage = imageCue;
            _linkageAudio = audioCue;
            _linkagePrevCue = ProgramCue;
        }

        public bool IsLinkageHolding => _linkageImage != null || _linkageAudio != null;

        /// <summary>丢弃当前联动登记（模式切换 / 黑场 / 待机时不做曲终回收）</summary>
        public void ClearAudioLinkage()
        {
            _linkageImage = null;
            _linkageAudio = null;
            _linkagePrevCue = null;
        }

        /// <summary>曲终收尾：画面仍停留在联动画面 / 联动前画面时切回主 KV；被其它素材接管则不打扰</summary>
        public void FinishAudioLinkage()
        {
            if (_linkageAudio == null && _linkageImage == null) return;
            // 同一音频被重新触发（旧通道淡出事件晚到）时新通道仍在播，不收尾；
            // 必须排除「淡出停止中」的通道——淡出事件在淡出开始时就发出，通道要数百毫秒后才移除
            if (_linkageAudio != null && AudioEngine.Instance.IsActivelyPlaying(_linkageAudio)) return;
            bool taken = ProgramCue != null && !ReferenceEquals(ProgramCue, _linkageImage) &&
                         !ReferenceEquals(ProgramCue, _linkagePrevCue);
            _linkageImage = null;
            _linkageAudio = null;
            _linkagePrevCue = null;
            if (taken) return; // 曲终前用户已手动切了别的素材，不抢屏
            if (StageModeService.Instance.Mode == StageMode.Warmup)
            {
                StageModeService.Instance.ContinueAfterManualAudio(); // 暖场：曲终回列表继续循环
                return;
            }
            if (IsCapturing) StopCapture(); // PPT 投屏画面收尾，避免盖住主 KV
            GoMaster(true);
        }

        /// <summary>
        /// 节目画面（监视器/输出窗）任一自然播放到结尾时触发；监视器与输出窗同播一路，按展示序号去重只处理一次。
        /// 分派规则：暖场模式只做素材列表循环（永不跳主 KV）；演出模式播完自动回主 KV；普通模式按设置「主素材自动接续」。
        /// 音频演出联动期间：联动画面定格，不参与播完分派（曲终由音频结束回调统一切换）。
        /// </summary>
        private void OnSurfaceEnded()
        {
            if (_lastEndedSerial == _showSerial) return; // 同一节目双画面同时到结尾，只处理一次
            _lastEndedSerial = _showSerial;

            // 演出联动定格：联动图还在节目画面上时，它的播完事件不切画面
            if (_linkageImage != null && ReferenceEquals(ProgramCue, _linkageImage)) return;
            // 暖场模式：列表循环，由 StageModeService 切到下一个暖场素材（或手动素材播完后回到暖场列表）
            if (StageModeService.Instance.Mode == StageMode.Warmup)
            {
                StageModeService.Instance.OnProgramEnded(ProgramCue);
                return;
            }
            // 演出模式：每个素材播放完成自动跳转主 KV，按快捷键/点素材再播放下一个
            if (StageModeService.Instance.Mode == StageMode.Show)
            {
                GoMaster(true);
                return;
            }
            // 普通模式：按设置项「节目视频播放完成后自动切换到主素材」
            var d = WorkspaceStore.Instance.Data;
            if (!d.MasterAutoSwitch) return;
            if (string.IsNullOrWhiteSpace(d.MasterVideoPath) || !File.Exists(d.MasterVideoPath)) return;
            GoMaster(true);
        }

        /// <summary>切到主素材（自动/手动统一入口），淡入淡出无缝衔接；视频循环播放，图片驻留显示</summary>
        public CueItem GoMaster(bool auto)
        {
            var d = WorkspaceStore.Instance.Data;
            if (string.IsNullOrWhiteSpace(d.MasterVideoPath) || !File.Exists(d.MasterVideoPath))
            {
                if (!auto) StatusMessage?.Invoke("未设置主素材：请在 设置 → 主素材 中选择图片或视频文件");
                return null;
            }
            if (!auto) StageModeService.Instance.StopWarmup("手动主素材，暖场已停止");
            if (ProgramCue != null && ProgramCue.Type != CueType.Audio && ProgramCue.Type != CueType.Sfx &&
                string.Equals(Path.GetFullPath(ProgramCue.FilePath), Path.GetFullPath(d.MasterVideoPath), StringComparison.OrdinalIgnoreCase))
                return ProgramCue; // 已在主素材上，避免重复切换

            string ext = Path.GetExtension(d.MasterVideoPath).ToLowerInvariant();
            bool isImage = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif" || ext == ".webp" || ext == ".tif" || ext == ".tiff";
            var master = new CueItem
            {
                Title = "主素材",
                Type = isImage ? CueType.Image : CueType.Video,
                FilePath = d.MasterVideoPath,
                Loop = !isImage,
                Volume = 100
            };
            ProgramCue = master;
            PreviewCue = master;
            ShowToSurfaces(master, true);
            _previewSurface?.Show(master, TransitionType.Cut, 0, false, _masterVolume, false, false, 100);
            ProgramChanged?.Invoke(master);
            PreviewChanged?.Invoke(master);
            StatusMessage?.Invoke(auto ? "节目视频播放完毕，已无缝切换到主素材" : "已切至主素材");
            return master;
        }

        private void ShowToSurfaces(CueItem cue, bool animate)
        {
            _showSerial++; // 新的节目上屏：结束事件去重以本次展示号为基准
            if (cue != null) cue.HasPlayed = true;
            _monitor?.Show(cue, _transition, _transitionMs, animate, _masterVolume, _audioFollowVideo, _ducked, _duckLevel);
            _output?.Show(cue, _transition, _transitionMs, animate, _masterVolume, _audioFollowVideo, _ducked, _duckLevel);
            _outputWindow?.UpdateOverlay(cue);
        }

        /// <summary>素材画面拉伸/画面音量变更后即时应用到正在播出的节目（不重启播放）</summary>
        public void ApplyProgramStyle(CueItem cue)
        {
            if (cue == null) return;
            _monitor?.ApplyStyle(cue);
            _output?.ApplyStyle(cue);
        }
    }
}
