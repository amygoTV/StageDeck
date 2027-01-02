using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>
    /// 广播级 LED 点阵双声道电平表（-60 dB ～ 0 dBFS）：
    /// 30 段 LED 点阵（每段 2 dB）+ 绿（-18 以下）/ 黄（-18～-6）/ 红（-6～0）分区 +
    /// 侧面密集刻度（每 3 dB 一档，6 dB 加亮）与分区同色 dB 标数 + 左右声道独立峰值读数 + 削波提示。
    /// 位于 PROGRAM 与 PREVIEW 监视器之间，显示系统当前正在输出的声音电平（音乐/音效/视频声音）。
    /// </summary>
    public sealed class LevelMeter : FrameworkElement
    {
        // 量程与色段阈值（dBFS）
        private const float MinDb = -60f;
        private const float YellowDb = -18f;
        private const float RedDb = -6f;

        // LED 点阵参数
        private const int SegCount = 30;                  // 30 段 × 2 dB = 60 dB 量程
        private const float SegDb = 2.0f;
        private const double SegGap = 1.6;                // 段间距

        // 平滑 / 保持参数（快起快落，峰值读数独立保持）
        private const float AttackFactor = 0.90f;         // 上升平滑系数（每帧趋近目标）
        private const double ReleaseDbPerSec = 34.0;      // 回落速度 dB/s
        private const double PeakHoldSeconds = 0.8;       // 峰值读数保持时间
        private const double PeakFallDbPerSec = 22.0;     // 保持后峰值下落速度 dB/s
        private const double ClipHoldSeconds = 1.3;       // 削波提示保持时间

        // 点亮 LED 刷（自上而下轻微渐变，模拟 LED 立体感）
        private static readonly Brush GreenLit = MakeGradient(0x6C, 0xF2, 0xA6, 0x37, 0xD2, 0x7C);
        private static readonly Brush YellowLit = MakeGradient(0xFF, 0xDD, 0x74, 0xF2, 0xB3, 0x26);
        private static readonly Brush RedLit = MakeGradient(0xFF, 0x6E, 0x76, 0xE8, 0x30, 0x3C);
        // 未点亮 LED（暗底同色）
        private static readonly Brush GreenDim = Frozen(0x3D, 0xDC, 0x84, 44);
        private static readonly Brush YellowDim = Frozen(0xFF, 0xC8, 0x3D, 46);
        private static readonly Brush RedDim = Frozen(0xFF, 0x45, 0x4F, 52);
        // 文字 / 线条用纯色
        private static readonly Brush GreenBrush = Frozen(0x3D, 0xDC, 0x84);
        private static readonly Brush YellowBrush = Frozen(0xFF, 0xC8, 0x3D);
        private static readonly Brush RedBrush = Frozen(0xFF, 0x45, 0x4F);
        private static readonly Pen TickMinorPen = MakePen(Color.FromArgb(80, 255, 255, 255), 0.7);
        private static readonly Pen TickMajorPen = MakePen(Color.FromArgb(150, 255, 255, 255), 0.9);

        // 显示状态（dBFS）
        private float _dispL = MinDb, _dispR = MinDb;        // 点阵显示电平（RMS）
        private float _holdL = MinDb, _holdR = MinDb;        // 峰值保持（用于底部读数）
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
                ? 0.025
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

            // ===== 卡片背景与边框（削波时红框告警）=====
            var cardRect = new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1));
            Brush borderBrush = clipping ? RedBrush : ThemeService.Instance.GetBrush("Border");
            dc.DrawRoundedRectangle(ThemeService.Instance.GetBrush("BgPanel"),
                new Pen(borderBrush, clipping ? 1.5 : 1.0), cardRect, 7, 7);

            double padL = 6.0;
            double labelW = 28.0;                // 右侧 dB 刻度数字栏
            double top = 23.0;                   // 顶部通道标签区
            double bottom = h - 21.0;            // 底部双通道读数区之上
            if (bottom - top < 60) return;

            double gap = 5.0;
            double barsRight = w - padL - labelW - 3.0;
            double barW = (barsRight - padL - gap) / 2.0;
            if (barW < 6) return;
            double xL = padL;
            double xR = padL + barW + gap;

            // ===== 顶部：L / R 通道标签 + 右上角 dBFS / CLIP 标识 =====
            Brush chBrush = ThemeService.Instance.GetBrush("TextPrimary");
            DrawText(dc, "L", xL, barW, 0.0, 13.0, chBrush, FontWeights.Bold, center: true);
            DrawText(dc, "R", xR, barW, 0.0, 13.0, chBrush, FontWeights.Bold, center: true);
            DrawText(dc, clipping ? "CLIP" : "dBFS", w - padL - labelW, labelW, 4.0, 6.8,
                clipping ? RedBrush : ThemeService.Instance.GetBrush("TextMuted"), FontWeights.Bold, center: true);

            // ===== LED 点阵（左 / 右） =====
            DrawLadder(dc, xL, barW, top, bottom, available ? _dispL : MinDb);
            DrawLadder(dc, xR, barW, top, bottom, available ? _dispR : MinDb);

            // ===== 两侧刻度短线（每 3 dB 一档，6 dB 加长加亮）=====
            DrawSideTicks(dc, xL, barsRight, top, bottom);

            // ===== 右侧 dB 刻度数字（颜色跟随声压表分区）=====
            DrawLabels(dc, barsRight + 7.0, w - 3.0, top, bottom);

            // ===== 底部：左右声道各自峰值读数 =====
            if (available)
            {
                DrawPeakReadout(dc, xL, barW, h - 17.5, _holdL, clipping);
                DrawPeakReadout(dc, xR, barW, h - 17.5, _holdR, clipping);
            }
            else
            {
                Brush muted = ThemeService.Instance.GetBrush("TextMuted");
                DrawText(dc, "--", xL, barW, h - 17.5, 10.0, muted, FontWeights.Bold, center: true);
                DrawText(dc, "--", xR, barW, h - 17.5, 10.0, muted, FontWeights.Bold, center: true);
            }
        }

        private void DrawPeakReadout(DrawingContext dc, double x, double w, double y, float holdDb, bool clipping)
        {
            bool silent = holdDb <= MinDb + 0.05f;
            string text = silent ? "-∞" : holdDb.ToString("0.0", CultureInfo.InvariantCulture);
            Brush brush = clipping
                ? RedBrush
                : silent
                    ? ThemeService.Instance.GetBrush("TextMuted")
                    : holdDb >= RedDb ? RedBrush
                    : holdDb >= YellowDb ? YellowBrush
                    : GreenBrush;
            DrawText(dc, text, x, w, y, 10.0, brush, FontWeights.Bold, center: true);
        }

        /// <summary>LED 点阵：30 段 × 2 dB，未点亮段显示暗色同区 LED，点亮段为高亮同色 LED</summary>
        private static void DrawLadder(DrawingContext dc, double x, double w, double top, double bottom, float levelDb)
        {
            double total = bottom - top;
            double pitch = total / SegCount;
            double segH = Math.Max(1.5, pitch - SegGap);
            for (int i = 0; i < SegCount; i++)
            {
                float segLowDb = MinDb + i * SegDb;
                float segCenter = segLowDb + SegDb * 0.5f;
                double y = bottom - Frac(segLowDb + SegDb) * total;
                var rect = new Rect(x, y, w, segH);

                Brush lit, dim;
                if (segCenter > RedDb) { lit = RedLit; dim = RedDim; }
                else if (segCenter > YellowDb) { lit = YellowLit; dim = YellowDim; }
                else { lit = GreenLit; dim = GreenDim; }

                bool on = levelDb > MinDb + 0.1f && levelDb >= segLowDb;
                dc.DrawRoundedRectangle(on ? lit : dim, null, rect, 1.3, 1.3);
            }
        }

        /// <summary>侧面刻度短线：右侧每 3 dB 一档（6 dB 加长加亮），左侧仅 6 dB 对齐（对称收边）</summary>
        private static void DrawSideTicks(DrawingContext dc, double xL, double barsRight, double top, double bottom)
        {
            double total = bottom - top;
            for (int db = -57; db <= -3; db += 3)
            {
                double y = bottom - Frac(db) * total;
                bool major = db % 6 == 0;
                // 右侧：从 R 柱右缘伸向刻度数字
                double x0 = barsRight + 1.0;
                double x1 = barsRight + (major ? 5.5 : 3.5);
                dc.DrawLine(major ? TickMajorPen : TickMinorPen, new Point(x0, y), new Point(x1, y));
                // 左侧：仅 6 dB 对齐短线（3 dB 短线用于收边对称）
                double lx0 = xL - 1.0;
                double lx1 = xL - (major ? 5.0 : 3.5);
                if (lx1 >= 2.0)
                    dc.DrawLine(major ? TickMajorPen : TickMinorPen, new Point(lx0, y), new Point(lx1, y));
            }
        }

        /// <summary>右侧 dB 刻度数字：0 / -6 / -12 … -54，颜色跟随声压表分区（红 0～-6 / 黄 -12～-18 / 绿 -24 以下）</summary>
        private void DrawLabels(DrawingContext dc, double x0, double x1, double top, double bottom)
        {
            double total = bottom - top;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            double fs = 9.0;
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

        private void DrawText(DrawingContext dc, string text, double x, double w, double y, double fontSize, Brush brush, FontWeight weight, bool center)
        {
            if (string.IsNullOrEmpty(text)) return;
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, weight, FontStretches.Normal),
                fontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double tx = center ? x + Math.Max(0, (w - ft.Width) / 2.0) : x;
            dc.DrawText(ft, new Point(tx, y));
        }

        private static Brush MakeGradient(byte topR, byte topG, byte topB, byte botR, byte botG, byte botB)
        {
            var br = new LinearGradientBrush(
                Color.FromRgb(topR, topG, topB),
                Color.FromRgb(botR, botG, botB),
                new Point(0, 0), new Point(0, 1));
            br.Freeze();
            return br;
        }

        private static Pen MakePen(Color c, double thickness)
        {
            var p = new Pen(new SolidColorBrush(c), thickness);
            p.Freeze();
            return p;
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
