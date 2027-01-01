using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>独立音控台：活动通道 / 进度 / 单路停止 / 四路音量 / 闪避，可置顶拖到副屏</summary>
    public partial class AudioDeckWindow : Window
    {
        private static WorkspaceData D => WorkspaceStore.Instance.Data;
        private readonly DispatcherTimer _timer;
        private readonly List<ProgressBar> _bars = new List<ProgressBar>();
        private readonly List<TextBlock> _times = new List<TextBlock>();

        public AudioDeckWindow()
        {
            InitializeComponent();
            sldMaster.Value = D.MasterVolume;
            sldMusic.Value = D.MusicVolume;
            sldSfx.Value = D.SfxVolume;
            sldVideo.Value = D.VideoVolume;
            UpdateLabels();
            chkTopmost.IsChecked = false;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _timer.Tick += (s, e) => RefreshChannels();
            _timer.Start();
            Closed += (s, e) => _timer.Stop();
        }

        private void UpdateLabels()
        {
            lblMaster.Text = ((int)sldMaster.Value) + "%";
            lblMusic.Text = ((int)sldMusic.Value) + "%";
            lblSfx.Text = ((int)sldSfx.Value) + "%";
            lblVideo.Text = ((int)sldVideo.Value) + "%";
        }

        private void sldVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (lblMaster == null) return; // XAML 初始化期间
            D.MasterVolume = (int)sldMaster.Value;
            D.MusicVolume = (int)sldMusic.Value;
            D.SfxVolume = (int)sldSfx.Value;
            D.VideoVolume = (int)sldVideo.Value;
            UpdateLabels();
            AudioEngine.Instance.SetVolumes(D.MasterVolume, D.MusicVolume, D.SfxVolume);
            VideoBus.Instance.SetVideoVolume(D.VideoVolume);
            WorkspaceStore.Instance.Save();
        }

        private void chkTopmost_Changed(object sender, RoutedEventArgs e) => Topmost = chkTopmost.IsChecked == true;

        private void tglDuck_Click(object sender, RoutedEventArgs e)
        {
            bool on = tglDuck.IsChecked == true;
            AudioEngine.Instance.SetDuck(on);
            VideoBus.Instance.SetDuck(on, D.DuckLevel);
        }

        private void btnPause_Click(object sender, RoutedEventArgs e) => AudioEngine.Instance.TogglePause();

        private void btnStopAll_Click(object sender, RoutedEventArgs e) => AudioEngine.Instance.StopAll(false);

        private static string Fmt(TimeSpan t) => $"{(int)t.TotalMinutes:D2}:{t.Seconds:D2}";

        private void RefreshChannels()
        {
            tglDuck.IsChecked = AudioEngine.Instance.IsDucking;

            var cues = AudioEngine.Instance.ActiveCues;
            lblNoChannel.Visibility = cues.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // 通道数变化时重建列表（AudioEngine 端播放结束会移除通道）
            bool rebuild = _bars.Count != cues.Count ||
                           (cues.Count > 0 && !ReferenceEquals(_bars[0].Tag, cues[0]));
            if (rebuild)
            {
                channelList.Children.Clear();
                _bars.Clear();
                _times.Clear();
                foreach (var cue in cues)
                {
                    var border = new Border
                    {
                        Background = ThemeService.Instance.GetBrush("BgCard"),
                        BorderBrush = ThemeService.Instance.GetBrush("PlayingColor"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(7, 6, 7, 6),
                        Margin = new Thickness(0, 0, 0, 5)
                    };
                    var grid = new Grid();
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var name = new TextBlock
                    {
                        Text = (cue.Type == CueType.Audio ? "♪ " : "● ") + cue.Title,
                        Foreground = ThemeService.Instance.GetBrush("TextPrimary"),
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var stop = new Button
                    {
                        Content = "停止", Tag = cue, FontSize = 10.5,
                        Padding = new Thickness(8, 2, 8, 2),
                        Style = FindResource("ToolButton") as Style
                    };
                    stop.Click += (s, ev) => AudioEngine.Instance.Stop(cue);
                    Grid.SetColumn(stop, 1);
                    grid.Children.Add(name);
                    grid.Children.Add(stop);

                    var time = new TextBlock
                    {
                        Text = "00:00",
                        Foreground = ThemeService.Instance.GetBrush("TextMuted"),
                        FontSize = 10, Margin = new Thickness(0, 5, 0, 0)
                    };
                    Grid.SetRow(time, 1);
                    grid.Children.Add(time);
                    _times.Add(time);

                    var bar = new ProgressBar
                    {
                        Height = 3, Minimum = 0, Maximum = 1,
                        Foreground = ThemeService.Instance.GetBrush("PlayingColor"),
                        Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                        Margin = new Thickness(0, 5, 0, 0), IsHitTestVisible = false, Tag = cue
                    };
                    Grid.SetColumnSpan(bar, 2);
                    Grid.SetRow(bar, 1);
                    grid.Children.Add(bar);
                    _bars.Add(bar);

                    border.Child = grid;
                    channelList.Children.Add(border);
                }
            }

            // 刷新进度与时间
            for (int i = 0; i < Math.Min(_bars.Count, cues.Count); i++)
            {
                var cue = cues[i];
                _bars[i].Value = cue.Progress;
                // AudioEngine 已把时长写入 DurationSec
                _times[i].Text = cue.DurationSec > 0
                    ? $"{Fmt(TimeSpan.FromSeconds(cue.Progress * cue.DurationSec))} / {Fmt(TimeSpan.FromSeconds(cue.DurationSec))}"
                    : "播放中";
            }
        }
    }
}
