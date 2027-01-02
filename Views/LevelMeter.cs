using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>
    /// 双声道声音电平指示（-60 dB ～ 0 dBFS，绿/黄/红分段 + 静态彩色分区 + 密集刻度与侧标 + 削波提示 + 实时峰值读数）。
    /// 位于 PROGRAM 与 PREVIEW 监视器之间，显示系统当前正在输出的声音电平（音乐/音效/视频声音），
    /// 用于对比不同素材的响度，方便统一声音大小。
    /// </summary>
    public sealed class LevelMeter : FrameworkElement
    {
        // 量程与色段阈值（dBFS）
        private const float MinDb = -60f;
        private const float YellowDb = -18f;
        private const float RedDb = -6f;

        // 平滑 / 保持参数（v2.4.2：提升响应灵敏度）
        private const float AttackFactor = 0.86f;          // 上升平滑系数（每帧趋近目标）
        private const double ReleaseDbPerSec = 42.0;       // 回落速度 dB/s
        private const double PeakHoldSeconds = 0.8;        // 峰值线保持时间
        private const double PeakFallDbPerSec = 24.0;      // 保持后峰值线下落速度 dB/s
        private const double ClipHoldSeconds = 1.3;        // 削波提示保持时间

        private static readonly Brush GreenBrush = Frozen(0x3D, 0xDC, 0x84);
        private static readonly Brush YellowBrush = Frozen(0xFF, 0xC8, 0x3D);
        private static readonly Brush RedBrush = Frozen(0xFF, 0x45, 0x4F);
        private static readonly Brush SlotBrush = Frozen(0x0D, 0x06, 0x09);
        // 静态彩色区段底纹（无信号时也显示绿/黄/红分区，亮条叠在其上）
        private static readonly Brush DimGreenBrush = Frozen(0x3D, 0xDC, 0x84, 92);
        private static readonly Brush DimYellowBrush = Frozen(0xFF, 0xC8, 0x3D, 96);
        private static readonly Brush DimRedBrush = Frozen(0xFF, 0x45, 0x4F, 100);

        // 显示状态（dBFS）
        private float _dispL = MinDb, _dispR = MinDb;        // 柱体显示电平（RMS）
        private float _holdL = MinDb, _holdR = MinDb;        // 峰值保持（用于底部峰值读数）
        private DateTime _holdAtL, _holdAtR;
        private DateTime _clipUntil = DateTime.MinValue;
        private DateTime _lastFrame = DateTime.MinValue;
        private bool _available;
        private bool _everPainted;

        public LevelMeter()
        {
            SnapsToDevicePixels = true;
            Loaded += (s, e) =>
            {
                ThemeService.Instance.ThemeChanged += OnThemeChanged;
                InvalidateVisual();
            };
            Unloaded += (s, e) => ThemeService.Instance.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(object sender, EventArgs e) => InvalidateVisual();

        /// <summary>是否已检测到可用的输出设备</summary>
        public bool Available => _available;

        /// <summary>
        /// 每帧推入最新电平（dBFS）。hasData=false 表示本帧没有新的音频数据（静音/无播放），电平将自然回落。
        /// </summary>
        public void SetData(float rmsDbL, float rmsDbR, float peakDbL, float peakDbR, bool hasData, bool available)
        {
            var now = DateTime.UtcNow;
            double dt = _lastFrame == DateTime.MinValue
                ? 0.033
                : Math.Max(0.004, Math.Min(0.2, (now - _lastFrame).TotalSeconds));
            _lastFrame = now;

            bool stateChanged = _available != available;
            _available = available;
            if (!available)
            {
                _dispL = _dispR = MinDb;
                _holdL = _holdR = MinDb;
                _clipUntil = DateTime.MinValue;
                if (stateChanged || _everPainted) InvalidateVisual();
                return;
            }

            float rl = hasData ? ClampDb(rmsDbL) : MinDb;
            float rr = hasData ? ClampDb(rmsDbR) : MinDb;
            float pl = hasData ? ClampDb(peakDbL) : MinDb;
            float pr = hasData ? ClampDb(peakDbR) : MinDb;

            _dispL = SmoothBar(_dispL, rl, dt);
            _dispR = SmoothBar(_dispR, rr, dt);
            UpdateHold(ref _holdL, ref _holdAtL, pl, now, dt);
            UpdateHold(ref _holdR, ref _holdAtR, pr, now, dt);
            _everPainted = true;
            InvalidateVisual();
        }

        private static float SmoothBar(float cur, float target, double dt)
        {
            if (target > cur)
                return cur + (target - cur) * AttackFactor;
            float next = cur - (float)(ReleaseDbPerSec * dt);
            return next < target ? target : next;
        }

        private static void UpdateHold(ref float hold, ref DateTime holdAt, float peak, DateTime now, double dt)
        {
            if (peak >= hold)
            {
                hold = peak;
                holdAt = now;
                return;
            }
            if ((now - holdAt).TotalSeconds > PeakHoldSeconds)
            {
                float next = hold - (float)(PeakFallDbPerSec * dt);
                hold = next < peak ? peak : next;
            }
        }

        private static float ClampDb(float db)
            => db < MinDb ? MinDb : db > 0f ? 0f : db;

        private static float Frac(float db)
        {
            float f = (db - MinDb) / (0f - MinDb);
            return f < 0f ? 0f : f > 1f ? 1f : f;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 60 || h < 60) return;

            bool available = _available;
            DateTime now = DateTime.UtcNow;
            bool clipping = available && now < _clipUntil;

            // ===== 卡片背景与边框 =====
            var cardRect = new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1));
            Brush borderBrush = clipping ? RedBrush : ThemeService.Instance.GetBrush("Border");
            dc.DrawRoundedRectangle(ThemeService.Instance.GetBrush("BgPanel"),
                new Pen(borderBrush, clipping ? 1.4 : 1.0), cardRect, 7, 7);

            double padL = 5.0;
            double labelW = 26.0;                // 右侧 dB 刻度数字栏
            double top = 22.0;                   // 顶部通道标签区
            double bottom = h - 19.0;            // 底部读数区之上
            if (bottom - top < 30) return;

            double gap = 4.0;
            double barsRight = w - padL - labelW - 2.0;
            double barW = (barsRight - padL - gap) / 2.0;
            if (barW < 3) return;
            double xL = padL;
            double xR = padL + barW + gap;

            // 顶部通道标签 L / R（加大加粗，跟随主题文字色）
            Brush chBrush = ThemeService.Instance.GetBrush("TextPrimary");
            DrawCenteredText(dc, "L", xL, barW, 0.5, 13.0, chBrush, FontWeights.Bold);
            DrawCenteredText(dc, "R", xR, barW, 0.5, 13.0, chBrush, FontWeights.Bold);

            // ===== 双声道槽体 =====
            DrawSlot(dc, xL, top, barW, bottom - top);
            DrawSlot(dc, xR, top, barW, bottom - top);

            // ===== 电平柱体（绿 / 黄 / 红分段） =====
            if (available)
            {
                DrawBar(dc, xL, barW, top, bottom, _dispL);
                DrawBar(dc, xR, barW, top, bottom, _dispR);
            }

            // ===== dB 刻度线（每 3 dB 一条，6 dB 加亮）+ 右侧刻度数字 =====
            DrawScale(dc, padL, barsRight, top, bottom);
            DrawLabels(dc, barsRight + 4.0, w - padL, top, bottom);

            // ===== 底部峰值读数（居中于柱体区） =====
            if (available)
            {
                float peak = Math.Max(_holdL, _holdR);
                float shown = peak <= MinDb + 0.05f ? MinDb : peak;
                string text = shown <= MinDb + 0.05f
                    ? "-∞"
                    : shown.ToString("0.0", CultureInfo.InvariantCulture);
                Brush readBrush = clipping
                    ? RedBrush
                    : shown >= RedDb ? RedBrush
                    : shown >= YellowDb ? YellowBrush
                    : ThemeService.Instance.GetBrush("TextSecondary");
                DrawCenteredText(dc, text, padL, barsRight - padL, h - 16.5, 10.2, readBrush);
            }
            else
            {
                DrawCenteredText(dc, "--", padL, barsRight - padL, h - 16.5, 10.2, ThemeService.Instance.GetBrush("TextMuted"));
            }
        }

        private static void DrawSlot(DrawingContext dc, double x, double top, double w, double h)
        {
            var rect = new Rect(x, top, w, h);
            dc.DrawRoundedRectangle(SlotBrush, new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 0.5), rect, 2, 2);
            // 静态彩色分区底纹：无信号/静音回落后也能看清绿 / 黄 / 红量程分区
            double bottom = top + h;
            double greenTop = bottom - Frac(YellowDb) * h;    // -18 dB 分界
            double yellowTop = bottom - Frac(RedDb) * h;      // -6 dB 分界
            dc.PushClip(new RectangleGeometry(rect, 2, 2));
            dc.DrawRectangle(DimGreenBrush, null, new Rect(x, greenTop, w, bottom - greenTop));
            dc.DrawRectangle(DimYellowBrush, null, new Rect(x, yellowTop, w, greenTop - yellowTop));
            dc.DrawRectangle(DimRedBrush, null, new Rect(x, top, w, yellowTop - top));
            dc.Pop();
        }

        private static void DrawBar(DrawingContext dc, double x, double w, double top, double bottom, float db)
        {
            double frac = Frac(db);
            if (frac <= 0.004) return;
            double total = bottom - top;
            double curTop = bottom - frac * total;

            double greenTop = bottom - Frac(YellowDb) * total;   // -18 dB 分界
            double yellowTop = bottom - Frac(RedDb) * total;     // -6 dB 分界

            // 绿段
            if (curTop < greenTop)
            {
                double y = Math.Max(curTop, greenTop);
                dc.DrawRectangle(GreenBrush, null, new Rect(x, y, w, bottom - y));
            }
            // 黄段
            if (curTop < greenTop)
            {
                double y0 = Math.Max(curTop, yellowTop);
                double y1 = greenTop;
                if (y1 > y0) dc.DrawRectangle(YellowBrush, null, new Rect(x, y0, w, y1 - y0));
            }
            // 红段
            if (curTop < yellowTop)
            {
                dc.DrawRectangle(RedBrush, null, new Rect(x, curTop, w, yellowTop - curTop));
            }
        }


        private static void DrawScale(DrawingContext dc, double x0, double x1, double top, double bottom)
        {
            double total = bottom - top;
            var minorPen = new Pen(new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)), 0.5);
            var majorPen = new Pen(new SolidColorBrush(Color.FromArgb(84, 255, 255, 255)), 0.8);
            for (int db = -57; db <= -3; db += 3)
            {
                double y = bottom - Frac(db) * total;
                bool major = db % 6 == 0;              // 6 dB 加亮：-54 / -48 / … / -6
                dc.DrawLine(major ? majorPen : minorPen, new Point(x0, y), new Point(x1, y));
            }
        }

        /// <summary>右侧刻度数字：0 / -6 / -12 … -54，垂直对齐各自刻度线；颜色跟随声压表分区（红 0～-6 / 黄 -12～-18 / 绿 -24 以下）</summary>
        private void DrawLabels(DrawingContext dc, double x0, double x1, double top, double bottom)
        {
            double total = bottom - top;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            double fs = 9.2;
            for (int db = 0; db >= -54; db -= 6)
            {
                double y = bottom - Frac(db) * total;
                string text = db == 0 ? "0" : db.ToString();
                Brush brush = db >= -6 ? RedBrush : db >= -18 ? YellowBrush : GreenBrush;
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, fs, brush, dpi);
                double tx = x0 + Math.Max(0, (x1 - x0 - ft.Width) / 2.0);
                double ty = y - ft.Height / 2.0;
                if (ty < 1) ty = 1;
                if (ty + ft.Height > bottom + 8) ty = bottom + 8 - ft.Height;
                dc.DrawText(ft, new Point(tx, ty));
            }
        }

        private void DrawCenteredText(DrawingContext dc, string text, double x, double w, double y, double fontSize, Brush brush, FontWeight? weight = null)
        {
            if (string.IsNullOrEmpty(text)) return;
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, weight ?? FontWeights.SemiBold, FontStretches.Normal),
                fontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double tx = x + Math.Max(0, (w - ft.Width) / 2.0);
            dc.DrawText(ft, new Point(tx, y));
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private static Brush Frozen(byte r, byte g, byte b, byte a)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }
    }
}
