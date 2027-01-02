using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using StarStage.Models;

namespace StarStage.Services
{
    /// <summary>舞台模式：普通 / 暖场 / 演出（三者互斥）</summary>
    public enum StageMode
    {
        Normal = 0,
        Warmup = 1,
        Show = 2
    }

    /// <summary>
    /// 舞台模式服务：
    /// · 暖场模式：素材列表循环——播放「当前选中素材页」中的视频/图片/音乐素材：视频自然播完自动切下一个，
    ///   图片驻留 WarmupImageSeconds 秒后前进，音乐自然播完下一首；播完最后一个回到第一个。
    ///   视频/图片条目照常上屏；音乐条目播放期间大屏自动切主 KV 画面垫场，暖场中的其它循环规则照旧
    ///   （暖场中手动上屏的素材播完后回到暖场列表继续循环），直到退出暖场或手动黑场/待机/主素材。
    /// · 演出模式：每个素材播放完成后自动跳转主 KV（主素材），按快捷键或点击素材再播放下一个。
    /// </summary>
    public sealed class StageModeService
    {
        public static StageModeService Instance { get; } = new StageModeService();

        private StageModeService()
        {
            // 暖场音乐：自然播完 / 被手动停止（停止全部、替换）都继续列表下一个，暖场循环不中断
            AudioEngine.Instance.CueFinishedNaturally += OnWarmupAudioFinished;
            AudioEngine.Instance.CueStoppedManually += OnWarmupAudioStopped;
        }

        public event Action<string> StatusMessage;
        public event Action StateChanged;

        public StageMode Mode { get; private set; } = StageMode.Normal;
        public string WarmupPageName { get; private set; } = "";
        public int CurrentIndex => _index;
        public int TotalCount => _entries.Count;

        /// <summary>当前暖场列表（视频 / 图片 / 音乐，按槽位顺序）</summary>
        private List<CueItem> _entries = new List<CueItem>();
        private CueItem _currentAudio;   // 当前暖场音乐（合成 cue，自然播完 / 手动停止都前进）
        private string _warmupPageId = "";
        private int _index;
        private CueItem _currentCue;
        private DispatcherTimer _imageTimer;

        private static readonly string[] ImageExt =
            { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

        private static bool IsImage(string path)
            => ImageExt.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

        /// <summary>切换暖场模式（开/关）</summary>
        public void ToggleWarmup() => SetMode(Mode == StageMode.Warmup ? StageMode.Normal : StageMode.Warmup);

        /// <summary>切换演出模式（开/关）</summary>
        public void ToggleShow() => SetMode(Mode == StageMode.Show ? StageMode.Normal : StageMode.Show);

        public void SetMode(StageMode mode)
        {
            if (mode == Mode) return;
            VideoBus.Instance.ClearAudioLinkage(); // 模式切换丢弃未收尾的联动登记
            switch (mode)
            {
                case StageMode.Warmup:
                    if (!StartWarmup()) return; // 列表为空则不切换
                    break;
                case StageMode.Show:
                    StopImageTimer();
                    _currentCue = null;
                    _entries.Clear();
                    Mode = StageMode.Show;
                    StopWarmupAudio();
                    StateChanged?.Invoke();
                    StatusMessage?.Invoke("演出模式已开启：素材播放完成自动回主 KV，点素材/按热键播放下一个");
                    var master = VideoBus.Instance.GoMaster(false); // 演出从主 KV 开始
                    if (master == null) StatusMessage?.Invoke("提示：未设置主素材，请先在 设置 → 主素材 中指定主 KV");
                    break;
                case StageMode.Normal:
                    bool wasWarmup = Mode == StageMode.Warmup;
                    StopImageTimer();
                    Mode = StageMode.Normal;
                    _currentCue = null;
                    _entries.Clear();
                    StopWarmupAudio();
                    StateChanged?.Invoke();
                    if (wasWarmup) StatusMessage?.Invoke("已退出暖场模式");
                    else StatusMessage?.Invoke("已退出演出模式");
                    break;
            }
        }

        /// <summary>手动黑场/待机/主素材时退出暖场（演出模式保留，不打断演出节奏）</summary>
        public void StopWarmup(string reason)
        {
            if (Mode != StageMode.Warmup) return;
            VideoBus.Instance.ClearAudioLinkage();
            StopImageTimer();
            Mode = StageMode.Normal;
            _currentCue = null;
            _entries.Clear();
            StopWarmupAudio();
            StateChanged?.Invoke();
            StatusMessage?.Invoke(reason);
        }

        private void StopWarmupAudio()
        {
            if (_currentAudio != null && AudioEngine.Instance.IsPlaying(_currentAudio))
                AudioEngine.Instance.Stop(_currentAudio);
            _currentAudio = null;
        }

        private bool StartWarmup()
        {
            var d = WorkspaceStore.Instance.Data;
            var page = d.Pages.FirstOrDefault(p => p.Id == d.ActivePageId) ?? d.Pages.FirstOrDefault();
            var entries = new List<CueItem>();
            if (page != null)
            {
                for (int i = 0; i < page.SlotCount; i++)
                {
                    var cue = page.Get(i);
                    if (cue == null || cue.Locked) continue;
                    if (cue.Type != CueType.Video && cue.Type != CueType.Image && cue.Type != CueType.Audio) continue;
                    if (string.IsNullOrWhiteSpace(cue.FilePath) || !File.Exists(cue.FilePath)) continue;
                    entries.Add(cue);
                }
            }
            if (entries.Count == 0)
            {
                StatusMessage?.Invoke("当前素材页没有可播放的视频/图片/音乐：先导入素材，再开启暖场模式");
                return false;
            }
            _entries = entries;
            _index = 0;
            _warmupPageId = page?.Id ?? "";
            WarmupPageName = page?.Name ?? "";
            Mode = StageMode.Warmup;
            StateChanged?.Invoke();
            PlayCurrent($"暖场模式开始（页面「{WarmupPageName}」，共 {entries.Count} 个素材循环）");
            return true;
        }

        /// <summary>页面改名后同步暖场提示中的页面名</summary>
        public void NotifyPageRenamed(string pageId, string newName)
        {
            if (Mode == StageMode.Warmup && !string.IsNullOrEmpty(pageId) && pageId == _warmupPageId)
                WarmupPageName = newName ?? "";
        }

        /// <summary>
        /// VideoBus 节目画面自然播放结束时回调（仅暖场模式调用）。
        /// 暖场只做列表循环：当前暖场素材播完 → 下一个（末尾回到第一个）；
        /// 暖场中手动上屏的其它素材播完 → 回到暖场列表继续循环；永远不跳主 KV。
        /// </summary>
        public bool OnProgramEnded(CueItem endedCue)
        {
            if (Mode != StageMode.Warmup || _entries.Count == 0) return false;
            if (endedCue != null && ReferenceEquals(_currentCue, endedCue))
            {
                if (endedCue.Type == CueType.Image) return false; // 图片由驻留计时器驱动前进，不参与播完分派
                Advance();
            }
            else if (endedCue != null && endedCue.Type == CueType.Video)
                PlayCurrent(null); // 暖场中手动插播的视频播完 → 回列表继续循环
            return true;
        }

        /// <summary>暖场中手动触发的音频（演出联动 / 手动插播音乐）结束后回到暖场列表继续</summary>
        public void ContinueAfterManualAudio()
        {
            if (Mode != StageMode.Warmup || _entries.Count == 0) return;
            if (_currentAudio != null && AudioEngine.Instance.IsPlaying(_currentAudio)) return; // 暖场自己的音乐还在播
            PlayCurrent(null);
        }

        /// <summary>暖场音乐自然播完 → 列表下一个（末尾回第一个）</summary>
        private void OnWarmupAudioFinished(CueItem cue)
        {
            if (Mode != StageMode.Warmup || _entries.Count == 0) return;
            if (cue != null && ReferenceEquals(cue, _currentAudio)) Advance();
        }

        /// <summary>暖场音乐被手动停止（停止全部 / 新音乐替换）→ 同样继续列表下一个，暖场不卡住</summary>
        private void OnWarmupAudioStopped(CueItem cue)
        {
            if (Mode != StageMode.Warmup || _entries.Count == 0) return;
            if (cue == null || !ReferenceEquals(cue, _currentAudio)) return;
            // 延迟到调度器空闲再前进：让「停止全部」等原始提示先显示，随后提示继续列表
            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp == null) { StatusMessage?.Invoke("暖场音乐已停止，继续列表下一个"); Advance(); return; }
            disp.BeginInvoke(new Action(() =>
            {
                if (Mode != StageMode.Warmup || _entries.Count == 0) return;
                if (cue == null || !ReferenceEquals(cue, _currentAudio)) return;
                StatusMessage?.Invoke("暖场音乐已停止，继续列表下一个");
                Advance();
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void Advance()
        {
            if (VideoBus.Instance.IsLinkageHolding) return; // 演出联动音乐播出中：暖场列表暂停推进，曲终后由 ContinueAfterManualAudio 续播
            _index++;
            if (_index >= _entries.Count) _index = 0; // 循环
            PlayCurrent(null);
        }

        private void PlayCurrent(string startMsg)
        {
            if (Mode != StageMode.Warmup || _entries.Count == 0) return;
            StopImageTimer();
            var entry = _entries[_index];
            var d = WorkspaceStore.Instance.Data;
            _currentAudio = null;

            // 音乐素材：走音频引擎播放（合成 cue，Loop 强制关闭以便自然播完前进；不改动按钮垫上的原素材）
            if (entry.Type == CueType.Audio)
            {
                _currentAudio = new CueItem
                {
                    Title = $"暖场 {_index + 1}/{_entries.Count} · {Path.GetFileNameWithoutExtension(entry.FilePath)}",
                    Type = CueType.Audio,
                    FilePath = entry.FilePath,
                    Loop = false,
                    Volume = 100
                };
                _currentCue = null;
                AudioEngine.Instance.Trigger(_currentAudio);
                // 暖场音乐：大屏自动切主 KV 画面垫场（已在主素材上不会重复切换；未设置主素材仅提示）
                VideoBus.Instance.GoMaster(true);
                StatusMessage?.Invoke(startMsg != null
                    ? $"{startMsg}：第 {_index + 1}/{_entries.Count} 个（音乐 · 主 KV 画面）"
                    : $"暖场 → 第 {_index + 1}/{_entries.Count} 个（音乐 · 主 KV 画面）");
                return;
            }

            bool image = entry.Type == CueType.Image || IsImage(entry.FilePath);
            _currentCue = new CueItem
            {
                Title = $"暖场 {_index + 1}/{_entries.Count} · {Path.GetFileNameWithoutExtension(entry.FilePath)}",
                Type = image ? CueType.Image : CueType.Video,
                FilePath = entry.FilePath,
                Loop = false, // 必须自然播完才能触发前进
                Volume = 100
            };
            VideoBus.Instance.QuickPlay(_currentCue);
            StatusMessage?.Invoke(startMsg != null
                ? $"{startMsg}：第 {_index + 1}/{_entries.Count} 个{(image ? "（图片驻留 " + Math.Max(1, d.WarmupImageSeconds) + " 秒）" : "")}"
                : $"暖场 → 第 {_index + 1}/{_entries.Count} 个");

            if (image)
            {
                int sec = Math.Max(1, d.WarmupImageSeconds);
                _imageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(sec) };
                _imageTimer.Tick += (s, e) => { StopImageTimer(); if (Mode == StageMode.Warmup) Advance(); };
                _imageTimer.Start();
            }
        }

        private void StopImageTimer()
        {
            if (_imageTimer == null) return;
            _imageTimer.Stop();
            _imageTimer = null;
        }
    }
}
