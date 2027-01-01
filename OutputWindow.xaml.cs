using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using StarStage.Models;
using StarStage.Services;

namespace StarStage
{
    public partial class OutputWindow : Window
    {
        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private int _remaining;
        private bool _countDown = true;
        private int _overlayPos = 100;
        private int _tickerPos = 100;
        private bool _isMasterCue;

        public OutputWindow()
        {
            InitializeComponent();
            _clock.Tick += (s, e) =>
            {
                if (!timersVisible) return;
                if (_countDown) _remaining = Math.Max(0, _remaining - 1);
                else _remaining++;
                UpdateClock();
            };
            ThemeService.Instance.ThemeChanged += (s, e) => UpdateOverlay(ProgramCue);
            SizeChanged += (s, e) => { LayoutCaptionBars(); RefreshKvInfos(); };
        }

        public Views.VideoSurface Surface => outputSurface;
        public CueItem ProgramCue { get; private set; }
        private bool timersVisible;

        public void ShowOnScreen(int screenIndex)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            var target = screenIndex >= 0 && screenIndex < screens.Length
                ? screens[screenIndex] : screens[0];
            var b = target.Bounds;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = b.Left; Top = b.Top; Width = b.Width; Height = b.Height;
            Show();
            _clock.Start();
            VideoBus.Instance.BindOutput(this, outputSurface);
        }

        public void ApplySettings(WorkspaceData d)
        {
            // 字幕样式（v2.1.0）：字号 / 颜色 / 垂直位置均可调
            _overlayPos = Math.Max(0, Math.Min(100, d.OverlayPosition));
            _tickerPos = Math.Max(0, Math.Min(100, d.TickerPosition));
            overlayText.FontSize = ClampFontSize(d.OverlayFontSize);
            overlayText.Foreground = new SolidColorBrush(ParseColor(d.OverlayColor, Colors.White));
            overlayBar.Background = new SolidColorBrush(WithAlpha(ParseColor(d.OverlayBgColor, Colors.Black), d.OverlayBgOpacity));
            double tickerH = Math.Max(46, Math.Ceiling(ClampFontSize(d.TickerFontSize) * 1.6));
            tickerHost.Height = tickerH;
            tickerText.FontSize = ClampFontSize(d.TickerFontSize);
            tickerText.Foreground = new SolidColorBrush(ParseColor(d.TickerColor, Colors.White));
            tickerHost.Background = new SolidColorBrush(WithAlpha(ParseColor(d.TickerBgColor, Colors.Black), d.TickerBgOpacity));

            overlayBar.Visibility = d.ShowOverlay && !string.IsNullOrWhiteSpace(d.OverlayText)
                ? Visibility.Visible : Visibility.Collapsed;
            overlayText.Text = d.OverlayText ?? "";
            timersVisible = d.ShowTimer;
            timerBox.Visibility = d.ShowTimer ? Visibility.Visible : Visibility.Collapsed;
            _countDown = true;
            _remaining = Math.Max(1, d.TimerSeconds);
            UpdateClock();

            bool tickerOn = d.ShowTicker && !string.IsNullOrWhiteSpace(d.TickerText);
            tickerHost.Visibility = tickerOn ? Visibility.Visible : Visibility.Collapsed;
            if (tickerOn) StartTicker(d.TickerText, Math.Max(5, Math.Min(600, d.TickerSpeedSec)));
            else StopTicker();

            LayoutCaptionBars();
            RefreshKvInfos();
        }

        private static int ClampFontSize(int v) => Math.Max(12, Math.Min(120, v));

        private static Color ParseColor(string hex, Color fallback = default)
        {
            try
            {
                return string.IsNullOrWhiteSpace(hex)
                    ? fallback : (Color)ColorConverter.ConvertFromString(hex.Trim());
            }
            catch { return fallback; }
        }

        private static Color WithAlpha(Color rgb, int opacity)
        {
            byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(opacity / 100.0 * 255)));
            return Color.FromArgb(a, rgb.R, rgb.G, rgb.B);
        }

        /// <summary>按百分比垂直定位两条字幕（0%=顶部，100%=底部）；位置接近时自动避让避免重叠</summary>
        private void LayoutCaptionBars()
        {
            double h = ActualHeight > 0 ? ActualHeight : SystemParameters.PrimaryScreenHeight;
            bool tkOn = tickerHost.Visibility == Visibility.Visible;
            bool ovOn = overlayBar.Visibility == Visibility.Visible;

            double tkH = tickerHost.Height > 0 ? tickerHost.Height : 46;
            double ty = Math.Max(0, Math.Min(h - tkH, (h - tkH) * _tickerPos / 100.0));
            tickerHost.Margin = new Thickness(0, ty, 0, 0);

            overlayBar.UpdateLayout();
            double ovH = overlayBar.ActualHeight > 0 ? overlayBar.ActualHeight : 60;
            double oy = Math.Max(0, Math.Min(h - ovH, (h - ovH) * _overlayPos / 100.0));
            if (tkOn && ovOn && Math.Abs(_overlayPos - _tickerPos) <= 8)
                oy = Math.Max(0, oy - tkH);
            overlayBar.Margin = new Thickness(0, oy, 0, 0);
        }

        private void StartTicker(string text, int seconds)
        {
            StopTicker();
            tickerText.Text = text;
            try
            {
                tickerHost.UpdateLayout();
                tickerText.UpdateLayout();
                tickerText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double textW = tickerText.DesiredSize.Width;
                double screenW = ActualWidth > 0 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
                var anim = new System.Windows.Media.Animation.DoubleAnimation(screenW, -textW, TimeSpan.FromSeconds(seconds))
                {
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
                };
                tickerTf.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
            }
            catch { }
        }

        private void StopTicker()
        {
            try { tickerTf.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null); } catch { }
        }

        public void UpdateOverlay(CueItem cue)
        {
            ProgramCue = cue;
            var d = WorkspaceStore.Instance.Data;
            _isMasterCue = d != null && IsMasterCue(cue, d);
            RefreshKvInfos();
        }

        private static bool IsMasterCue(CueItem cue, WorkspaceData d)
        {
            if (cue == null || string.IsNullOrWhiteSpace(d.MasterVideoPath) || string.IsNullOrWhiteSpace(cue.FilePath))
                return false;
            try
            {
                return string.Equals(Path.GetFullPath(cue.FilePath), Path.GetFullPath(d.MasterVideoPath),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>在主 KV 画面上叠加自定义单位信息；每条按 X%/Y% 独立定位、字号与颜色独立设置</summary>
        private void RefreshKvInfos()
        {
            kvInfoHost.Children.Clear();
            var d = WorkspaceStore.Instance.Data;
            if (d == null || (d.KvInfoOnlyOnMaster && !_isMasterCue)) return;
            if (d.KvInfos == null || d.KvInfos.Count == 0) return;

            double w = ActualWidth > 0 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
            double h = ActualHeight > 0 ? ActualHeight : SystemParameters.PrimaryScreenHeight;
            foreach (var it in d.KvInfos)
            {
                if (it == null || !it.Enabled || string.IsNullOrWhiteSpace(it.Text)) continue;
                var shadow = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 3, ShadowDepth = 1, Direction = 270, Opacity = 0.85,
                    Color = Colors.Black
                };
                shadow.Freeze();
                var tb = new TextBlock
                {
                    Text = it.Text,
                    FontSize = ClampFontSize(it.FontSize),
                    FontWeight = it.Bold ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(ParseColor(it.Color)),
                    TextAlignment = TextAlignment.Center,
                    Effect = shadow
                };
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double tw = tb.DesiredSize.Width, th = tb.DesiredSize.Height;
                double cx = w * Math.Max(0, Math.Min(100, it.X)) / 100.0;
                double cy = h * Math.Max(0, Math.Min(100, it.Y)) / 100.0;
                Canvas.SetLeft(tb, Math.Max(0, Math.Min(Math.Max(0, w - tw), cx - tw / 2)));
                Canvas.SetTop(tb, Math.Max(0, Math.Min(Math.Max(0, h - th), cy - th / 2)));
                kvInfoHost.Children.Add(tb);
            }
        }

        private void UpdateClock()
        {
            int m = _remaining / 60, s = _remaining % 60;
            timerText.Text = $"{m:00}:{s:00}";
        }

        protected override void OnClosed(EventArgs e)
        {
            _clock.Stop();
            VideoBus.Instance.UnbindOutput();
            base.OnClosed(e);
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                Application.Current.MainWindow?.Activate();
                e.Handled = true;
            }
        }
    }
}
