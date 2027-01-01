using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StarStage.Views
{
    /// <summary>抽奖大屏：纯黑底只显示滚动名字/中奖人，供投屏或直接拖到副屏显示</summary>
    public partial class LotteryBigScreenWindow : Window
    {
        private bool _fullscreen;
        private bool _renderPrepared;

        public LotteryBigScreenWindow()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 离屏渲染准备：不 Show 窗口，把内容按 1280x720 排版好，
        /// 之后 RenderFrame() 可直接产出画面帧喂给投屏管线（不弹窗、不被遮挡）。
        /// </summary>
        public void PrepareOffscreenRender()
        {
            if (_renderPrepared) return;
            hintText.Visibility = Visibility.Collapsed; // 操作提示不进投屏画面
            var root = (FrameworkElement)Content;
            root.ApplyTemplate();
            root.Measure(new Size(Width, Height));
            root.Arrange(new Rect(0, 0, Width, Height));
            root.UpdateLayout();
            _renderPrepared = true;
        }

        /// <summary>渲染当前大屏画面为位图帧（须先 PrepareOffscreenRender）</summary>
        public BitmapSource RenderFrame()
        {
            if (!_renderPrepared) return null;
            try
            {
                var root = (UIElement)Content;
                root.UpdateLayout(); // 同步冲刷文本变更引发的布局失效，避免渲染旧帧
                var rtb = new RenderTargetBitmap(
                    (int)Width, (int)Height, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(root);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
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
