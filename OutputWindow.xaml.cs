using System;
using System.Windows;
using System.Windows.Input;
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
            overlayBar.Visibility = d.ShowOverlay && !string.IsNullOrWhiteSpace(d.OverlayText)
                ? Visibility.Visible : Visibility.Collapsed;
            overlayText.Text = d.OverlayText ?? "";
            timersVisible = d.ShowTimer;
            timerBox.Visibility = d.ShowTimer ? Visibility.Visible : Visibility.Collapsed;
            _countDown = true;
            _remaining = Math.Max(1, d.TimerSeconds);
            UpdateClock();
        }

        public void UpdateOverlay(CueItem cue)
        {
            ProgramCue = cue;
            programName.Text = cue == null ? "待机" : string.IsNullOrWhiteSpace(cue.Title) ? cue.Type.ToString() : cue.Title;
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
