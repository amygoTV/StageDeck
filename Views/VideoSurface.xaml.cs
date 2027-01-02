using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using StarStage.Models;

namespace StarStage.Views
{
    /// <summary>双缓冲视频/图片/纯色播放面：支持硬切、淡入淡出、滑动转场</summary>
    public partial class VideoSurface : UserControl
    {
        private bool _activeIsA = true;
        private int _generation;
        private CueItem _current;
        // 素材级画面样式：拉伸模式 + 画面音量（v1.9.0）
        private double _screenVol = 1.0;
        private int _lastVolume;
        private bool _lastAudioEnabled;
        private bool _lastDucked;
        private int _lastDuckLevel;
        private double _appliedVol = -1;   // 当前已应用（或动画目标）的线性音量，用于闪避平滑过渡

        public CueItem Current => _current;
        public event Action<string> MediaError;
        /// <summary>节目视频自然播放结束（Loop 素材除外，Loop 会自动从头循环）</summary>
        public event Action ProgramEnded;

        // ===== 播放控制（借鉴倍好用监视器控制条）：暂停/继续/进度/时长 =====
        private MediaElement ActiveMedia => _activeIsA ? MediaA : MediaB;

        public bool IsVideoPlaying
        {
            get
            {
                var m = ActiveMedia;
                return m?.Source != null && _current?.Type == CueType.Video;
            }
        }

        public bool IsPaused { get; private set; }

        public TimeSpan Position
        {
            get { try { return IsVideoPlaying ? ActiveMedia.Position : TimeSpan.Zero; } catch { return TimeSpan.Zero; } }
        }

        public TimeSpan Duration
        {
            get
            {
                try
                {
                    var d = ActiveMedia.NaturalDuration;
                    return IsVideoPlaying && d.HasTimeSpan ? d.TimeSpan : TimeSpan.Zero;
                }
                catch { return TimeSpan.Zero; }
            }
        }

        public void TogglePause()
        {
            if (!IsVideoPlaying) return;
            try
            {
                if (IsPaused) { ActiveMedia.Play(); IsPaused = false; }
                else { ActiveMedia.Pause(); IsPaused = true; }
            }
            catch { }
        }

        public void Seek(TimeSpan t)
        {
            if (!IsVideoPlaying) return;
            try { ActiveMedia.Position = t; } catch { }
        }

        public void Restart()
        {
            if (!IsVideoPlaying) return;
            Seek(TimeSpan.Zero);
            try { if (IsPaused) { ActiveMedia.Play(); IsPaused = false; } } catch { }
        }

        public VideoSurface()
        {
            InitializeComponent();
            MediaA.RenderTransform = new TranslateTransform();
            MediaB.RenderTransform = new TranslateTransform();
            MediaA.MediaFailed += (s, e) => MediaError?.Invoke("视频解码失败：" + (_current?.Title ?? "") + " " + e.ErrorException?.Message);
            MediaB.MediaFailed += (s, e) => MediaError?.Invoke("视频解码失败：" + (_current?.Title ?? "") + " " + e.ErrorException?.Message);
            MediaA.MediaEnded += (s, e) => OnMediaEnded(MediaA);
            MediaB.MediaEnded += (s, e) => OnMediaEnded(MediaB);
        }

        private void OnMediaEnded(MediaElement m)
        {
            // 只有仍在播的主动画面才有效；转场中被停掉的旧画面不触发
            if (!ReferenceEquals(m, _activeIsA ? MediaA : MediaB)) return;
            if (_current?.Loop == true)
            {
                try { m.Position = TimeSpan.Zero; m.Play(); } catch { }
                return;
            }
            ProgramEnded?.Invoke();
        }

        public void Show(CueItem cue, TransitionType transition, int ms, bool animate, int volume, bool audioEnabled, bool ducked, int duckLevel)
        {
            var gen = ++_generation;
            _current = cue;
            IsPaused = false;
            _lastVolume = volume; _lastAudioEnabled = audioEnabled;
            _lastDucked = ducked; _lastDuckLevel = duckLevel;
            _screenVol = cue == null ? 1.0 : Math.Max(0, Math.Min(1, cue.ScreenVolume / 100.0));
            ApplyAudio(volume, audioEnabled, ducked, duckLevel);

            MediaA.BeginAnimation(UIElement.OpacityProperty, null);
            MediaB.BeginAnimation(UIElement.OpacityProperty, null);
            ColorLayer.BeginAnimation(UIElement.OpacityProperty, null);
            ((TranslateTransform)MediaA.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null);
            ((TranslateTransform)MediaB.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null);

            var prev = _activeIsA ? MediaA : MediaB;
            var next = _activeIsA ? MediaB : MediaA;
            bool useAnim = animate && ms > 0 && transition != TransitionType.Cut;
            double dur = Math.Max(0.08, ms / 1000.0);

            if (cue == null || cue.Type == CueType.Color)
            {
                string hex = cue?.ColorHex ?? "#000000";
                try { ColorLayer.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
                catch { ColorLayer.Background = Brushes.Black; }

                if (useAnim)
                {
                    AnimateOpacity(ColorLayer, 0, 1, dur, gen, null);
                    AnimateOpacity(prev, prev.Opacity, 0, dur, gen, () => SafeStop(prev, gen));
                }
                else
                {
                    ColorLayer.Opacity = 1;
                    SafeStop(prev, gen);
                    SafeStop(next, gen);
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(cue.FilePath) || !File.Exists(cue.FilePath))
            {
                ColorLayer.Background = Brushes.Black;
                ColorLayer.Opacity = 1;
                SafeStop(prev, gen);
                SafeStop(next, gen);
                return;
            }

            try
            {
                SafeStop(next, gen);
                next.Source = new Uri(Path.GetFullPath(cue.FilePath));
                ApplyStretch(next, cue.Stretch);
                next.Play();
            }
            catch
            {
                ColorLayer.Background = Brushes.Black;
                ColorLayer.Opacity = 1;
                return;
            }

            ((TranslateTransform)next.RenderTransform).X = 0;

            if (useAnim)
            {
                AnimateOpacity(next, 0, 1, dur, gen, () => SafeStop(prev, gen));
                if (transition == TransitionType.Slide)
                {
                    var slide = new DoubleAnimation(ActualWidth, 0, TimeSpan.FromSeconds(dur))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    ((TranslateTransform)next.RenderTransform).BeginAnimation(TranslateTransform.XProperty, slide);
                }
                AnimateOpacity(prev, prev.Opacity, 0, dur, gen, null);
                AnimateOpacity(ColorLayer, ColorLayer.Opacity, 0, dur, gen, null);
            }
            else
            {
                next.Opacity = 1;
                prev.Opacity = 0;
                ColorLayer.Opacity = 0;
                SafeStop(prev, gen);
            }
            _activeIsA = !_activeIsA;
        }

        public void SetCapture(BitmapSource frame)
        {
            if (frame == null)
            {
                CaptureLayer.Visibility = Visibility.Collapsed;
                CaptureLayer.Source = null;
                return;
            }
            CaptureLayer.Source = frame;
            CaptureLayer.Visibility = Visibility.Visible;
        }

        public void ClearCapture()
        {
            CaptureLayer.Visibility = Visibility.Collapsed;
            CaptureLayer.Source = null;
        }

        public void ApplyAudio(int volume, bool audioEnabled, bool ducked, int duckLevel, int fadeMs = 0)
        {
            double v = Math.Max(0, Math.Min(1, volume / 100.0)) * _screenVol;
            if (ducked) v *= Math.Max(0, Math.Min(1, duckLevel / 100.0));
            bool animate = fadeMs > 0 && _appliedVol >= 0 && Math.Abs(v - _appliedVol) > 0.0008;
            foreach (var m in new[] { MediaA, MediaB })
            {
                try
                {
                    if (animate)
                    {
                        var anim = new DoubleAnimation(_appliedVol, v, TimeSpan.FromMilliseconds(fadeMs))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                        };
                        m.BeginAnimation(MediaElement.VolumeProperty, anim);
                    }
                    else
                    {
                        m.BeginAnimation(MediaElement.VolumeProperty, null);
                        m.Volume = v;
                    }
                    m.IsMuted = !audioEnabled;
                }
                catch { }
            }
            _appliedVol = v;
        }

        /// <summary>素材画面样式变更后不重启直播出：更新正在播出的拉伸模式与画面音量</summary>
        public void ApplyStyle(CueItem cue)
        {
            if (cue == null || !ReferenceEquals(_current, cue)) return;
            _screenVol = Math.Max(0, Math.Min(1, cue.ScreenVolume / 100.0));
            ApplyAudio(_lastVolume, _lastAudioEnabled, _lastDucked, _lastDuckLevel);
            if (cue.Type == CueType.Video || cue.Type == CueType.Image)
            {
                var m = _activeIsA ? MediaA : MediaB;
                try { if (m.Source != null) ApplyStretch(m, cue.Stretch); } catch { }
            }
        }

        private static void ApplyStretch(MediaElement m, string mode)
        {
            m.Stretch = mode == "Fill" ? Stretch.Fill
                      : mode == "UniformToFill" ? Stretch.UniformToFill
                      : Stretch.Uniform;
        }

        public void Clear()
        {
            _generation++;
            _current = null;
            SafeStop(MediaA, _generation);
            SafeStop(MediaB, _generation);
            ColorLayer.Background = Brushes.Black;
            ColorLayer.Opacity = 1;
        }

        private static void SafeStop(MediaElement m, int gen)
        {
            try { m.Stop(); m.Source = null; } catch { }
            m.Opacity = 0;
            ((TranslateTransform)m.RenderTransform).X = 0;
        }

        private void AnimateOpacity(DependencyObject target, double from, double to, double seconds, int gen, Action completed)
        {
            var anim = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            };
            if (completed != null)
                anim.Completed += (s, e) => { if (gen == _generation) completed(); };
            if (target is UIElement el) el.BeginAnimation(UIElement.OpacityProperty, anim);
        }
    }
}
