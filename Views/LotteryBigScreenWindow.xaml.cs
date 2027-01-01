using System.Windows;
using System.Windows.Input;

namespace StarStage.Views
{
    /// <summary>抽奖大屏：纯黑底只显示滚动名字/中奖人，供投屏或直接拖到副屏显示</summary>
    public partial class LotteryBigScreenWindow : Window
    {
        private bool _fullscreen;

        public LotteryBigScreenWindow()
        {
            InitializeComponent();
        }

        /// <summary>滚动中：显示当前滚到的名字</summary>
        public void UpdateRoll(string name)
        {
            lblRoll.Text = string.IsNullOrWhiteSpace(name) ? "准备开始" : name;
        }

        /// <summary>定出中奖人：大字显示中奖名单</summary>
        public void ShowWinner(string winner)
        {
            lblRoll.Text = winner;
            lblWinner.Text = "🎉 恭喜中奖：" + winner;
        }

        public void Reset()
        {
            lblRoll.Text = "准备开始";
            lblWinner.Text = "";
        }

        private void Grid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) ToggleFullscreen();
            else if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void ToggleFullscreen()
        {
            _fullscreen = !_fullscreen;
            if (_fullscreen)
            {
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Maximized;
                ResizeMode = ResizeMode.NoResize;
            }
            else
            {
                WindowStyle = WindowStyle.SingleBorderWindow;
                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.CanResize;
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_fullscreen) ToggleFullscreen();
                else Close();
                e.Handled = true;
            }
        }
    }
}
