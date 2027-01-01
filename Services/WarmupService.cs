using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using StarStage.Models;

namespace StarStage.Services
{
    /// <summary>
    /// 暖场片列表：开场前在大屏按顺序循环播放。
    /// 视频自然播完自动切下一个；图片驻留 WarmupImageSeconds 秒后前进；
    /// 播完最后一个回到第一个，直到按下「停止暖场」或手动切黑场/主素材/待机图。
    /// </summary>
    public sealed class WarmupService
    {
        public static WarmupService Instance { get; } = new WarmupService();

        public event Action<string> StatusMessage;
        public event Action StateChanged;

        public bool IsActive { get; private set; }
        public int CurrentIndex => _index;
        public int TotalCount => _files.Count;

        private List<string> _files = new List<string>();
        private int _index;
        private CueItem _currentCue;
        private DispatcherTimer _imageTimer;

        private static readonly string[] ImageExt =
            { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

        private static bool IsImage(string path)
            => ImageExt.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

        /// <summary>开始暖场循环（从第一个开始）</summary>
        public void Start()
        {
            var d = WorkspaceStore.Instance.Data;
            var files = (d.WarmupFiles ?? new List<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f) && File.Exists(f)).ToList();
            if (files.Count == 0)
            {
                StatusMessage?.Invoke("暖场片列表为空：点工具栏「暖场片」添加视频或图片文件");
                return;
            }
            _files = files;
            _index = 0;
            IsActive = true;
            StateChanged?.Invoke();
            PlayCurrent("暖场开始");
        }

        /// <summary>停止暖场（停在当前画面，不动输出）</summary>
        public void Stop(string reason = "暖场已停止")
        {
            if (!IsActive) return;
            IsActive = false;
            StopImageTimer();
            _currentCue = null;
            StatusMessage?.Invoke(reason);
            StateChanged?.Invoke();
        }

        /// <summary>
        /// VideoBus 节目画面自然播放结束时回调。
        /// 暖场开启且结束的正是当前暖场素材时返回 true 并前进到下一个（循环）。
        /// </summary>
        public bool OnProgramEnded(CueItem endedCue)
        {
            if (!IsActive || endedCue == null) return false;
            if (!ReferenceEquals(_currentCue, endedCue)) return false;
            _index++;
            if (_index >= _files.Count) _index = 0; // 循环
            PlayCurrent(null);
            return true;
        }

        private void PlayCurrent(string startMsg)
        {
            if (!IsActive || _files.Count == 0) return;
            StopImageTimer();
            string path = _files[_index];
            bool image = IsImage(path);
            var d = WorkspaceStore.Instance.Data;
            _currentCue = new CueItem
            {
                Title = $"暖场 {_index + 1}/{_files.Count} · {Path.GetFileNameWithoutExtension(path)}",
                Type = image ? CueType.Image : CueType.Video,
                FilePath = path,
                Loop = false, // 必须自然播完才能触发前进
                Volume = 100
            };
            VideoBus.Instance.QuickPlay(_currentCue);
            StatusMessage?.Invoke(startMsg != null
                ? $"{startMsg}：第 {_index + 1}/{_files.Count} 个{(image ? "（图片驻留 " + Math.Max(1, d.WarmupImageSeconds) + " 秒）" : "")}"
                : $"暖场 → 第 {_index + 1}/{_files.Count} 个");

            if (image)
            {
                int sec = Math.Max(1, d.WarmupImageSeconds);
                _imageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(sec) };
                _imageTimer.Tick += (s, e) => { StopImageTimer(); if (IsActive) { _index++; if (_index >= _files.Count) _index = 0; PlayCurrent(null); } };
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
