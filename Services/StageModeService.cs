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
    /// · 暖场模式：素材列表循环——播放「当前选中素材页」中的视频/图片素材：视频自然播完自动切下一个，
    ///   图片驻留 WarmupImageSeconds 秒后前进，播完最后一个回到第一个；暖场期间任何情况都不跳主 KV
    ///   （暖场中手动上屏的素材播完后同样回到暖场列表继续循环），直到退出暖场或手动黑场/待机/主素材。
    /// · 演出模式：每个素材播放完成后自动跳转主 KV（主素材），按快捷键或点击素材再播放下一个。
    /// </summary>
    public sealed class StageModeService
    {
        public static StageModeService Instance { get; } = new StageModeService();

        public event Action<string> StatusMessage;
        public event Action StateChanged;

        public StageMode Mode { get; private set; } = StageMode.Normal;
        public string WarmupPageName { get; private set; } = "";
        public int CurrentIndex => _index;
        public int TotalCount => _paths.Count;

        private List<string> _paths = new List<string>();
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
            switch (mode)
            {
                case StageMode.Warmup:
                    if (!StartWarmup()) return; // 列表为空则不切换
                    break;
                case StageMode.Show:
                    StopImageTimer();
                    _currentCue = null;
                    _paths.Clear();
                    Mode = StageMode.Show;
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
                    _paths.Clear();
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
            StopImageTimer();
            Mode = StageMode.Normal;
            _currentCue = null;
            StateChanged?.Invoke();
            StatusMessage?.Invoke(reason);
        }

        private bool StartWarmup()
        {
            var d = WorkspaceStore.Instance.Data;
            var page = d.Pages.FirstOrDefault(p => p.Id == d.ActivePageId) ?? d.Pages.FirstOrDefault();
            var paths = new List<string>();
            if (page != null)
            {
                for (int i = 0; i < page.SlotCount; i++)
                {
                    var cue = page.Get(i);
                    if (cue == null || cue.Locked) continue;
                    if (cue.Type != CueType.Video && cue.Type != CueType.Image) continue;
                    if (string.IsNullOrWhiteSpace(cue.FilePath) || !File.Exists(cue.FilePath)) continue;
                    paths.Add(cue.FilePath);
                }
            }
            if (paths.Count == 0)
            {
                StatusMessage?.Invoke("当前素材页没有可播放的视频/图片：先导入素材，再开启暖场模式");
                return false;
            }
            _paths = paths;
            _index = 0;
            WarmupPageName = page?.Name ?? "";
            Mode = StageMode.Warmup;
            StateChanged?.Invoke();
            PlayCurrent($"暖场模式开始（页面「{WarmupPageName}」，共 {paths.Count} 个素材循环）");
            return true;
        }

        /// <summary>
        /// VideoBus 节目画面自然播放结束时回调（仅暖场模式调用）。
        /// 暖场只做列表循环：当前暖场素材播完 → 下一个（末尾回到第一个）；
        /// 暖场中手动上屏的其它素材播完 → 回到暖场列表继续循环；永远不跳主 KV。
        /// </summary>
        public bool OnProgramEnded(CueItem endedCue)
        {
            if (Mode != StageMode.Warmup || _paths.Count == 0) return false;
            if (endedCue != null && ReferenceEquals(_currentCue, endedCue))
                Advance();
            else
                PlayCurrent(null);
            return true;
        }

        private void Advance()
        {
            _index++;
            if (_index >= _paths.Count) _index = 0; // 循环
            PlayCurrent(null);
        }

        private void PlayCurrent(string startMsg)
        {
            if (Mode != StageMode.Warmup || _paths.Count == 0) return;
            StopImageTimer();
            string path = _paths[_index];
            bool image = IsImage(path);
            var d = WorkspaceStore.Instance.Data;
            _currentCue = new CueItem
            {
                Title = $"暖场 {_index + 1}/{_paths.Count} · {Path.GetFileNameWithoutExtension(path)}",
                Type = image ? CueType.Image : CueType.Video,
                FilePath = path,
                Loop = false, // 必须自然播完才能触发前进
                Volume = 100
            };
            VideoBus.Instance.QuickPlay(_currentCue);
            StatusMessage?.Invoke(startMsg != null
                ? $"{startMsg}：第 {_index + 1}/{_paths.Count} 个{(image ? "（图片驻留 " + Math.Max(1, d.WarmupImageSeconds) + " 秒）" : "")}"
                : $"暖场 → 第 {_index + 1}/{_paths.Count} 个");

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
