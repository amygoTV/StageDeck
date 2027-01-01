using System;
using System.Windows;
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
            SizeChanged += (s, e) => LayoutCaptionBars();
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
            overlayText.Foreground = new SolidColorBrush(ParseColor(d.OverlayColor));
            double tickerH = Math.Max(46, Math.Ceiling(ClampFontSize(d.TickerFontSize) * 1.6));
            tickerHost.Height = tickerH;
            tickerText.FontSize = ClampFontSize(d.TickerFontSize);
            tickerText.Foreground = new SolidColorBrush(ParseColor(d.TickerColor));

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
        }

        private static int ClampFontSize(int v) => Math.Max(12, Math.Min(120, v));

        private static Color ParseColor(string hex)
        {
            try
            {
                return string.IsNullOrWhiteSpace(hex)
                    ? Colors.White : (Color)ColorConverter.ConvertFromString(hex.Trim());
            }
            catch { return Colors.White; }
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
