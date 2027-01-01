using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>内置抽奖面板：名单滚动抽取 / 不重复模式 / 中奖记录 / 彩带氛围特效</summary>
    public partial class LotteryPanelWindow : Window
    {
        private static WorkspaceData D => WorkspaceStore.Instance.Data;

        private readonly DispatcherTimer _rollTimer;
        private readonly DispatcherTimer _confettiTimer;
        private readonly Random _rnd = new Random();
        private readonly List<Particle> _particles = new List<Particle>();
        private readonly HashSet<string> _used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _rolling;
        private Views.LotteryBigScreenWindow _bigScreen;
        private bool _casting;

        private sealed class Particle
        {
            public Rectangle Rect;
            public double X, Y, VX, VY, Rot, VRot, Fade;
        }

        private static readonly string[] Palette =
            { "#F5C04E", "#E85D4A", "#4DA6FF", "#6BCB77", "#B57EDC", "#FF8FB1", "#FFFFFF" };

        public LotteryPanelWindow()
        {
            InitializeComponent();
            tbNames.Text = D.LotteryNames ?? "";
            chkNoRepeat.IsChecked = D.LotteryNoRepeat;
            UpdateNameCount();

            _rollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            _rollTimer.Tick += (s, e) =>
            {
                var names = ParseNames();
                if (names.Count == 0) return;
                string n = names[_rnd.Next(names.Count)];
                lblRoll.Text = n;
                _bigScreen?.UpdateRoll(n);
            };

            _confettiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _confettiTimer.Tick += ConfettiTick;
            _confettiTimer.Start();
            Closed += (s, e) => { _confettiTimer.Stop(); SaveNames(); };
        }

        private List<string> ParseNames()
            => (tbNames.Text ?? "").Split('\n')
                .Select(x => x.Trim().TrimEnd('\r'))
                .Where(x => x.Length > 0)
                .Distinct()
                .ToList();

        private void SaveNames()
        {
            D.LotteryNames = tbNames.Text ?? "";
            D.LotteryNoRepeat = chkNoRepeat.IsChecked == true;
            WorkspaceStore.Instance.Save();
        }

        private void UpdateNameCount()
        {
            var names = ParseNames();
            int unused = names.Count(n => !_used.Contains(n));
            lblNameCount.Text = names.Count == 0
                ? "名单为空（每行一个）"
                : $"共 {names.Count} 人 · 未抽 {unused} 人";
        }

        private void tbNames_TextChanged(object sender, TextChangedEventArgs e) => UpdateNameCount();

        private void chkNoRepeat_Changed(object sender, RoutedEventArgs e)
        {
            D.LotteryNoRepeat = chkNoRepeat.IsChecked == true;
            WorkspaceStore.Instance.Save();
        }

        private void btnImportNames_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "文本文件|*.txt;*.csv|所有文件|*.*", Title = "导入抽奖名单" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                tbNames.Text = File.ReadAllText(dlg.FileName);
                SaveNames();
            }
            catch (Exception ex) { MessageBox.Show("读取失败：" + ex.Message); }
        }

        private void btnClipboardNames_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string text = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(text)) { tbNames.Text = text; SaveNames(); }
            }
            catch { }
        }

        private void btnDraw_Click(object sender, RoutedEventArgs e)
        {
            if (_rolling) StopRoll();
            else StartRoll();
        }

        private void StartRoll()
        {
            var names = ParseNames();
            if (names.Count == 0) { lblHint.Text = "请先在左侧填写名单（每行一个）"; return; }
            if (chkNoRepeat.IsChecked == true && names.All(n => _used.Contains(n)))
            {
                lblHint.Text = "全部已抽完：点「重置已抽」重新开始";
                return;
            }
            _rolling = true;
            btnDraw.Content = "停！定出中奖人 [Space]";
            lblHint.Text = "";
            lblWinner.Text = "";
            _rollTimer.Start();
        }

        private void StopRoll()
        {
            _rolling = false;
            _rollTimer.Stop();
            var names = ParseNames();
            if (names.Count == 0) return;

            List<string> pool = names;
            if (chkNoRepeat.IsChecked == true)
            {
                var remain = names.Where(n => !_used.Contains(n)).ToList();
                if (remain.Count == 0)
                {
                    lblHint.Text = "全部已抽完：点「重置已抽」重新开始";
                    btnDraw.Content = "开始滚动 [Space]";
                    return;
                }
                pool = remain;
            }
            string winner = pool[_rnd.Next(pool.Count)];
            lblRoll.Text = winner;
            lblWinner.Text = "🎉 中奖：" + winner;
            _bigScreen?.ShowWinner(winner);
            _used.Add(winner);
            lstWinners.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {winner}" +
                (chkNoRepeat.IsChecked == true ? $"（剩 {pool.Count - 1} 人）" : ""));
            btnDraw.Content = "再来一轮 [Space]";
            UpdateNameCount();
            SaveNames();
            Burst(160);
        }

        private void btnResetUsed_Click(object sender, RoutedEventArgs e)
        {
            _used.Clear();
            UpdateNameCount();
            lblHint.Text = "已重置：全部名单重新参与抽取";
            _bigScreen?.Reset();
        }

        private void btnClearHistory_Click(object sender, RoutedEventArgs e) => lstWinners.Items.Clear();

        private void btnConfetti_Click(object sender, RoutedEventArgs e) => Burst(200);

        private void btnClose_Click(object sender, RoutedEventArgs e) => Close();

        // ===== 投屏到大屏（免窗口：离屏渲染大屏画面直接进投屏管线） =====
        private void btnCast_Click(object sender, RoutedEventArgs e)
        {
            if (!_casting)
            {
                if (_bigScreen == null)
                    _bigScreen = new Views.LotteryBigScreenWindow();
                _bigScreen.Reset();
                _bigScreen.PrepareOffscreenRender();   // 不 Show，不弹窗口
                VideoBus.Instance.StartFrameCapture(() => _bigScreen.RenderFrame());
                _casting = true;
                btnCast.Content = "投屏中 · 点击停止";
                btnCast.Style = (Style)FindResource("AccentButton");
            }
            else
            {
                VideoBus.Instance.StopCapture();
                _casting = false;
                btnCast.Content = "投屏到大屏";
                btnCast.Style = (Style)FindResource("ToolButton");
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_casting) VideoBus.Instance.StopCapture();
            if (_bigScreen != null && _bigScreen.IsLoaded) _bigScreen.Close();
            base.OnClosing(e);
        }

        // ===== 彩带粒子 =====
        private void Burst(int count)
        {
            double w = confettiCanvas.ActualWidth;
            if (w < 50) w = 480;
            for (int i = 0; i < count; i++)
            {
                double size = 6 + _rnd.NextDouble() * 9;
                var rect = new Rectangle
                {
                    Width = size,
                    Height = size * (0.35 + _rnd.NextDouble() * 0.6),
                    Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Palette[_rnd.Next(Palette.Length)]))
                };
                var group = new TransformGroup();
                var trans = new TranslateTransform();
                var rot = new RotateTransform();
                group.Children.Add(trans);
                group.Children.Add(rot);
                rect.RenderTransform = group;
                confettiCanvas.Children.Add(rect);
                _particles.Add(new Particle
                {
                    Rect = rect,
                    X = _rnd.NextDouble() * w,
                    Y = -20 - _rnd.NextDouble() * 120,
                    VX = (_rnd.NextDouble() - 0.5) * 6,
                    VY = 1 + _rnd.NextDouble() * 3.5,
                    Rot = _rnd.NextDouble() * 360,
                    VRot = (_rnd.NextDouble() - 0.5) * 14,
                    Fade = 0.006 + _rnd.NextDouble() * 0.012
                });
            }
        }

        private void ConfettiTick(object sender, EventArgs e)
        {
            if (_particles.Count == 0) return;
            double h = confettiCanvas.ActualHeight + 40;
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.VY += 0.12; // 重力
                p.X += p.VX;
                p.Y += p.VY;
                p.Rot += p.VRot;
                if (p.Rect.RenderTransform is TransformGroup g &&
                    g.Children[0] is TranslateTransform t && g.Children[1] is RotateTransform r)
                {
                    t.X = p.X;
                    t.Y = p.Y;
                    r.Angle = p.Rot;
                }
                if (p.Y > h)
                {
                    confettiCanvas.Children.Remove(p.Rect);
                    _particles.RemoveAt(i);
                }
            }
        }

        // 空格键 = 开始/停止滚动
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && !(Keyboard.FocusedElement is TextBox))
            {
                btnDraw_Click(sender, e);
                e.Handled = true;
            }
        }
    }
}
