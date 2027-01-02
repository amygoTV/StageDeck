using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>
    /// Broadcast 风格音乐播放进度条（主界面右下角常驻，替代原 F7 独立音控台）：
    /// · 顶行：♪ 曲名 + 右侧音量百分比（暂停时显示 ⏸ 暂停）
    /// · 中部：Total Time / Elapsed / Remaining 三列大号等宽数字（主题字色 / 强调色 / 警示色）
    /// · 底部：波形概览 + 红色播放头（峰值用 NAudio 后台解码一次并按文件缓存）
    /// 无音乐播放时显示待机态（--:-- 与低幅基线波形）。自绘控件，10 fps 刷新。
    /// </summary>
    public sealed class NowPlayingBar : FrameworkElement
    {
        private const int PeakBuckets = 220;
        private const int MaxCache = 24;

        private static readonly ConcurrentDictionary<string, float[]> PeakCache = new ConcurrentDictionary<string, float[]>();
        private static readonly HashSet<string> PeakPending = new HashSet<string>();
        private static readonly object PeakLock = new object();

        private readonly DispatcherTimer _timer;
        private AudioEngine.NowPlayingInfo _info;

        private static readonly Typeface UiFont = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface MonoFont = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        private static readonly Color WaveIdleColor = Color.FromArgb(0xC8, 0x5A, 0x6E, 0x96);
        private static readonly Color WaveActiveColor = Color.FromArgb(0xE6, 0xC6, 0xD6, 0xF2);
        private static readonly Color PlayheadColor = Color.FromRgb(0xE8, 0x39, 0x4A);

        public NowPlayingBar()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (s, e) => { _info = AudioEngine.Instance.GetNowPlayingMusic(); InvalidateVisual(); };
            _timer.Start();
            IsHitTestVisible = false;
            ThemeService.Instance.ThemeChanged += (s, e) => InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 60 || h < 60) return;
            double pd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            var bg = ThemeService.Instance.GetBrush("BgCard");
            var border = ThemeService.Instance.GetBrush("Border");
            var textPri = ThemeService.Instance.GetBrush("TextPrimary");
            var textSec = ThemeService.Instance.GetBrush("TextSecondary");
            var textMut = ThemeService.Instance.GetBrush("TextMuted");
            var accent = ThemeService.Instance.GetBrush("Accent");
            var danger = ThemeService.Instance.GetBrush("DangerColor");

            dc.DrawRoundedRectangle(bg, new Pen(border, 1), new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);

            double pad = 12;
            var info = _info;
            bool hasTrack = info != null;

            // ---- 顶行：曲名 + 状态 ----
            string title = hasTrack ? info.Title : "";
            if (string.IsNullOrWhiteSpace(title)) title = hasTrack ? "背景音乐" : "未在播放音乐";
            double rightW = 64;
            DrawEllipsized(dc, "♪ " + title, UiFont, 12, textPri, pad, 8, w - pad * 2 - rightW - 6, pd);
            string right = hasTrack ? (info.Paused ? "⏸ 暂停" : info.VolumePercent + "%") : "待机";
            var rightBrush = hasTrack && info.Paused ? danger : textSec;
            var ftR = MakeText(right, UiFont, 12, rightBrush, pd);
            dc.DrawText(ftR, new Point(w - pad - rightW + (rightW - ftR.Width), 8));

            // ---- 数字行：Total / Elapsed / Remaining ----
            double rowY = 32;
            double colW = (w - pad * 2) / 3;
            string total = "--:--", elapsed = "--:--", remaining = "--:--";
            if (hasTrack && info.Duration > TimeSpan.Zero)
            {
                total = Format(info.Duration);
                elapsed = Format(info.Position);
                remaining = Format(TimeSpan.FromMilliseconds(Math.Max(0, (info.Duration - info.Position).TotalMilliseconds)));
            }
            else if (hasTrack)
            {
                elapsed = Format(info.Position); // 时长未知（还没 MediaOpened）时至少显示已播
            }
            DrawColumn(dc, "Total Time", total, textPri, pad, colW, rowY, pd);
            DrawColumn(dc, "Elapsed", elapsed, accent, pad + colW, colW, rowY, pd);
            DrawColumn(dc, "Remaining", remaining, danger, pad + colW * 2, colW, rowY, pd);

            // ---- 波形 + 播放头 ----
            double waveH = 30;
            double waveTop = h - waveH - 16;
            DrawWave(dc, info, pad, waveTop, w - pad * 2, waveH);
        }

        private void DrawColumn(DrawingContext dc, string label, string value, Brush valueBrush, double x, double colW, double y, double pd)
        {
            var ftLabel = MakeText(label, UiFont, 9.5, ThemeService.Instance.GetBrush("TextMuted"), pd);
            dc.DrawText(ftLabel, new Point(x + (colW - ftLabel.Width) / 2, y));
            var ftValue = MakeText(value, MonoFont, 20, valueBrush, pd);
            dc.DrawText(ftValue, new Point(x + (colW - ftValue.Width) / 2, y + 13));
        }

        private void DrawWave(DrawingContext dc, AudioEngine.NowPlayingInfo info, double x, double y, double w, double h)
        {
            float[] peaks = null;
            if (info != null && !string.IsNullOrWhiteSpace(info.FilePath)) peaks = GetPeaks(info.FilePath);

            double progress = 0;
            if (info != null && info.Duration > TimeSpan.Zero)
                progress = Math.Max(0, Math.Min(1, info.Position.TotalSeconds / info.Duration.TotalSeconds));

            var idle = new SolidColorBrush(WaveIdleColor); idle.Freeze();
            var active = new SolidColorBrush(WaveActiveColor); active.Freeze();
            var head = new SolidColorBrush(PlayheadColor); head.Freeze();

            int n = peaks != null ? peaks.Length : PeakBuckets;
            double bw = w / n;
            double mid = y + h / 2;
            for (int i = 0; i < n; i++)
            {
                float p = peaks != null ? peaks[i] : 0.08f; // 待机：低幅基线
                double bh = Math.Max(2, p * (h - 4));
                var brush = (double)i / n < progress ? active : idle;
                dc.DrawRoundedRectangle(brush, null, new Rect(x + i * bw, mid - bh / 2, Math.Max(1, bw - 1), bh), 1, 1);
            }
            if (info != null && info.Duration > TimeSpan.Zero)
            {
                double px = x + progress * w;
                dc.DrawRoundedRectangle(head, null, new Rect(px - 1, y - 2, 2, h + 4), 1, 1);
                var tri = new StreamGeometry();
                using (var g = tri.Open())
                {
                    g.BeginFigure(new Point(px - 4.5, y - 9), true, true);
                    g.LineTo(new Point(px + 4.5, y - 9), true, false);
                    g.LineTo(new Point(px, y - 2), true, false);
                    g.Close();
                }
                tri.Freeze();
                dc.DrawGeometry(head, null, tri);
            }
        }

        /// <summary>取波形峰值；未缓存则后台解码（NAudio），期间返回 null（画基线）</summary>
        private float[] GetPeaks(string path)
        {
            string key;
            try { key = Path.GetFullPath(path); } catch { return null; }
            if (PeakCache.TryGetValue(key, out var cached)) return cached;
            lock (PeakLock)
            {
                if (!PeakPending.Add(key)) return null;
            }
            Task.Run(() =>
            {
                float[] peaks = null;
                try { peaks = ComputePeaks(key); } catch { }
                PeakCache[key] = peaks;
                lock (PeakLock) { PeakPending.Remove(key); }
                try { Dispatcher.BeginInvoke(new Action(() => InvalidateVisual()), DispatcherPriority.Background); } catch { }
                // 控制缓存规模：超出上限时随机淘汰（正在显示的文件下次会自动重算）
                while (PeakCache.Count > MaxCache)
                {
                    foreach (var k in PeakCache.Keys)
                    {
                        PeakCache.TryRemove(k, out _);
                        break;
                    }
                }
            });
            return null;
        }

        /// <summary>解码整轨并降采样为峰值包络（0..1，已按最大值归一化）；仅支持 16-bit PCM / 32-bit float（其余返回 null 画基线）</summary>
        private static float[] ComputePeaks(string path)
        {
            using var reader = new NAudio.Wave.MediaFoundationReader(path);
            var wf = reader.WaveFormat;
            int channels = Math.Max(1, wf.Channels);
            int blockAlign = Math.Max(1, wf.BlockAlign);
            int bytesPer = wf.BitsPerSample / 8;
            bool isFloat = wf.Encoding == NAudio.Wave.WaveFormatEncoding.IeeeFloat;
            if (bytesPer != 2 && !(isFloat && bytesPer == 4)) return null;
            long frames = reader.Length / blockAlign;
            if (frames < 64) return null;
            var maxima = new float[PeakBuckets];
            var buf = new byte[4096 * blockAlign];
            long done = 0;
            int read;
            while ((read = reader.Read(buf, 0, buf.Length)) > 0)
            {
                int fr = read / blockAlign;
                for (int f = 0; f < fr; f++)
                {
                    int b = (int)((done + f) * PeakBuckets / frames);
                    if (b >= PeakBuckets) b = PeakBuckets - 1;
                    int o = f * blockAlign;
                    for (int c = 0; c < channels; c++)
                    {
                        int so = o + c * bytesPer;
                        float v = isFloat
                            ? Math.Abs(BitConverter.ToSingle(buf, so))
                            : Math.Abs(BitConverter.ToInt16(buf, so)) / 32768f;
                        if (v > maxima[b]) maxima[b] = v;
                    }
                }
                done += fr;
                if (done >= frames) break;
            }
            float mx = 0f;
            foreach (var p in maxima) if (p > mx) mx = p;
            if (mx < 0.04f) mx = 0.04f;
            for (int i = 0; i < PeakBuckets; i++) maxima[i] = Math.Min(1f, maxima[i] / mx);
            return maxima;
        }

        private static string Format(TimeSpan? ts)
        {
            if (ts == null || ts.Value < TimeSpan.Zero) return "--:--";
            var t = ts.Value;
            if (t.TotalHours >= 1)
                return ((int)t.TotalHours).ToString("0") + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
            return ((int)t.TotalMinutes).ToString("00") + ":" + t.Seconds.ToString("00");
        }

        private static FormattedText MakeText(string s, Typeface face, double size, Brush brush, double pd)
        {
            return new FormattedText(s ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, pd);
        }

        private static void DrawEllipsized(DrawingContext dc, string s, Typeface face, double size, Brush brush, double x, double y, double maxW, double pd)
        {
            var ft = MakeText(s, face, size, brush, pd);
            if (ft.Width <= maxW || maxW <= 0)
            {
                dc.DrawText(ft, new Point(x, y));
                return;
            }
            string t = s ?? "";
            while (t.Length > 1)
            {
                t = t.Substring(0, t.Length - 1);
                var ft2 = MakeText(t + "…", face, size, brush, pd);
                if (ft2.Width <= maxW)
                {
                    dc.DrawText(ft2, new Point(x, y));
                    return;
                }
            }
        }
    }
}
