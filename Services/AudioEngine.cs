using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using StarStage.Models;

namespace StarStage.Services
{
    /// <summary>
    /// Sports Sounds Pro 模式的音频引擎：
    /// 音效按钮垫 / 多曲套播（最多5路）/ 背景音乐单轨 / 淡入淡出 / 语音闪避(Ducking) /
    /// 起播偏移(跳过开头静音) / 循环 / 自动连播与手动连播 / 实时进度
    /// </summary>
    public sealed class AudioEngine
    {
        public static AudioEngine Instance { get; } = new AudioEngine();

        public event Action<CueItem, bool> CuePlayStateChanged;
        public event Action ChannelsChanged;
        public event Action<CueItem> AutoNextRequested;
        public event Action<string> StatusMessage;
        /// <summary>音乐/音效自然播放到结尾（非循环、非手动停止）时触发</summary>
        public event Action<CueItem> CueFinishedNaturally;
        /// <summary>被手动淡出停止（再点按钮 / 停止全部 / 新音乐替换旧音乐）时触发</summary>
        public event Action<CueItem> CueStoppedManually;

        /// <summary>正在播放的背景音乐快照（主界面右下角进度条用）</summary>
        public sealed class NowPlayingInfo
        {
            public string Title;
            public string FilePath;
            public TimeSpan Position;
            public TimeSpan Duration;
            public int VolumePercent;
            public bool Paused;
        }

        /// <summary>取最近开始且未在淡出的背景音乐通道信息；无则返回 null</summary>
        public NowPlayingInfo GetNowPlayingMusic()
        {
            Channel best = null;
            foreach (var ch in _channels)
            {
                if (!ch.IsMusic || ch.FadingOut) continue;
                if (best == null || ch.StartedAt > best.StartedAt) best = ch;
            }
            if (best == null) return null;
            var np = new NowPlayingInfo
            {
                Title = best.Cue?.Title ?? "",
                FilePath = best.Cue?.FilePath ?? "",
                Duration = best.Duration,
                VolumePercent = (int)Math.Round(best.CurrentVolume * 100),
                Paused = best.Paused
            };
            try { np.Position = best.Player.Position; } catch { }
            if (np.Duration <= TimeSpan.Zero && best.Cue.DurationSec > 0)
                np.Duration = TimeSpan.FromSeconds(best.Cue.DurationSec);
            if (np.Duration > TimeSpan.Zero && np.Position > np.Duration) np.Position = np.Duration;
            return np;
        }

        private sealed class Channel
        {
            public string Id = Guid.NewGuid().ToString("N");
            public CueItem Cue;
            public MediaPlayer Player;
            public bool IsMusic;
            public double BaseVolume;   // 0..1 不含总控与闪避
            public double CurrentVolume;
            public double TargetVolume;
            public double FadeRate;     // 每秒音量变化量（淡入 / 闪避 / 调音平滑）
            public double FadeOutRate;  // 淡出时每秒音量变化量
            public bool FadingOut;
            public bool Stopping;
            public bool Paused;
            public TimeSpan Duration;
            public DateTime StartedAt;
        }

        private readonly List<Channel> _channels = new List<Channel>();
        private readonly DispatcherTimer _tick;
        private DateTime _lastTick = DateTime.MinValue;
        private bool _duckOn;
        private bool _multiPlay = true;
        private bool _autoNext;
        private bool _manualNext;
        private int _masterVolume = 90;
        private int _musicVolume = 80;
        private int _sfxVolume = 90;
        private int _duckLevel = 25;
        private int _duckFadeMs = 400;
        private int _maxMultiPlay = 5;
        private CueItem _lastFinished;

        public IReadOnlyList<CueItem> ActiveCues
        {
            get { var list = new List<CueItem>(); foreach (var c in _channels) list.Add(c.Cue); return list; }
        }

        public bool IsDucking => _duckOn;
        public bool MultiPlayMode { get => _multiPlay; set => _multiPlay = value; }
        public bool AutoPlayNext { get => _autoNext; set => _autoNext = value; }
        public bool ManualNext { get => _manualNext; set => _manualNext = value; }
        public CueItem LastFinished => _lastFinished;

        private AudioEngine()
        {
            _tick = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _tick.Tick += OnTick;
            _tick.Start();
        }

        public void ApplySettings(WorkspaceData d)
        {
            _masterVolume = Clamp(d.MasterVolume);
            _musicVolume = Clamp(d.MusicVolume);
            _sfxVolume = Clamp(d.SfxVolume);
            _duckLevel = Clamp(d.DuckLevel);
            _duckFadeMs = Math.Max(60, d.DuckFadeMs);
            _maxMultiPlay = Math.Max(1, d.MaxMultiPlay);
            _multiPlay = d.MultiPlayMode;
            _autoNext = d.AutoPlayNext;
            _manualNext = d.ManualNext;
            RecalcAllTargets(true);
        }

        public void SetVolumes(int master, int music, int sfx)
        {
            _masterVolume = Clamp(master);
            _musicVolume = Clamp(music);
            _sfxVolume = Clamp(sfx);
            RecalcAllTargets(true);
        }

        public void SetDuck(bool on)
        {
            if (_duckOn == on) return;
            _duckOn = on;
            RecalcAllTargets(true);
            ChannelsChanged?.Invoke();
        }

        public void ToggleDuck() => SetDuck(!_duckOn);

        public bool IsPlaying(CueItem cue)
        {
            if (cue == null) return false;
            foreach (var ch in _channels)
                if (ReferenceEquals(ch.Cue, cue) || ch.Cue?.Id == cue.Id) return true;
            return false;
        }

        /// <summary>音频是否在正常播出（排除淡出停止 / 手动停止中的通道，触发替换的收尾判断用）</summary>
        public bool IsActivelyPlaying(CueItem cue)
        {
            if (cue == null) return false;
            foreach (var ch in _channels)
                if ((ReferenceEquals(ch.Cue, cue) || ch.Cue?.Id == cue.Id) && !ch.Stopping && !ch.FadingOut)
                    return true;
            return false;
        }

        /// <summary>点击 / 热键触发音频或音效按钮；返回是否成功触发</summary>
        public bool Trigger(CueItem cue)
        {
            if (cue == null || cue.Locked) return false;
            if (cue.Type != CueType.Audio && cue.Type != CueType.Sfx) return false;
            if (string.IsNullOrWhiteSpace(cue.FilePath) || !File.Exists(cue.FilePath))
            {
                StatusMessage?.Invoke($"「{cue.Title}」未指定有效音频文件，右键按钮编辑");
                return false;
            }
            cue.HasPlayed = true;

            var existing = Find(cue);
            if (existing != null)
            {
                // SportsSound 行为：再次点击播放中的按钮 → 淡出停止该条
                FadeOutAndRemove(existing, Math.Max(120, cue.FadeOutMs));
                return true;
            }

            bool isMusic = cue.Type == CueType.Audio;
            if (!isMusic && !_multiPlay)
            {
                foreach (var ch in new List<Channel>(_channels))
                    if (!ch.IsMusic) FadeOutAndRemove(ch, Math.Min(300, cue.FadeOutMs));
            }
            else if (!isMusic)
            {
                int sfxCount = 0;
                foreach (var ch in _channels) if (!ch.IsMusic) sfxCount++;
                if (sfxCount >= _maxMultiPlay)
                {
                    Channel oldest = null;
                    foreach (var ch in _channels)
                        if (!ch.IsMusic && (oldest == null || ch.StartedAt < oldest.StartedAt)) oldest = ch;
                    if (oldest != null) FadeOutAndRemove(oldest, 200);
                }
            }
            else
            {
                // 背景音乐为单轨：新音乐淡出替换旧音乐
                foreach (var ch in new List<Channel>(_channels))
                    if (ch.IsMusic) FadeOutAndRemove(ch, Math.Min(400, cue.FadeOutMs));
            }

            var player = new MediaPlayer();
            var channel = new Channel
            {
                Cue = cue,
                Player = player,
                IsMusic = isMusic,
                BaseVolume = Clamp(cue.Volume) / 100.0,
                CurrentVolume = 0,
                StartedAt = DateTime.Now
            };
            channel.TargetVolume = EffectiveVolume(channel);

            player.MediaOpened += (s, e) =>
            {
                RunOnUi(() =>
                {
                    if (!_channels.Contains(channel)) return;
                    try
                    {
                        channel.Duration = player.NaturalDuration.HasTimeSpan
                            ? player.NaturalDuration.TimeSpan : TimeSpan.Zero;
                        if (cue.StartOffsetMs > 0 && channel.Duration > TimeSpan.Zero)
                        {
                            var offset = TimeSpan.FromMilliseconds(cue.StartOffsetMs);
                            if (offset < channel.Duration.Subtract(TimeSpan.FromMilliseconds(250)))
                                player.Position = offset;
                        }
                        cue.DurationSec = channel.Duration.TotalSeconds;
                        channel.TargetVolume = EffectiveVolume(channel);
                        int fadeIn = Math.Max(0, cue.FadeInMs);
                        if (fadeIn > 0)
                        {
                            // 淡入：起播前先置 0，再按配置毫秒数线性升到目标音量（避免从 MediaPlayer 默认 0.5 突然跳变）
                            channel.CurrentVolume = 0;
                            channel.FadeRate = channel.TargetVolume / (fadeIn / 1000.0);
                        }
                        else
                        {
                            channel.CurrentVolume = channel.TargetVolume;
                            channel.FadeRate = 0;
                        }
                        player.Volume = channel.CurrentVolume;
                        player.Play();
                        cue.IsPlaying = true;
                        cue.Progress = 0;
                        CuePlayStateChanged?.Invoke(cue, true);
                        ChannelsChanged?.Invoke();
                    }
                    catch (Exception ex) { StatusMessage?.Invoke("播放失败：" + ex.Message); }
                });
            };
            player.MediaFailed += (s, e) =>
            {
                RunOnUi(() =>
                {
                    channel.Stopping = true;
                    CueStoppedManually?.Invoke(channel.Cue); // 播放失败也让暖场列表继续
                    Remove(channel);
                    StatusMessage?.Invoke($"无法播放「{cue.Title}」：文件格式不受支持或文件损坏");
                });
            };

            _channels.Add(channel);
            try { player.Open(new Uri(Path.GetFullPath(cue.FilePath))); }
            catch (Exception ex)
            {
                Remove(channel);
                StatusMessage?.Invoke("打开音频失败：" + ex.Message);
            }
            ChannelsChanged?.Invoke();
            return true;
        }

        public void Stop(CueItem cue)
        {
            var ch = Find(cue);
            if (ch != null) FadeOutAndRemove(ch, Math.Max(120, cue.FadeOutMs));
        }

        /// <summary>空格：第一次淡出停止，第二次立即停止（由主窗按状态调用）</summary>
        public void StopAll(bool fade)
        {
            foreach (var ch in new List<Channel>(_channels))
            {
                if (fade)
                {
                    FadeOutAndRemove(ch, Math.Max(120, ch.Cue.FadeOutMs));
                }
                else
                {
                    // 立即停止同样要通知（暖场列表据此继续下一个）
                    ch.Stopping = true;
                    ch.Cue.IsPlaying = false;
                    CuePlayStateChanged?.Invoke(ch.Cue, false);
                    CueStoppedManually?.Invoke(ch.Cue);
                    Remove(ch);
                }
            }
            _lastFinished = null;
            ChannelsChanged?.Invoke();
        }

        public void TogglePause()
        {
            bool anyPlaying = false;
            foreach (var ch in _channels) if (!ch.Paused) { anyPlaying = true; break; }
            foreach (var ch in _channels)
            {
                try
                {
                    if (anyPlaying) { ch.Player.Pause(); ch.Paused = true; }
                    else { ch.Player.Play(); ch.Paused = false; }
                }
                catch { }
            }
            StatusMessage?.Invoke(anyPlaying ? "已暂停全部音频" : "已继续全部音频");
        }

        public void PlayNextAfterFinish()
        {
            if (_lastFinished == null) return;
            var cue = _lastFinished;
            _lastFinished = null;
            AutoNextRequested?.Invoke(cue);
        }

        private Channel Find(CueItem cue)
        {
            if (cue == null) return null;
            foreach (var ch in _channels)
                if (ReferenceEquals(ch.Cue, cue) || ch.Cue?.Id == cue.Id) return ch;
            return null;
        }

        private double EffectiveVolume(Channel ch)
        {
            double group = ch.IsMusic ? _musicVolume : _sfxVolume;
            // 闪避只压低背景音乐（视频侧由 VideoBus 同步压低）；解说 / 音效本身不压低，否则越闪越小
            double duck = _duckOn && ch.IsMusic ? _duckLevel / 100.0 : 1.0;
            return Math.Max(0, Math.Min(1, ch.BaseVolume * (_masterVolume / 100.0) * (group / 100.0) * duck));
        }

        private void RecalcAllTargets(bool smooth)
        {
            double fadeSec = Math.Max(0.03, _duckFadeMs / 1000.0);
            foreach (var ch in _channels)
            {
                if (ch.FadingOut) continue;
                ch.TargetVolume = EffectiveVolume(ch);
                double diff = Math.Abs(ch.TargetVolume - ch.CurrentVolume);
                if (!smooth || diff < 0.0005)
                {
                    ch.CurrentVolume = ch.TargetVolume;
                    ch.FadeRate = 0;
                    try { ch.Player.Volume = ch.CurrentVolume; } catch { }
                }
                else
                {
                    ch.FadeRate = diff / fadeSec;   // 按配置的闪避/平滑毫秒数线性过渡
                }
            }
        }

        private void FadeOutAndRemove(Channel ch, int fadeMs)
        {
            if (ch == null || ch.FadingOut) return;
            ch.FadingOut = true;
            ch.Stopping = true;
            ch.FadeOutRate = Math.Max(0.003, ch.CurrentVolume / Math.Max(0.03, fadeMs / 1000.0));
            ch.Cue.IsPlaying = false;
            CuePlayStateChanged?.Invoke(ch.Cue, false);
            CueStoppedManually?.Invoke(ch.Cue);
        }

        private void Remove(Channel ch)
        {
            if (ch == null) return;
            _channels.Remove(ch);
            ch.Cue.IsPlaying = false;
            ch.Cue.Progress = 0;
            try { ch.Player.Stop(); ch.Player.Close(); } catch { }
            CuePlayStateChanged?.Invoke(ch.Cue, false);
            ChannelsChanged?.Invoke();
        }

        private void OnTick(object sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            double dt = _lastTick == DateTime.MinValue
                ? 0.03
                : Math.Max(0.005, Math.Min(0.2, (now - _lastTick).TotalSeconds));
            _lastTick = now;
            if (_channels.Count == 0) return;
            bool changed = false;
            foreach (var ch in new List<Channel>(_channels))
            {
                if (ch.FadingOut)
                {
                    ch.CurrentVolume = Math.Max(0, ch.CurrentVolume - ch.FadeOutRate * dt);
                    try { ch.Player.Volume = ch.CurrentVolume; } catch { }
                    if (ch.CurrentVolume <= 0.0008)
                    {
                        Remove(ch);
                        changed = true;
                    }
                    continue;
                }

                // 淡入 / 闪避 / 调音平滑：按真实经过时间推进，速度与配置毫秒数一致
                if (ch.FadeRate > 0 && Math.Abs(ch.CurrentVolume - ch.TargetVolume) > 0.0005)
                {
                    if (ch.CurrentVolume < ch.TargetVolume)
                        ch.CurrentVolume = Math.Min(ch.TargetVolume, ch.CurrentVolume + ch.FadeRate * dt);
                    else
                        ch.CurrentVolume = Math.Max(ch.TargetVolume, ch.CurrentVolume - ch.FadeRate * dt);
                    try { ch.Player.Volume = ch.CurrentVolume; } catch { }
                    if (Math.Abs(ch.CurrentVolume - ch.TargetVolume) <= 0.0005) ch.FadeRate = 0;
                }

                if (ch.Paused) continue;

                try
                {
                    if (ch.Duration > TimeSpan.Zero)
                    {
                        var pos = ch.Player.Position;
                        ch.Cue.Progress = Math.Max(0, Math.Min(1, pos.TotalSeconds / ch.Duration.TotalSeconds));
                        if (pos + TimeSpan.FromMilliseconds(160) >= ch.Duration)
                        {
                            if (ch.Cue.Loop)
                            {
                                ch.Player.Position = ch.Cue.StartOffsetMs > 0
                                    ? TimeSpan.FromMilliseconds(ch.Cue.StartOffsetMs) : TimeSpan.Zero;
                                ch.Player.Play();
                                ch.Cue.Progress = 0;
                            }
                            else
                            {
                                _lastFinished = ch.Cue;
                                Remove(ch);
                                changed = true;
                                CueFinishedNaturally?.Invoke(ch.Cue);
                                if (_autoNext && !_manualNext)
                                    AutoNextRequested?.Invoke(_lastFinished);
                            }
                        }
                    }
                }
                catch { }
            }
            if (changed) ChannelsChanged?.Invoke();
        }

        private static int Clamp(int v) => v < 0 ? 0 : v > 100 ? 100 : v;

        private static void RunOnUi(Action action)
        {
            var disp = Application.Current?.Dispatcher;
            if (disp == null) return;
            if (disp.CheckAccess()) action();
            else disp.BeginInvoke(action);
        }
    }
}
