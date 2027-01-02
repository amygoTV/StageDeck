using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StarStage.Models;
using StarStage.Services;
using StarStage.Views;
using Microsoft.Win32;

namespace StarStage
{
    public partial class MainWindow : Window
    {
        private static WorkspaceData D => WorkspaceStore.Instance.Data;

        private OutputWindow _outputWindow;
        private Views.LotteryPanelWindow _lotteryPanel;
        private Views.KvInfoWindow _kvInfoWindow;
        private Views.LayoutPreviewWindow _layoutPreviewWindow;
        private CueItem _clipboardCue;
        private int _selectedSlot = -1;
        private bool _loading;
        private bool _shiftDown;
        private bool _stopArmed;
        private bool _scrubbing;
        private DispatcherTimer _mediaBarTimer;
        private DispatcherTimer _levelTimer;
        private string _meterTip;
        private readonly DispatcherTimer _saveDebounce;

        private SceneProfile CurrentScene => D.Scenes.FirstOrDefault(s => s.Id == D.ActiveSceneId) ?? D.Scenes.FirstOrDefault();
        private BoardPage CurrentPage => D.Pages.FirstOrDefault(p => p.Id == D.ActivePageId) ?? D.Pages.FirstOrDefault();

        public MainWindow()
        {
            _loading = true; // XAML 初始化期间屏蔽控件事件，防止默认值为 0 的 Slider 覆盖已保存设置
            _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _saveDebounce.Tick += (s, e) => { _saveDebounce.Stop(); WorkspaceStore.Instance.Save(); };
            InitializeComponent();
            Title = $"星幕控屏 · StageDeck v{System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)}";
            Loaded += Window_Loaded;
            Closing += Window_Closing;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _loading = true;
            try
            {
                VideoBus.Instance.Bind(monitorSurface, previewSurface);
                AudioEngine.Instance.ApplySettings(D);
                VideoBus.Instance.ApplySettings(D);
                VideoBus.Instance.SetAudioFollowVideo(D.AudioFollowVideo);

                if (string.IsNullOrWhiteSpace(D.LotteryExePath)) D.LotteryExePath = ExternalLinkService.Instance.DetectLotteryExe();
                if (string.IsNullOrWhiteSpace(D.LotteryMusicDir)) D.LotteryMusicDir = ExternalLinkService.Instance.DetectLotteryMusicDir();

                FillScenes();
                FillThemes();
                FillOutputScreens();
                FillControls();
                FillPageTabs();
                AutoLoadMaterials();
                RenderCueGrid();
                RefreshChannelList();
                UpdateLotteryStatus();

                AudioEngine.Instance.CuePlayStateChanged += (cue, playing) => RenderCueGrid();
                AudioEngine.Instance.ChannelsChanged += () => RefreshChannelList();
                AudioEngine.Instance.AutoNextRequested += OnAutoNext;
                AudioEngine.Instance.StatusMessage += UpdateStatus;
                AudioEngine.Instance.CueFinishedNaturally += OnLinkageAudioEnded;
                AudioEngine.Instance.CueStoppedManually += OnLinkageAudioEnded;
                VideoBus.Instance.PreviewChanged += cue => lblPreview.Text = cue?.Title ?? "未选源";
                VideoBus.Instance.ProgramChanged += cue => lblProgram.Text = cue == null ? "待机（黑场）" : cue.Title;
                VideoBus.Instance.StatusMessage += UpdateStatus;
                StageModeService.Instance.StatusMessage += UpdateStatus;
                StageModeService.Instance.StateChanged += () => Dispatcher.BeginInvoke(RefreshModeButtons);
                ExternalLinkService.Instance.StatusMessage += UpdateStatus;
                ExternalLinkService.Instance.PptPageChanged += (cur, total, path) => Dispatcher.BeginInvoke(() =>
                {
                    lblPptPage.Text = $"放映中：第 {cur}{(total > 0 ? "/" + total : "")} 页 · {System.IO.Path.GetFileName(path)}（自动记忆页码）";
                });
                RemoteControlService.Instance.StatusMessage += UpdateStatus;
                RemoteControlService.Instance.Main = this;
                if (D.RemoteEnabled) RemoteControlService.Instance.Start(D.RemotePort);
                if (D.AutoUpdateCheck) _ = UpdateService.Instance.CheckAsync(true);
                EnsureBuiltInStandby();
                EnsureBuiltInSfxPage();
                RefreshModeButtons();
                ThemeService.Instance.ThemeChanged += (s, ev) =>
                {
                    RenderCueGrid();
                    FillPageTabs();
                    VideoBus.Instance.RefreshAudio();
                    // 正在显示内置待机图时，跟随主题切换配色
                    if (VideoBus.Instance.ProgramCue?.Title == "待机图")
                        Dispatcher.BeginInvoke(() => VideoBus.Instance.GoStandby());
                };

                // 监视器控制条（借鉴倍好用）：定时刷新节目视频进度/时长/播放状态
                _mediaBarTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _mediaBarTimer.Tick += (s, ev) => UpdateMediaBar();
                _mediaBarTimer.Start();

                // 声音电平指示（v2.4.0）：PROGRAM / PREVIEW 之间的双声道电平表，约 30 帧/秒刷新
                AudioLevelService.Instance.Start();
                UpdateAudioMeter();
                _levelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                _levelTimer.Tick += (s, ev) => UpdateAudioMeter();
                _levelTimer.Start();
            }
            finally { _loading = false; }

            if (VideoBus.Instance.ProgramCue == null)
            {
                // 启动默认播放宣传待机图（未设置待机图时回退黑场）
                if (VideoBus.Instance.GoStandby() == null) VideoBus.Instance.Blackout();
            }
            UpdateStatus($"就绪 · 当前场景「{CurrentScene?.Name}」· 共 {D.Pages.Count} 个页面");
            Focus();
            Keyboard.Focus(this);
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _levelTimer?.Stop();
            AudioLevelService.Instance.Stop();
            StageModeService.Instance.SetMode(StageMode.Normal);
            RemoteControlService.Instance.Stop();
            AudioEngine.Instance.StopAll(false);
            VideoBus.Instance.StopCapture();
            _outputWindow?.Close();
            WorkspaceStore.Instance.Save();
        }

        #region 手机遥控入口（RemoteControlService 经 Dispatcher 调用）
        public string RemoteSceneName => CurrentScene?.Name ?? "";
        public string RemotePageName => CurrentPage?.Name ?? "";
        public BoardPage RemotePage => CurrentPage;
        public string RemoteProgramTitle
        {
            get
            {
                var c = VideoBus.Instance.ProgramCue;
                return c == null ? "待机（黑场）" : c.Title;
            }
        }

        /// <summary>遥控触发槽位：视频/图片/纯色直接上屏（点哪个上哪个），音频/音效播放再点停止</summary>
        public void RemoteTrigger(int slot)
        {
            var cue = CurrentPage?.Get(slot);
            if (cue == null) { UpdateStatus($"遥控触发：槽位 {slot} 为空"); return; }
            _selectedSlot = slot;
            bool direct = cue.Type == CueType.Video || cue.Type == CueType.Image || cue.Type == CueType.Color;
            TriggerCue(cue, direct);
        }

        public void RemoteCmd(string cmd)
        {
            switch (cmd)
            {
                case "blackout": VideoBus.Instance.Blackout(); break;
                case "master": VideoBus.Instance.GoMaster(false); break;
                case "standby": VideoBus.Instance.GoStandby(); break;
                case "warmup": StageModeService.Instance.ToggleWarmup(); break;
                case "showmode": StageModeService.Instance.ToggleShow(); break;
                case "lottery": btnLottery_Click(null, null); break;
                case "pause": AudioEngine.Instance.TogglePause(); break;
                case "stopall":
                    AudioEngine.Instance.StopAll(false);
                    UpdateStatus("遥控：已停止全部音频");
                    break;
                case "nextpage": SwitchPage(1); break;
                case "prevpage": SwitchPage(-1); break;
                case "ppt_next": UpdateStatus(ExternalLinkService.Instance.PptControl("next")); break;
                case "ppt_prev": UpdateStatus(ExternalLinkService.Instance.PptControl("prev")); break;
            }
        }
        #endregion

        #region 初始化与设置回填
        private void FillScenes()
        {
            cbScene.ItemsSource = D.Scenes.Select(s => s.Name).ToList();
            cbScene.SelectedIndex = Math.Max(0, D.Scenes.FindIndex(s => s.Id == D.ActiveSceneId));
        }

        private void FillThemes()
        {
            cbTheme.ItemsSource = ThemeService.Instance.Themes.Select(t => t.Name).ToList();
            cbTheme.SelectedIndex = Math.Max(0, ThemeService.Instance.Themes.ToList().FindIndex(t => t.Key == D.ThemeKey));
        }

        private void FillOutputScreens()
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            cbOutputScreen.ItemsSource = screens.Select((s, i) =>
                $"屏幕 {i + 1}：{s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? "（主屏）" : "")}").ToList();
            cbOutputScreen.SelectedIndex = D.OutputScreenIndex >= 0 && D.OutputScreenIndex < screens.Length ? D.OutputScreenIndex : 0;
        }

        private void FillControls()
        {
            cbTransition.SelectedIndex = (int)D.Transition;
            tbTransitionMs.Text = D.TransitionMs.ToString();
            chkAudioFollowVideo.IsChecked = D.AudioFollowVideo;
            tglMultiPlay.IsChecked = D.MultiPlayMode;
            tglAutoNext.IsChecked = D.AutoPlayNext;
            tglManualNext.IsChecked = D.ManualNext;
            tglFadeStop.IsChecked = D.FadeOnStop;
            tglDuck.IsChecked = false;

            sldMaster.Value = D.MasterVolume;
            sldMusic.Value = D.MusicVolume;
            sldSfx.Value = D.SfxVolume;
            sldVideo.Value = D.VideoVolume;
            sldDuckLevel.Value = D.DuckLevel;
            sldDuckFade.Value = D.DuckFadeMs;
            lblMaster.Text = D.MasterVolume + "%";
            lblMusic.Text = D.MusicVolume + "%";
            lblSfx.Text = D.SfxVolume + "%";
            lblVideo.Text = D.VideoVolume + "%";
            lblDuckLevel.Text = D.DuckLevel + "%";
            lblDuckFade.Text = D.DuckFadeMs + "ms";

            chkOverlay.IsChecked = D.ShowOverlay;
            tbOverlay.Text = D.OverlayText ?? "";
            tbOverlaySize.Text = D.OverlayFontSize.ToString();
            btnOverlayColor.Background = new SolidColorBrush(ParseHexColor(D.OverlayColor));
            btnOverlayBgColor.Background = new SolidColorBrush(ParseHexColor(D.OverlayBgColor));
            sldOverlayBgOpacity.Value = Math.Max(0, Math.Min(100, D.OverlayBgOpacity));
            lblOverlayBgOpacity.Text = ((int)sldOverlayBgOpacity.Value) + "%";
            sldOverlayPos.Value = Math.Max(0, Math.Min(100, D.OverlayPosition));
            lblOverlayPos.Text = ((int)sldOverlayPos.Value) + "%";
            chkTicker.IsChecked = D.ShowTicker;
            tbTicker.Text = D.TickerText ?? "";
            tbTickerSize.Text = D.TickerFontSize.ToString();
            btnTickerColor.Background = new SolidColorBrush(ParseHexColor(D.TickerColor));
            btnTickerBgColor.Background = new SolidColorBrush(ParseHexColor(D.TickerBgColor));
            sldTickerBgOpacity.Value = Math.Max(0, Math.Min(100, D.TickerBgOpacity));
            lblTickerBgOpacity.Text = ((int)sldTickerBgOpacity.Value) + "%";
            sldTickerPos.Value = Math.Max(0, Math.Min(100, D.TickerPosition));
            lblTickerPos.Text = ((int)sldTickerPos.Value) + "%";
            tbTickerSec.Text = D.TickerSpeedSec.ToString();
            chkTimer.IsChecked = D.ShowTimer;
            tbTimerSec.Text = D.TimerSeconds.ToString();
            tbCaptureTitle.Text = D.CaptureTitleKeyword ?? "PowerPoint";
            tbLotteryStartKey.Text = D.LotteryStartKey ?? "F10";
            tbLotteryStopKey.Text = D.LotteryStopKey ?? "F11";
        }

        private void MarkDirty()
        {
            if (_loading) return;
            _layoutPreviewWindow?.Refresh();
            _saveDebounce.Stop();
            _saveDebounce.Start();
        }

        private void SyncSettings()
        {
            if (_loading) return;
            AudioEngine.Instance.ApplySettings(D);
            VideoBus.Instance.ApplySettings(D);
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }
        #endregion

        #region 场景与主题
        private void cbScene_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || cbScene.SelectedIndex < 0 || cbScene.SelectedIndex >= D.Scenes.Count) return;
            var scene = D.Scenes[cbScene.SelectedIndex];
            D.ActiveSceneId = scene.Id;
            D.AudioFollowVideo = scene.AudioFollowVideo;
            chkAudioFollowVideo.IsChecked = scene.AudioFollowVideo;
            VideoBus.Instance.SetAudioFollowVideo(scene.AudioFollowVideo);

            if (scene.PageIds.Count > 0)
            {
                var first = D.Pages.FirstOrDefault(p => p.Id == scene.PageIds[0]);
                if (first != null) D.ActivePageId = first.Id;
            }
            SetTheme(scene.ThemeKey);
            FillPageTabs();
            RenderCueGrid();
            UpdateStatus($"已切换使用场景「{scene.Name}」：{scene.Description}");
            MarkDirty();
        }

        private void cbTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || cbTheme.SelectedIndex < 0) return;
            var t = ThemeService.Instance.Themes[cbTheme.SelectedIndex];
            SetTheme(t.Key);
            UpdateStatus($"主题已切换为「{t.Name}」· {t.Scenario}");
            MarkDirty();
        }

        private void SetTheme(string key)
        {
            D.ThemeKey = key;
            ThemeService.Instance.Apply(key, D.CustomAccent);
            int idx = ThemeService.Instance.Themes.ToList().FindIndex(t => t.Key == key);
            if (idx >= 0) cbTheme.SelectedIndex = idx;
        }

        private void btnCustomColor_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.ColorDialog();
            try
            {
                var cur = ThemeService.Instance.GetColor("Accent");
                dlg.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    D.CustomAccent = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                    ThemeService.Instance.Apply(D.ThemeKey, D.CustomAccent);
                    UpdateStatus("已应用自定义强调色 " + D.CustomAccent);
                    MarkDirty();
                }
            }
            catch { }
        }
        #endregion

        #region 页面管理
        private void FillPageTabs()
        {
            pageTabs.Children.Clear();
            var scene = CurrentScene;
            var ids = scene?.PageIds ?? new List<string>();
            foreach (var id in ids)
            {
                var page = D.Pages.FirstOrDefault(p => p.Id == id);
                if (page == null) continue;
                bool active = page.Id == D.ActivePageId;
                var btn = new Button
                {
                    Content = page.Name,
                    Tag = page.Id,
                    Margin = new Thickness(0, 0, 5, 0),
                    Padding = new Thickness(11, 5, 11, 5),
                    FontSize = 11.5,
                    FontWeight = active ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = active ? ThemeService.Instance.GetBrush("OnAccent") : ThemeService.Instance.GetBrush("TextSecondary"),
                    Background = active ? ThemeService.Instance.GetBrush("Accent") : ThemeService.Instance.GetBrush("BgCard"),
                    BorderBrush = ThemeService.Instance.GetBrush("Border"),
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                btn.ToolTip = "双击重命名 · 右键复制 / 删除";
                btn.Click += (s, ev) =>
                {
                    D.ActivePageId = page.Id;
                    FillPageTabs();
                    RenderCueGrid();
                    MarkDirty();
                };
                btn.MouseDoubleClick += (s, ev) =>
                {
                    ev.Handled = true; // 双击页签直接改名
                    RenamePage(page);
                };
                var cm = new ContextMenu
                {
                    Background = ThemeService.Instance.GetBrush("BgPanel"),
                    Foreground = ThemeService.Instance.GetBrush("TextPrimary")
                };
                var miRename = new MenuItem { Header = "重命名页面…" };
                miRename.Click += (s, ev) => RenamePage(page);
                var miDup = new MenuItem { Header = "复制此页" };
                miDup.Click += (s, ev) => DuplicatePage(page);
                var miDel = new MenuItem { Header = "删除此页" };
                miDel.Click += (s, ev) => DeletePage(page);
                cm.Items.Add(miRename);
                cm.Items.Add(miDup);
                cm.Items.Add(new Separator());
                cm.Items.Add(miDel);
                btn.ContextMenu = cm;
                pageTabs.Children.Add(btn);
            }
        }

        private void AddPage(bool duplicate)
        {
            var scene = CurrentScene;
            if (scene == null) return;
            BoardPage np;
            if (duplicate && CurrentPage != null) np = CurrentPage.Clone();
            else np = new BoardPage { Name = NextPageName(scene), Slots = BoardPage.NewSlots() };
            D.Pages.Add(np);
            scene.PageIds.Add(np.Id);
            D.ActivePageId = np.Id;
            FillPageTabs();
            RenderCueGrid();
            MarkDirty();
            UpdateStatus((duplicate ? "已复制页面：" : "已新增页面：") + np.Name
                + (duplicate ? "" : "（点「重命名页」或双击页签可改名）"));
        }

        /// <summary>新页默认名：从「新页面 N」起找第一个未被占用的名字</summary>
        private string NextPageName(SceneProfile scene)
        {
            int n = scene.PageIds.Count + 1;
            while (true)
            {
                string name = "新页面 " + n;
                if (!D.Pages.Any(p => p.Name == name)) return name;
                n++;
            }
        }

        private void btnAddPage_Click(object sender, RoutedEventArgs e) => AddPage(false);
        private void btnDupPage_Click(object sender, RoutedEventArgs e) => AddPage(true);
        private void btnRenamePage_Click(object sender, RoutedEventArgs e) => RenamePage(CurrentPage);

        /// <summary>重命名页面（按钮 / 双击页签 / 页签右键菜单共用）：去首尾空格、空名不生效、上限 30 字</summary>
        private void RenamePage(BoardPage page)
        {
            if (page == null) return;
            string input = PromptTextInput("重命名页面", page.Name);
            if (input == null) return; // 取消
            string name = input.Trim();
            if (name.Length == 0)
            {
                UpdateStatus("页面名称不能为空，已保留原名");
                return;
            }
            if (name.Length > 30) name = name.Substring(0, 30);
            if (name == page.Name) return;
            page.Name = name;
            StageModeService.Instance.NotifyPageRenamed(page.Id, name);
            FillPageTabs();
            MarkDirty();
            UpdateStatus("已重命名页面：" + name);
        }

        private void DuplicatePage(BoardPage source)
        {
            var scene = CurrentScene;
            if (scene == null || source == null) return;
            var np = source.Clone();
            D.Pages.Add(np);
            int idx = scene.PageIds.IndexOf(source.Id);
            scene.PageIds.Insert(idx >= 0 ? idx + 1 : scene.PageIds.Count, np.Id);
            D.ActivePageId = np.Id;
            FillPageTabs();
            RenderCueGrid();
            MarkDirty();
            UpdateStatus("已复制页面：" + np.Name);
        }

        private void btnDelPage_Click(object sender, RoutedEventArgs e) => DeletePage(CurrentPage);

        private void DeletePage(BoardPage page)
        {
            var scene = CurrentScene;
            if (scene == null || page == null) return;
            if (scene.PageIds.Count <= 1)
            {
                UpdateStatus("每个使用场景至少保留一个页面");
                return;
            }
            if (System.Windows.MessageBox.Show($"确定删除页面「{page.Name}」及其全部按钮？", "删除页面",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            bool wasActive = page.Id == D.ActivePageId;
            scene.PageIds.Remove(page.Id);
            D.Pages.Remove(page);
            if (wasActive)
                D.ActivePageId = scene.PageIds.Count > 0 ? scene.PageIds[0] : (D.Pages.FirstOrDefault()?.Id ?? "");
            FillPageTabs();
            RenderCueGrid();
            MarkDirty();
            UpdateStatus("已删除页面：" + page.Name);
        }

        private void tbPageNote_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            var p = CurrentPage;
            if (p != null) { p.Note = tbPageNote.Text; MarkDirty(); }
        }
        #endregion

        #region Cue 按钮垫
        private void RenderCueGrid()
        {
            cueGrid.Children.Clear();
            var page = CurrentPage;
            tbPageNote.Text = page?.Note ?? "";
            if (page == null) return;

            for (int i = 0; i < 24; i++)
            {
                // 必须复制循环变量：C# for 变量被所有 lambda 共享，直接捕获 i 会恒为 24（拖放/右键全部失效）
                int slot = i;
                var cue = page.Get(slot);
                var btn = new Button
                {
                    Tag = slot,
                    DataContext = cue,
                    Margin = new Thickness(3),
                    Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    AllowDrop = true,
                    ToolTip = cue == null ? "留空按钮 · 拖入音视频文件或右键编辑" : BuildTooltip(cue, slot)
                };
                BuildCueVisual(btn, cue, slot);
                btn.Click += CueButton_Click;
                btn.MouseDoubleClick += CueButton_DoubleClick;
                btn.MouseRightButtonUp += (s, ev) => { _selectedSlot = slot; ShowCueMenu(slot); ev.Handled = true; };
                btn.DragEnter += CueButton_DragEnter;
                btn.DragOver += CueButton_DragOver;
                btn.DragLeave += CueButton_DragLeave;
                btn.Drop += (s, ev) => CueButton_Drop(slot, ev);
                cueGrid.Children.Add(btn);
            }
        }

        private string BuildTooltip(CueItem cue, int slot)
        {
            var hk = HotkeyHelper.HotkeyLabel(CurrentPage, slot, D.BroadcastHotkeys, cue);
            return $"{cue.Title}\n类型：{CueTypes.Label(cue.Type)} · 动作：{CueTypes.ActionLabel(cue.Action)}\n" +
                   $"热键：{(string.IsNullOrEmpty(hk) ? "无" : hk)} · 音量：{cue.Volume}%\n" +
                   (string.IsNullOrWhiteSpace(cue.Note) ? cue.FilePath : cue.Note);
        }

        private void BuildCueVisual(Button btn, CueItem cue, int slot)
        {
            bool selected = _selectedSlot == slot;
            bool playing = cue != null && cue.IsPlaying;
            var bd = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = playing ? ThemeService.Instance.GetBrush("AccentSoft")
                           : (cue?.Highlight == true ? ThemeService.Instance.GetBrush("BgCardAlt")
                              : ThemeService.Instance.GetBrush("BgCard")),
                BorderBrush = playing ? ThemeService.Instance.GetBrush("PlayingColor")
                            : selected ? ThemeService.Instance.GetBrush("Accent")
                            : cue?.Highlight == true ? ThemeService.Instance.GetBrush("Accent")
                            : ThemeService.Instance.GetBrush("Border"),
                BorderThickness = new Thickness(selected || cue?.Highlight == true || playing ? 2 : 1),
                Padding = new Thickness(0)
            };

            var root = new Grid();
            // 状态条三色（v2.0.0）：播放中=绿，播放过=红，未播放=灰
            string barKey = playing ? "PlayingColor" : (cue != null && cue.HasPlayed) ? "DangerColor" : "Border";
            root.Children.Add(new Border
            {
                Height = 3, VerticalAlignment = VerticalAlignment.Top,
                Background = ThemeService.Instance.GetBrush(barKey),
                CornerRadius = new CornerRadius(7, 7, 0, 0)
            });

            var content = new DockPanel { Margin = new Thickness(9, 8, 9, 8) };
            string hk = HotkeyHelper.HotkeyLabel(CurrentPage, slot, D.BroadcastHotkeys, cue);
            var topRow = new Grid { Margin = new Thickness(0, 3, 0, 5) };
            DockPanel.SetDock(topRow, Dock.Top);
            topRow.Children.Add(new TextBlock
            {
                Text = cue == null ? "空槽" : CueTypes.Label(cue.Type) + (cue.Action != CueAction.Media ? " · 联动" : ""),
                FontSize = 10, Foreground = ThemeService.Instance.GetBrush("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center
            });
            if (!string.IsNullOrWhiteSpace(hk))
            {
                var keyBadge = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = ThemeService.Instance.GetBrush("BgInput"),
                    BorderBrush = ThemeService.Instance.GetBrush("BorderStrong"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 1, 5, 1)
                };
                keyBadge.Child = new TextBlock
                {
                    Text = hk, FontSize = 10.5, FontWeight = FontWeights.Bold,
                    Foreground = ThemeService.Instance.GetBrush("Accent")
                };
                topRow.Children.Add(keyBadge);
            }
            content.Children.Add(topRow);

            content.Children.Add(new TextBlock
            {
                Text = cue == null ? "＋ 拖入文件 / 右键编辑" : cue.Title,
                FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = ThemeService.Instance.GetBrush(cue == null ? "TextMuted" : "TextPrimary"),
                TextWrapping = TextWrapping.Wrap, MaxHeight = 34,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            string sub = "";
            if (cue != null)
            {
                var flags = new List<string>();
                if (cue.Locked) flags.Add("锁");
                if (cue.Loop) flags.Add("循环");
                if (cue.Stretch == "UniformToFill") flags.Add("填充");
                else if (cue.Stretch == "Fill") flags.Add("拉伸满屏");
                if (cue.Type == CueType.Video && cue.ScreenVolume != 100) flags.Add("音" + cue.ScreenVolume + "%");
                if (cue.StartOffsetMs > 0) flags.Add("跳" + cue.StartOffsetMs + "ms");
                if (cue.Volume != 85) flags.Add("V" + cue.Volume);
                if (cue.Highlight) flags.Add("★");
                if (cue.Action != CueAction.Media) flags.Add(CueTypes.ActionLabel(cue.Action));
                else if (cue.DurationSec > 0) flags.Add(cue.DurationSec.ToString("0.0") + "s");
                sub = string.Join(" · ", flags);
            }
            var subBlock = new TextBlock
            {
                Text = sub,
                FontSize = 10, Foreground = ThemeService.Instance.GetBrush("PlayingColor"),
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0)
            };
            DockPanel.SetDock(subBlock, Dock.Bottom);
            content.Children.Add(subBlock);

            root.Children.Add(content);
            if (cue != null && (cue.Type == CueType.Audio || cue.Type == CueType.Sfx) && cue.Action == CueAction.Media)
            {
                var bar = new ProgressBar
                {
                    Height = 3, VerticalAlignment = VerticalAlignment.Bottom,
                    Minimum = 0, Maximum = 1,
                    Foreground = ThemeService.Instance.GetBrush("PlayingColor"),
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    IsHitTestVisible = false
                };
                bar.SetBinding(ProgressBar.ValueProperty, new System.Windows.Data.Binding("Progress") { Mode = System.Windows.Data.BindingMode.OneWay });
                root.Children.Add(bar);
            }
            bd.Child = root;
            btn.Background = Brushes.Transparent;
            btn.BorderThickness = new Thickness(0);
            btn.Content = bd;
        }

        private void ShowCueMenu(int slot)
        {
            var page = CurrentPage;
            var cue = page?.Get(slot);
            var menu = new ContextMenu { Background = ThemeService.Instance.GetBrush("BgPanel"), Foreground = ThemeService.Instance.GetBrush("TextPrimary") };
            void Add(string text, Action action)
            {
                var mi = new MenuItem { Header = text };
                mi.Click += (s, e) => action();
                menu.Items.Add(mi);
            }

            Add("编辑…", () => OpenCueEditor(slot, false));
            if (cue != null)
                Add("设置别名…", () =>
                {
                    string alias = PromptTextInput("设置别名（槽位上显示的名字）", cue.Title);
                    if (alias != null && !string.IsNullOrWhiteSpace(alias.Trim()))
                    {
                        cue.Title = alias.Trim();
                        RenderCueGrid(); MarkDirty();
                        UpdateStatus("已设置别名：" + cue.Title);
                    }
                });
            if (cue != null)
            {
                if (cue.Type == CueType.Video || cue.Type == CueType.Image || cue.Type == CueType.Color)
                {
                    Add("加载到预览", () => VideoBus.Instance.SetPreview(cue));
                    Add("GO 直接上屏", () => VideoBus.Instance.QuickPlay(cue));
                }
                else if (cue.Type == CueType.Audio || cue.Type == CueType.Sfx)
                {
                    Add("播放 / 停止", () => TriggerCue(cue, true));
                    Add("选听它（加入选听页）", () => AddToAudition(cue));
                }
                else if (cue.Type == CueType.External || cue.Action != CueAction.Media)
                    Add("执行联动", () => TriggerCue(cue, true));

                if (cue.Type == CueType.Video || cue.Type == CueType.Image)
                {
                    var mStretch = new MenuItem { Header = "画面拉伸" };
                    foreach (var (label, val) in new[]
                    {
                        ("适应（等比 · 可能留黑边）", "Uniform"),
                        ("填充（等比裁剪铺满）", "UniformToFill"),
                        ("拉伸（满屏 · 可能变形）", "Fill"),
                    })
                    {
                        string v = val;
                        var mi = new MenuItem { Header = (cue.Stretch == v ? "✔ " : "　　") + label };
                        mi.Click += (s, e) => { cue.Stretch = v; VideoBus.Instance.ApplyProgramStyle(cue); RenderCueGrid(); MarkDirty(); };
                        mStretch.Items.Add(mi);
                    }
                    menu.Items.Add(mStretch);
                }
                if (cue.Type == CueType.Video)
                {
                    var mVol = new MenuItem { Header = "画面音量（大屏）" };
                    foreach (var p in new[] { 100, 85, 75, 50, 25, 0 })
                    {
                        int pv = p;
                        var mi = new MenuItem { Header = (cue.ScreenVolume == pv ? "✔ " : "　　") + pv + "%" };
                        mi.Click += (s, e) => { cue.ScreenVolume = pv; VideoBus.Instance.ApplyProgramStyle(cue); RenderCueGrid(); MarkDirty(); };
                        mVol.Items.Add(mi);
                    }
                    menu.Items.Add(mVol);
                }

                Add(cue.Locked ? "解锁按钮" : "锁定按钮（防误触）", () => { cue.Locked = !cue.Locked; RenderCueGrid(); MarkDirty(); });
                Add(cue.Highlight ? "取消高亮" : "高亮（醒目提示）", () => { cue.Highlight = !cue.Highlight; RenderCueGrid(); MarkDirty(); });
                Add("复制按钮", () => _clipboardCue = cue.Clone());
            }
            if (_clipboardCue != null) Add("粘贴到此处", () => { page.Set(slot, _clipboardCue.Clone()); RenderCueGrid(); MarkDirty(); });
            if (cue != null) Add("清除按钮", () => { page.Set(slot, null); RenderCueGrid(); MarkDirty(); });

            menu.IsOpen = true;
        }

        /// <summary>通用单行文本输入小窗：返回输入内容；取消返回 null</summary>
        private string PromptTextInput(string title, string initial)
        {
            string result = null;
            var w = new Window
            {
                Title = title, Width = 400, Height = 158,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this, ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Background = ThemeService.Instance.GetBrush("BgRoot"),
                Icon = this.Icon
            };
            var tb = new TextBox { Text = initial ?? "", Margin = new Thickness(14, 14, 14, 8), Style = (Style)FindResource("DarkTextBox") };
            var ok = new Button { Content = "确定", Width = 80, Style = (Style)FindResource("AccentButton") };
            var cancel = new Button { Content = "取消", Width = 70, Style = (Style)FindResource("ToolButton"), Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (s, ev) => { result = tb.Text; w.Close(); };
            cancel.Click += (s, ev) => { result = null; w.Close(); };
            tb.KeyDown += (s, ev) =>
            {
                if (ev.Key == System.Windows.Input.Key.Enter) { result = tb.Text; w.Close(); ev.Handled = true; }
                else if (ev.Key == System.Windows.Input.Key.Escape) { result = null; w.Close(); ev.Handled = true; }
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 0) };
            sp.Children.Add(ok); sp.Children.Add(cancel);
            var root = new StackPanel();
            root.Children.Add(tb); root.Children.Add(sp);
            w.Content = root;
            w.Loaded += (s, ev) => { tb.Focus(); tb.SelectAll(); };
            w.ShowDialog();
            return result;
        }

        private void CueButton_Click(object sender, RoutedEventArgs e)
        {            int slot = (int)((Button)sender).Tag;
            _selectedSlot = slot;
            TriggerCue(CurrentPage?.Get(slot), false);
        }

        private void CueButton_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            int slot = (int)((Button)sender).Tag;
            TriggerCue(CurrentPage?.Get(slot), true);
        }

        /// <summary>统一触发入口：媒体 / 视频上屏 / 音频或音效 / 外部联动</summary>
        private void TriggerCue(CueItem cue, bool direct)
        {
            if (cue == null) { OpenCueEditor(_selectedSlot, false); return; }
            if (cue.Locked) { UpdateStatus($"「{cue.Title}」已锁定，右键可解锁"); return; }

            if (cue.Action != CueAction.Media || cue.Type == CueType.External)
            {
                var msg = ExternalLinkService.Instance.Execute(cue, D);
                if (!string.IsNullOrWhiteSpace(msg)) UpdateStatus(msg);
                return;
            }

            switch (cue.Type)
            {
                case CueType.Video:
                case CueType.Image:
                case CueType.Color:
                    if (direct) { VideoBus.Instance.QuickPlay(cue); UpdateStatus($"直接上屏：{cue.Title}"); }
                    else { VideoBus.Instance.SetPreview(cue); UpdateStatus($"已载入预览：{cue.Title}（空格切播 / 双击直推）"); }
                    break;
                case CueType.Audio:
                case CueType.Sfx:
                    if (AudioEngine.Instance.Trigger(cue)) RunAudioLinkage(cue);
                    break;
            }
        }

        /// <summary>
        /// 音频演出联动（右键 → 编辑 →「演出联动」配置，随工程保存）：
        /// · 联动图片：音频触发的同时把关联图片自动上大屏，音乐播出期间大屏定格这张图；
        /// · 联动 PPT 页：放映中的 PPT 自动跳到第 N 页（PPT 需已在放映，画面经投屏或 PPT 全屏到大屏）。
        /// 音乐自然播完 / 被手动停止后统一切回主 KV（暖场模式则回暖场列表继续循环）。
        /// 普通模式与演出模式统一生效。
        /// </summary>
        private void RunAudioLinkage(CueItem cue)
        {
            if (cue == null) return;
            bool hasImage = !string.IsNullOrWhiteSpace(cue.LinkImagePath) && File.Exists(cue.LinkImagePath);
            if (hasImage)
            {
                var img = new CueItem
                {
                    Title = cue.Title + " · 联动图",
                    Type = CueType.Image,
                    FilePath = cue.LinkImagePath,
                    Loop = false,
                    Volume = 100
                };
                // 先登记联动再上屏：联动图在音乐播出期间定格，结束事件不切画面，曲终统一切回主 KV
                VideoBus.Instance.BeginAudioLinkage(img, cue);
                VideoBus.Instance.QuickPlay(img);
                UpdateStatus("音频联动图已上屏（音乐结束自动回主素材）：" + Path.GetFileName(cue.LinkImagePath));
            }
            if (cue.LinkPptPage > 0)
            {
                if (!hasImage) VideoBus.Instance.BeginAudioLinkage(null, cue); // 仅 PPT 联动：曲终同样统一切画面
                var msg = ExternalLinkService.Instance.PptControl(cue.LinkPptPage.ToString());
                UpdateStatus(msg);
            }
        }

        /// <summary>音频结束（自然播完 / 手动停止）→ 演出联动收尾：定格画面切回主 KV；未在联动中则无副作用</summary>
        private void OnLinkageAudioEnded(CueItem cue)
        {
            var disp = Application.Current?.Dispatcher;
            if (disp == null) { VideoBus.Instance.FinishAudioLinkage(); return; }
            // 延迟到调度器空闲：让引擎移除通道、暖场续播提示等先落定，再收尾联动
            disp.BeginInvoke(new Action(() =>
            {
                try { VideoBus.Instance.FinishAudioLinkage(); } catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void OnAutoNext(CueItem finished)
        {
            var page = CurrentPage;
            if (page == null || finished == null) return;
            int start = -1;
            for (int i = 0; i < page.SlotCount; i++)
                if (ReferenceEquals(page.Get(i), finished) || page.Get(i)?.Id == finished.Id) { start = i; break; }
            if (start < 0) return;
            for (int step = 1; step <= page.SlotCount; step++)
            {
                var next = page.Get((start + step) % page.SlotCount);
                if (next != null && !next.Locked && !AudioEngine.Instance.IsPlaying(next) &&
                    (next.Type == CueType.Audio || next.Type == CueType.Sfx))
                {
                    AudioEngine.Instance.Trigger(next);
                    return;
                }
            }
        }

        private void AddToAudition(CueItem cue)
        {
            var aud = D.Pages.FirstOrDefault(p => p.Id == "page-audition");
            if (aud == null)
            {
                aud = new BoardPage { Id = "page-audition", Name = "选听页", Slots = BoardPage.NewSlots() };
                D.Pages.Add(aud);
            }
            for (int i = 0; i < aud.SlotCount; i++)
            {
                if (aud.Get(i) == null) { aud.Set(i, cue.Clone()); break; }
            }
            MarkDirty();
            UpdateStatus($"已将「{cue.Title}」加入选听页（F4 进入）");
        }
        #endregion

        #region 素材导入与拖放
        private static readonly string[] MediaExt =
        {
            ".mp4",".mkv",".mov",".avi",".webm",".wmv",".m4v",".ts",
            ".png",".jpg",".jpeg",".bmp",".gif",".webp",
            ".mp3",".wav",".flac",".m4a",".aac",".ogg",".wma",
            ".ppt",".pptx",".ppsx",".pps"
        };

        private static CueItem CreateCueFromFile(string path, CueType? forced = null)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".ppt" || ext == ".pptx" || ext == ".ppsx" || ext == ".pps")
            {
                // PPT 拖入 = 「打开并放映」联动按钮（放映/翻页交给 PowerPoint/WPS 本体，保留动画）
                return new CueItem
                {
                    Title = Path.GetFileNameWithoutExtension(path),
                    FilePath = path, Type = CueType.External,
                    Action = CueAction.PptOpen, ActionTarget = path,
                    Note = "PPT：点击打开并放映，右侧「外部联动」可翻页"
                };
            }
            CueType type = forced ?? (
                new[] { ".mp4",".mkv",".mov",".avi",".webm",".wmv",".m4v",".ts" }.Contains(ext) ? CueType.Video :
                new[] { ".png",".jpg",".jpeg",".bmp",".gif",".webp" }.Contains(ext) ? CueType.Image :
                CueType.Audio);
            double dur = 0;
            try { dur = new Shell32Property().GetDuration(path); }
            catch { }
            return new CueItem
            {
                Title = Path.GetFileNameWithoutExtension(path),
                FilePath = path, Type = type,
                Volume = type == CueType.Video ? 85 : 85,
                DurationSec = dur
            };
        }

        /// <summary>轻量读取媒体时长（Shell COM）；失败返回 0 不影响导入</summary>
        private sealed class Shell32Property
        {
            public double GetDuration(string path)
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic folder = shell.NameSpace(Path.GetDirectoryName(path));
                dynamic item = folder.ParseName(Path.GetFileName(path));
                string s = folder.GetDetailsOf(item, 27); // Length
                if (string.IsNullOrEmpty(s)) return 0;
                var parts = s.Split(':');
                if (parts.Length == 3 && double.TryParse(parts[0], out double h) &&
                    double.TryParse(parts[1], out double m) && double.TryParse(parts[2], out double sec))
                    return h * 3600 + m * 60 + sec;
                return 0;
            }
        }

        private int FillSlots(IEnumerable<string> files, CueType? forced = null, int startSlot = -1)
        {
            var page = CurrentPage;
            if (page == null) return 0;
            int filled = 0;
            int i = startSlot >= 0 ? startSlot : 0;
            foreach (var f in files)
            {
                while (i < 24 && page.Get(i) != null) i++;
                if (i >= 24) break;
                page.Set(i, CreateCueFromFile(f, forced));
                filled++;
                i++;
            }
            if (filled > 0) { RenderCueGrid(); MarkDirty(); }
            return filled;
        }

        private void btnImport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Title = "导入视频 / 图片 / 音频素材",
                Filter = "媒体文件|" + string.Join(";", MediaExt.Select(x => "*" + x)) + "|所有文件|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                int n = FillSlots(dlg.FileNames);
                UpdateStatus($"已导入 {n} 个素材到「{CurrentPage?.Name}」");
            }
        }

        /// <summary>启动时把「素材」目录中尚未载入的文件自动补入当前页空槽（幂等）</summary>
        private void AutoLoadMaterials()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "素材");
            if (!Directory.Exists(dir)) return;
            var files = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly)
                .Where(f => MediaExt.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f).ToList();
            var page = CurrentPage;
            if (files.Count == 0 || page == null) return;
            var existing = new HashSet<string>(
                page.Slots.Where(c => c != null && !string.IsNullOrEmpty(c.FilePath)).Select(c => c.FilePath),
                StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                if (existing.Contains(f)) continue;
                for (int i = 0; i < 24; i++)
                    if (page.Get(i) == null) { page.Set(i, CreateCueFromFile(f)); break; }
            }
            MarkDirty();
        }

        private void btnScanMaterials_Click(object sender, RoutedEventArgs e)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "素材");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var files = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly)
                .Where(f => MediaExt.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f).ToList();
            if (files.Count == 0) { UpdateStatus("素材目录为空：把音视频文件放入程序目录下的「素材」文件夹后点此扫描"); return; }
            int n = FillSlots(files);
            UpdateStatus($"已从素材目录导入 {n} 个文件（直接拖入按钮更快捷）");
        }

        private static bool HasFileDrop(System.Windows.DragEventArgs e)
            => e.Data != null && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);

        /// <summary>WPF 拖放必须在 DragEnter / DragOver 阶段都给出 Copy，否则 OLE 会显示禁止光标并拒绝 Drop</summary>
        private static void AcceptFileDrop(System.Windows.DragEventArgs e)
        {
            e.Effects = HasFileDrop(e) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            e.Handled = true;
        }

        private static List<string> CollectDroppedFiles(System.Windows.DragEventArgs e)
        {
            var result = new List<string>();
            if (!HasFileDrop(e)) return result;
            if (!(e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] raw)) return result;
            foreach (var f in raw)
            {
                try
                {
                    if (Directory.Exists(f))
                        result.AddRange(Directory.EnumerateFiles(f, "*.*", SearchOption.AllDirectories)
                            .Where(p => MediaExt.Contains(Path.GetExtension(p).ToLowerInvariant())));
                    else if (File.Exists(f) && MediaExt.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        result.Add(f);
                }
                catch { }
            }
            return result;
        }

        private void ReportUnsupportedDrop(System.Windows.DragEventArgs e)
        {
            if (!HasFileDrop(e)) return;
            var raw = e.Data.GetData(System.Windows.DataFormats.FileDrop) as string[];
            if (raw != null && raw.Length > 0)
            {
                UpdateStatus("拖入的文件格式不受支持（支持 mp4/mkv/mov/avi、png/jpg、mp3/wav、ppt/pptx 等）");
                Services.AppLog.Write("拖入格式不支持：" + string.Join("; ", raw));
            }
        }

        private void SetDropHighlight(Border zone, bool on)
        {
            if (zone == null) return;
            string key = on ? "Accent" : (zone == programDropZone ? "ProgramColor" : "Border");
            zone.BorderBrush = ThemeService.Instance.GetBrush(key);
            zone.BorderThickness = new Thickness(on ? 3 : 1);
        }

        private void Window_DragEnter(object sender, System.Windows.DragEventArgs e) => AcceptFileDrop(e);
        private void Window_DragOver(object sender, System.Windows.DragEventArgs e) => AcceptFileDrop(e);

        private void Monitor_DragEnter(object sender, System.Windows.DragEventArgs e) => Monitor_DragOver(sender, e);

        private void Monitor_DragOver(object sender, System.Windows.DragEventArgs e)
        {
            AcceptFileDrop(e);
            if (sender is Border b) SetDropHighlight(b, HasFileDrop(e));
        }

        private void Monitor_DragLeave(object sender, System.Windows.DragEventArgs e)
        {
            if (sender is Border b) SetDropHighlight(b, false);
        }

        /// <summary>拖到 PROGRAM / PREVIEW 监视器：导入素材；拖到 PREVIEW 时顺带载入预览，不自动上 PROGRAM</summary>
        private void Monitor_Drop(object sender, System.Windows.DragEventArgs e)
        {
            if (sender is Border b) SetDropHighlight(b, false);
            var files = CollectDroppedFiles(e);
            if (files.Count == 0) { ReportUnsupportedDrop(e); e.Handled = true; return; }
            int n = FillSlots(files);
            if (n == 0)
            {
                UpdateStatus("当前页 24 个槽位已满，请先清空槽位或新增页面再拖入");
                e.Handled = true; return;
            }
            bool isPreview = sender == previewDropZone;
            var first = isPreview ? CurrentPage?.Slots.FirstOrDefault(c => c != null && files.Contains(c.FilePath)) : null;
            if (first != null)
            {
                VideoBus.Instance.SetPreview(first);
                UpdateStatus($"已拖入 {n} 个素材并载入预览：{first.Title}（空格 CUT 上屏 / 双击直推）");
            }
            else
                UpdateStatus($"已拖入 {n} 个素材并填入空槽（拖到指定槽位可精确放位，空格 CUT 上屏）");
            Services.AppLog.Write($"拖放到{(isPreview ? "PREVIEW" : "PROGRAM")}监视器：导入 {n} 个素材");
            e.Handled = true;
        }

        private void CueButton_DragEnter(object sender, System.Windows.DragEventArgs e) => CueButton_DragOver(sender, e);

        private void CueButton_DragOver(object sender, System.Windows.DragEventArgs e)
        {
            AcceptFileDrop(e);
            if (sender is Button btn && btn.Content is Border bd)
                bd.BorderBrush = ThemeService.Instance.GetBrush(HasFileDrop(e) ? "Accent" : "Border");
        }

        private void CueButton_DragLeave(object sender, System.Windows.DragEventArgs e)
        {
            if (sender is Button btn && btn.Content is Border bd)
                bd.BorderBrush = ThemeService.Instance.GetBrush(btn.DataContext is CueItem { Highlight: true } ? "Accent" : "Border");
        }

        private void CueButton_Drop(int slot, System.Windows.DragEventArgs e)
        {
            var files = CollectDroppedFiles(e);
            if (files.Count == 0) { ReportUnsupportedDrop(e); e.Handled = true; return; }
            var page = CurrentPage;
            if (page == null) { e.Handled = true; return; }
            int i = slot, n = 0;
            foreach (var f in files)
            {
                if (i >= 24) break;
                page.Set(i, CreateCueFromFile(f));
                n++; i++;
            }
            _selectedSlot = slot;
            RenderCueGrid();
            MarkDirty();
            string hk = HotkeyHelper.HotkeyLabel(page, slot, D.BroadcastHotkeys, page.Get(slot));
            UpdateStatus($"已在槽位 {hk} 拖入 {n} 个素材");
            Services.AppLog.Write($"拖入槽位 {slot}：{n} 个素材");
            e.Handled = true;
        }

        private void Window_Drop(object sender, System.Windows.DragEventArgs e)
        {
            var files = CollectDroppedFiles(e);
            if (files.Count == 0) { ReportUnsupportedDrop(e); e.Handled = true; return; }
            int n = FillSlots(files);
            UpdateStatus(n > 0
                ? $"已导入 {n} 个素材（拖到指定槽位可精确放位，拖到 PREVIEW 可即时预览）"
                : "当前页 24 个槽位已满，请先清空槽位或新增页面再拖入");
            Services.AppLog.Write($"窗口拖放导入：{n} 个素材");
            e.Handled = true;
        }
        #endregion

        #region 工具栏选项
        private void tglOption_Click(object sender, RoutedEventArgs e) => ApplyToggleOptions();

        private void ApplyToggleOptions()
        {
            D.MultiPlayMode = tglMultiPlay.IsChecked == true;
            D.AutoPlayNext = tglAutoNext.IsChecked == true;
            D.ManualNext = tglManualNext.IsChecked == true;
            D.FadeOnStop = tglFadeStop.IsChecked == true;
            SyncSettings();
        }

        private void SetDuck(bool on)
        {
            AudioEngine.Instance.SetDuck(on);
            VideoBus.Instance.SetDuck(on, D.DuckLevel, D.DuckFadeMs);
        }

        private void tglDuck_Click(object sender, RoutedEventArgs e) => SetDuck(tglDuck.IsChecked == true);

        private void btnStopAll_Click(object sender, RoutedEventArgs e)
        {
            if (D.FadeOnStop && !_stopArmed)
            {
                AudioEngine.Instance.StopAll(true);
                _stopArmed = true;
                UpdateStatus("正在淡出停止…再按一次立即停止");
            }
            else
            {
                AudioEngine.Instance.StopAll(false);
                _stopArmed = false;
                UpdateStatus("已立即停止全部音频");
            }
        }

        private void btnPause_Click(object sender, RoutedEventArgs e) => AudioEngine.Instance.TogglePause();

        // ===== 监视器播放控制条（借鉴倍好用） =====
        private static string Fmt(TimeSpan t) => $"{(int)t.TotalMinutes:D2}:{t.Seconds:D2}";

        /// <summary>v2.4.0 刷新 PROGRAM / PREVIEW 之间的声音电平指示：实时采集系统输出电平（音乐 / 音效 / 视频声音）</summary>
        private void UpdateAudioMeter()
        {
            if (audioMeter == null) return;
            var svc = AudioLevelService.Instance;
            svc.EnsureAlive();
            bool capturing = svc.IsCapturing;
            bool got = svc.Consume(out float peakL, out float peakR, out float rmsL, out float rmsR);
            audioMeter.SetData(ToDb(rmsL), ToDb(rmsR), ToDb(peakL), ToDb(peakR), got, capturing);

            string tip = capturing
                ? "实时输出电平（dBFS）\n绿：正常 · 黄：-18 dB 以上 · 红：-6 dB 接近上限\n右侧为 dB 刻度 · 底部数字：峰值读数\n看电平对比各素材响度，统一声音大小"
                : (string.IsNullOrEmpty(svc.LastError) ? "正在连接音频输出设备…" : svc.LastError + "\n请检查系统默认播放设备（设置 → 系统 → 声音）");
            if (tip != _meterTip)
            {
                _meterTip = tip;
                audioMeter.ToolTip = tip;
            }
        }

        private static float ToDb(float linear)
        {
            if (linear <= 0.00001f) return -100f;
            return (float)(20.0 * Math.Log10(linear));
        }

        private void UpdateMediaBar()
        {
            var s = monitorSurface;
            bool live = s.IsVideoPlaying;
            sldMediaPos.IsEnabled = live;
            btnPlayPause.Content = live && s.IsPaused ? "▶" : (live ? "⏸" : "▶");
            btnPlayPause.Opacity = live ? 1 : 0.45;
            if (!live)
            {
                if (sldMediaPos.Value != 0) sldMediaPos.Value = 0;
                lblMediaTime.Text = "00:00 / 00:00";
                return;
            }
            var dur = s.Duration;
            var pos = s.Position;
            lblMediaTime.Text = $"{Fmt(pos)} / {Fmt(dur)}";
            if (!_scrubbing && dur.TotalMilliseconds > 0)
            {
                sldMediaPos.Maximum = dur.TotalMilliseconds;
                sldMediaPos.Value = Math.Max(0, pos.TotalMilliseconds);
            }
        }

        private void btnPlayPause_Click(object sender, RoutedEventArgs e) => monitorSurface.TogglePause();

        private void sldMediaPos_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => _scrubbing = true;

        private void sldMediaPos_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            _scrubbing = false;
            monitorSurface.Seek(TimeSpan.FromMilliseconds(sldMediaPos.Value));
        }

        private void sldMediaPos_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // 点击轨道直接跳转
            if (monitorSurface.IsVideoPlaying && sldMediaPos.Maximum > 0)
                monitorSurface.Seek(TimeSpan.FromMilliseconds(sldMediaPos.Maximum * e.GetPosition(sldMediaPos).X / Math.Max(1, sldMediaPos.ActualWidth)));
        }


        private void btnAudition_Click(object sender, RoutedEventArgs e)
        {
            var aud = D.Pages.FirstOrDefault(p => p.Id == "page-audition");
            if (aud == null) return;
            D.ActivePageId = aud.Id;
            FillPageTabs();
            RenderCueGrid();
            UpdateStatus("已进入「选听页」：在主页面右键音频按钮 →「选听它」可加入");
            MarkDirty();
        }

        private void btnAddExternal_Click(object sender, RoutedEventArgs e) => OpenCueEditor(_selectedSlot, true);
        #endregion

        #region 总线 / 输出 / 音量
        private void btnCut_Click(object sender, RoutedEventArgs e) => VideoBus.Instance.Take();
        private void btnGo_Click(object sender, RoutedEventArgs e) => VideoBus.Instance.Take();
        private void btnBlackout_Click(object sender, RoutedEventArgs e) => VideoBus.Instance.Blackout();
        private void btnMaster_Click(object sender, RoutedEventArgs e) => VideoBus.Instance.GoMaster(false);
        private void btnStandby_Click(object sender, RoutedEventArgs e) => VideoBus.Instance.GoStandby();

        private void btnWarmup_Click(object sender, RoutedEventArgs e) => StageModeService.Instance.ToggleWarmup();

        private void btnShowMode_Click(object sender, RoutedEventArgs e) => StageModeService.Instance.ToggleShow();

        /// <summary>模式按钮视觉状态：激活高亮 + 文案变化</summary>
        private void RefreshModeButtons()
        {
            var mode = StageModeService.Instance.Mode;
            bool warm = mode == StageMode.Warmup;
            bool show = mode == StageMode.Show;
            btnWarmup.Content = warm ? "暖场中 ● [F6]" : "暖场模式 [F6]";
            btnWarmup.Style = FindResource(warm ? "AccentButton" : "ToolButton") as Style;
            btnShowMode.Content = show ? "演出中 ● [F9]" : "演出模式 [F9]";
            btnShowMode.Style = FindResource(show ? "AccentButton" : "ToolButton") as Style;
        }

        /// <summary>首次运行释放 6 张主题化内置宣传待机图到 Data 目录；未设置过待机图时默认使用当前主题那张</summary>
        private void EnsureBuiltInStandby()
        {
            try
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "Data", "待机图");
                Directory.CreateDirectory(dir);
                string[] keys = { "gala", "sports", "conference", "stage", "awards", "rehearsal" };
                foreach (var key in keys)
                {
                    string path = Path.Combine(dir, key + ".png");
                    if (File.Exists(path)) continue;
                    var frame = BitmapFrame.Create(new Uri($"pack://application:,,,/Resources/standby/{key}.png"));
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(frame);
                    using var fs = new FileStream(path, FileMode.Create);
                    enc.Save(fs);
                }
                if (string.IsNullOrWhiteSpace(D.StandbyImagePath))
                {
                    D.StandbyImagePath = Path.Combine(dir, ThemeService.Instance.CurrentKey + ".png");
                    WorkspaceStore.Instance.Save();
                }
            }
            catch (Exception ex) { UpdateStatus("内置待机图初始化失败：" + ex.Message); }
        }

        /// <summary>首次运行释放内置常用音效到 Data/Sfx 并创建「常用音效」预置页（加入所有场景）</summary>
        private void EnsureBuiltInSfxPage()
        {
            try
            {
                const int SfxPresetVersionCurrent = 2; // v1.7.1：内置音效升级为真实录音
                string dir = Path.Combine(AppContext.BaseDirectory, "Data", "Sfx");
                Directory.CreateDirectory(dir);
                string[] names = { "开场提示音", "结束退场提示音", "领导入场", "领导上台", "门铃", "笑声", "掌声", "欢呼声", "倒计时提示", "鼓点咚" };
                bool upgrade = D.SfxPresetVersion < SfxPresetVersionCurrent;
                foreach (var n in names)
                {
                    string path = Path.Combine(dir, n + ".wav");
                    if (File.Exists(path) && !upgrade) continue;
                    var src = Application.GetResourceStream(new Uri($"pack://application:,,,/Resources/Sfx/{n}.wav"));
                    using (var fs = new FileStream(path, FileMode.Create))
                        src.Stream.CopyTo(fs);
                }
                if (upgrade)
                {
                    D.SfxPresetVersion = SfxPresetVersionCurrent;
                    WorkspaceStore.Instance.Save();
                }
                if (D.SfxPresetAdded) return;

                // 已有同名页则不重复创建（防止手动删除后再次自动出现）
                if (D.Pages.Any(p => p.Name == "常用音效")) { D.SfxPresetAdded = true; return; }
                var page = new BoardPage { Name = "常用音效", Columns = 5, Rows = 2 };
                for (int i = 0; i < names.Length; i++)
                {
                    page.Slots[i] = new CueItem
                    {
                        Title = names[i],
                        Type = CueType.Sfx,
                        FilePath = Path.Combine(dir, names[i] + ".wav"),
                        Volume = 90,
                        FadeOutMs = 300,
                        DurationSec = 0
                    };
                }
                D.Pages.Add(page);
                foreach (var scene in D.Scenes)
                    if (!scene.PageIds.Contains(page.Id)) scene.PageIds.Add(page.Id);
                D.SfxPresetAdded = true;
                WorkspaceStore.Instance.Save();
                UpdateStatus("已创建「常用音效」预置页（10 个内置音效，A–J 快捷键触发）");
            }
            catch (Exception ex) { UpdateStatus("常用音效初始化失败：" + ex.Message); }
        }

        private void btnLottery_Click(object sender, RoutedEventArgs e)
        {
            if (_lotteryPanel != null && _lotteryPanel.IsLoaded) { _lotteryPanel.Activate(); return; }
            _lotteryPanel = new Views.LotteryPanelWindow { Owner = this };
            _lotteryPanel.Show();
        }

        private void cbTransition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || cbTransition.SelectedIndex < 0) return;
            D.Transition = (TransitionType)cbTransition.SelectedIndex;
            VideoBus.Instance.ApplySettings(D);
            MarkDirty();
        }

        private void tbTransitionMs_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(tbTransitionMs.Text, out int ms)) { D.TransitionMs = Math.Max(0, Math.Min(5000, ms)); VideoBus.Instance.ApplySettings(D); MarkDirty(); }
        }

        private void chkAudioFollowVideo_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            D.AudioFollowVideo = chkAudioFollowVideo.IsChecked == true;
            VideoBus.Instance.SetAudioFollowVideo(D.AudioFollowVideo);
            MarkDirty();
        }

        private void btnOutput_Click(object sender, RoutedEventArgs e) => ToggleOutput();

        private void ToggleOutput()
        {
            if (_outputWindow != null && _outputWindow.IsLoaded)
            {
                _outputWindow.Close();
                _outputWindow = null;
                btnOutput.Content = "全屏输出 F2";
                Activate();
                UpdateStatus("已关闭全屏输出");
            }
            else
            {
                _outputWindow = new OutputWindow();
                _outputWindow.Closed += (s, ev) => { _outputWindow = null; btnOutput.Content = "全屏输出 F2"; Activate(); };
                _outputWindow.ShowOnScreen(D.OutputScreenIndex);
                _outputWindow.ApplySettings(D);
                btnOutput.Content = "关闭输出 F2";
                UpdateStatus("全屏输出已开启（ESC 关闭输出窗，不影响主程序）");
            }
        }

        private void cbOutputScreen_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || cbOutputScreen.SelectedIndex < 0) return;
            D.OutputScreenIndex = cbOutputScreen.SelectedIndex;
            MarkDirty();
        }

        private void chkOutputOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            D.ShowOverlay = chkOverlay.IsChecked == true;
            D.ShowTimer = chkTimer.IsChecked == true;
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void tbOverlay_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            D.OverlayText = tbOverlay.Text;
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void tbTimerSec_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(tbTimerSec.Text, out int sec)) { D.TimerSeconds = Math.Max(1, sec); _outputWindow?.ApplySettings(D); MarkDirty(); }
        }

        private void chkTicker_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            D.ShowTicker = chkTicker.IsChecked == true;
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void tbTicker_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            D.TickerText = tbTicker.Text;
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void tbTickerSec_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(tbTickerSec.Text, out int sec)) { D.TickerSpeedSec = Math.Max(5, Math.Min(600, sec)); _outputWindow?.ApplySettings(D); MarkDirty(); }
        }

        private static Color ParseHexColor(string hex)
        {
            try
            {
                return string.IsNullOrWhiteSpace(hex)
                    ? Colors.White : (Color)ColorConverter.ConvertFromString(hex.Trim());
            }
            catch { return Colors.White; }
        }

        private void tbOverlaySize_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(tbOverlaySize.Text, out int sz))
            { D.OverlayFontSize = Math.Max(12, Math.Min(120, sz)); _outputWindow?.ApplySettings(D); MarkDirty(); }
        }

        private void tbTickerSize_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (int.TryParse(tbTickerSize.Text, out int sz))
            { D.TickerFontSize = Math.Max(12, Math.Min(120, sz)); _outputWindow?.ApplySettings(D); MarkDirty(); }
        }

        private void sldOverlayPos_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            D.OverlayPosition = (int)Math.Round(sldOverlayPos.Value);
            lblOverlayPos.Text = D.OverlayPosition + "%";
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void sldTickerPos_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            D.TickerPosition = (int)Math.Round(sldTickerPos.Value);
            lblTickerPos.Text = D.TickerPosition + "%";
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void btnKvInfo_Click(object sender, RoutedEventArgs e)
        {
            if (_kvInfoWindow != null && _kvInfoWindow.IsLoaded)
            {
                _kvInfoWindow.Activate();
                return;
            }
            _kvInfoWindow = new Views.KvInfoWindow(() =>
            {
                _outputWindow?.ApplySettings(D);
                MarkDirty();
            }, OpenLayoutPreview)
            { Owner = this };
            _kvInfoWindow.Closed += (s, ev) => _kvInfoWindow = null;
            _kvInfoWindow.Show();
        }

        private void btnLayoutPreview_Click(object sender, RoutedEventArgs e) => OpenLayoutPreview();

        private void OpenLayoutPreview()
        {
            if (_layoutPreviewWindow != null && _layoutPreviewWindow.IsLoaded)
            {
                _layoutPreviewWindow.Activate();
                return;
            }
            _layoutPreviewWindow = new Views.LayoutPreviewWindow { Owner = this };
            _layoutPreviewWindow.Closed += (s, ev) => _layoutPreviewWindow = null;
            _layoutPreviewWindow.Show();
        }

        private void btnOverlayColor_Click(object sender, RoutedEventArgs e) => PickCaptionColor(true);
        private void btnTickerColor_Click(object sender, RoutedEventArgs e) => PickCaptionColor(false);
        private void btnOverlayBgColor_Click(object sender, RoutedEventArgs e) => PickCaptionBgColor(true);
        private void btnTickerBgColor_Click(object sender, RoutedEventArgs e) => PickCaptionBgColor(false);

        private void sldOverlayBgOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            D.OverlayBgOpacity = (int)Math.Round(sldOverlayBgOpacity.Value);
            lblOverlayBgOpacity.Text = D.OverlayBgOpacity + "%";
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void sldTickerBgOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            D.TickerBgOpacity = (int)Math.Round(sldTickerBgOpacity.Value);
            lblTickerBgOpacity.Text = D.TickerBgOpacity + "%";
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private static string PickHexColor(string current)
        {
            var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true };
            try { dlg.Color = System.Drawing.ColorTranslator.FromHtml(string.IsNullOrWhiteSpace(current) ? "#000000" : current); }
            catch { }
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
            return $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
        }

        private void PickCaptionColor(bool overlay)
        {
            string hex = PickHexColor(overlay ? D.OverlayColor : D.TickerColor);
            if (hex == null) return;
            if (overlay)
            {
                D.OverlayColor = hex;
                btnOverlayColor.Background = new SolidColorBrush(ParseHexColor(hex));
            }
            else
            {
                D.TickerColor = hex;
                btnTickerColor.Background = new SolidColorBrush(ParseHexColor(hex));
            }
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        private void PickCaptionBgColor(bool overlay)
        {
            string hex = PickHexColor(overlay ? D.OverlayBgColor : D.TickerBgColor);
            if (hex == null) return;
            if (overlay)
            {
                D.OverlayBgColor = hex;
                btnOverlayBgColor.Background = new SolidColorBrush(ParseHexColor(hex));
            }
            else
            {
                D.TickerBgColor = hex;
                btnTickerBgColor.Background = new SolidColorBrush(ParseHexColor(hex));
            }
            _outputWindow?.ApplySettings(D);
            MarkDirty();
        }

        /// <summary>更多菜单：导入素材 / 扫描素材目录 / 选听页 / 联动按钮（精简主工具栏）</summary>
        private void btnMore_Click(object sender, RoutedEventArgs e)
        {
            var m = new ContextMenu { Background = ThemeService.Instance.GetBrush("BgPanel"), Foreground = ThemeService.Instance.GetBrush("TextPrimary") };
            void Add(string text, Action action)
            {
                var mi = new MenuItem { Header = text };
                mi.Click += (s, ev) => action();
                m.Items.Add(mi);
            }
            Add("导入素材…", () => btnImport_Click(sender, new RoutedEventArgs()));
            Add("扫描素材目录", () => btnScanMaterials_Click(sender, new RoutedEventArgs()));
            Add("选听页 [F4]", () => btnAudition_Click(sender, new RoutedEventArgs()));
            Add("联动按钮", () => btnAddExternal_Click(sender, new RoutedEventArgs()));
            m.PlacementTarget = (UIElement)sender;
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            m.IsOpen = true;
        }

        /// <summary>监视器画面强制 16:9（v1.9.0）：容器尺寸变化时按比例计算画面宽高并居中</summary>
        private void Aspect_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Grid g && g.Tag is string name && FindName(name) is FrameworkElement surface)
            {
                double w = e.NewSize.Width, h = e.NewSize.Height;
                double cw = Math.Min(w, h * 16.0 / 9.0);
                surface.Width = cw;
                surface.Height = cw * 9.0 / 16.0;
            }
        }

        private void btnResetTimer_Click(object sender, RoutedEventArgs e) => _outputWindow?.ApplySettings(D);

        private void sldVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            D.MasterVolume = (int)sldMaster.Value;
            D.MusicVolume = (int)sldMusic.Value;
            D.SfxVolume = (int)sldSfx.Value;
            D.VideoVolume = (int)sldVideo.Value;
            lblMaster.Text = D.MasterVolume + "%";
            lblMusic.Text = D.MusicVolume + "%";
            lblSfx.Text = D.SfxVolume + "%";
            lblVideo.Text = D.VideoVolume + "%";
            AudioEngine.Instance.SetVolumes(D.MasterVolume, D.MusicVolume, D.SfxVolume);
            VideoBus.Instance.SetVideoVolume(D.VideoVolume);
            MarkDirty();
        }

        private void sldDuck_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            D.DuckLevel = (int)sldDuckLevel.Value;
            D.DuckFadeMs = (int)sldDuckFade.Value;
            lblDuckLevel.Text = D.DuckLevel + "%";
            lblDuckFade.Text = D.DuckFadeMs + "ms";
            SyncSettings();
            // 正在闪避 / 有背景画面时，让视频声音也按新电平与新的淡化时长立即生效
            if (AudioEngine.Instance.IsDucking)
                VideoBus.Instance.SetDuck(true, D.DuckLevel, D.DuckFadeMs);
        }

        private void RefreshChannelList()
        {
            channelList.Children.Clear();
            var cues = AudioEngine.Instance.ActiveCues;
            lblNoChannel.Visibility = cues.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var cue in cues)
            {
                var border = new Border
                {
                    Background = ThemeService.Instance.GetBrush("BgCard"),
                    BorderBrush = ThemeService.Instance.GetBrush("PlayingColor"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 0, 0, 5)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(new TextBlock
                {
                    Text = (cue.Type == CueType.Audio ? "♪ " : "● ") + cue.Title,
                    Foreground = ThemeService.Instance.GetBrush("TextPrimary"),
                    FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var stop = new Button
                {
                    Content = "停", Tag = cue, FontSize = 10, Padding = new Thickness(7, 2, 7, 2),
                    Style = FindResource("ToolButton") as Style, Margin = new Thickness(5, 0, 0, 0)
                };
                stop.Click += (s, ev) => AudioEngine.Instance.Stop(cue);
                Grid.SetColumn(stop, 1);
                grid.Children.Add(stop);
                border.Child = grid;
                channelList.Children.Add(border);
            }
        }
        #endregion

        #region 外部联动界面
        private void UpdateLotteryStatus()
        {
            string exe = string.IsNullOrWhiteSpace(D.LotteryExePath) ? ExternalLinkService.Instance.DetectLotteryExe() : D.LotteryExePath;
            if (!string.IsNullOrEmpty(exe)) D.LotteryExePath = exe;
            string running = ExternalLinkService.Instance.FindWindows("年会抽奖").Count > 0 ? "（运行中）" : "";
            lblLotteryStatus.Text = string.IsNullOrEmpty(exe)
                ? "未自动定位抽奖系统，请在「设置」中指定 exe 路径"
                : $"已关联：{Path.GetFileName(exe)} {running}";
        }

        private void btnLaunchLottery_Click(object sender, RoutedEventArgs e)
        {
            string exe = string.IsNullOrWhiteSpace(D.LotteryExePath) ? ExternalLinkService.Instance.DetectLotteryExe() : D.LotteryExePath;
            if (string.IsNullOrEmpty(exe)) { UpdateStatus("未找到年会抽奖系统，请在设置中指定路径"); return; }
            D.LotteryExePath = exe;
            if (ExternalLinkService.Instance.LaunchOrActivate(exe)) UpdateStatus("已启动/激活年会抽奖系统");
            UpdateLotteryStatus();
            MarkDirty();
        }

        private void btnImportLotteryMusic_Click(object sender, RoutedEventArgs e)
        {
            string dir = string.IsNullOrWhiteSpace(D.LotteryMusicDir) ? ExternalLinkService.Instance.DetectLotteryMusicDir() : D.LotteryMusicDir;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                UpdateStatus("未找到年会抽奖系统的「备选音乐」目录，请在设置中指定");
                return;
            }
            var files = Directory.GetFiles(dir, "*.mp3").OrderBy(f => f).ToList();
            int n = FillSlots(files, CueType.Audio);
            UpdateStatus($"已从年会抽奖系统导入 {n} 首备选音乐（点击即播放/淡出停止）");
        }

        private void btnLotteryStart_Click(object sender, RoutedEventArgs e)
        {
            D.LotteryStartKey = tbLotteryStartKey.Text.Trim();
            markAndSave();
            var hwnd = ExternalLinkService.Instance.FindWindowByTitle("年会抽奖");
            ExternalLinkService.Instance.SendKeySpec(D.LotteryStartKey, hwnd);
            UpdateStatus("已向年会抽奖系统发送开始按键 " + D.LotteryStartKey);
        }

        private void btnLotteryStop_Click(object sender, RoutedEventArgs e)
        {
            D.LotteryStopKey = tbLotteryStopKey.Text.Trim();
            markAndSave();
            var hwnd = ExternalLinkService.Instance.FindWindowByTitle("年会抽奖");
            ExternalLinkService.Instance.SendKeySpec(D.LotteryStopKey, hwnd);
            UpdateStatus("已向年会抽奖系统发送停止按键 " + D.LotteryStopKey);
        }

        private void btnMediaKey_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            UpdateStatus(ExternalLinkService.Instance.MediaControl(btn?.Tag?.ToString()));
        }

        private void btnLaunchPlayer_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(D.PlayerExePath) || !File.Exists(D.PlayerExePath))
            {
                UpdateStatus("请在「设置」中指定音乐播放器 exe 路径；也可直接用上方媒体键控制正在运行的播放器");
                return;
            }
            ExternalLinkService.Instance.LaunchOrActivate(D.PlayerExePath);
        }

        private void btnOpenPpt_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "打开 PPT 演示文稿", Filter = "PowerPoint|*.pptx;*.ppt;*.ppsx;*.pps" };
            if (dlg.ShowDialog() != true) return;
            D.DefaultPptPath = dlg.FileName;
            MarkDirty();
            UpdateStatus(ExternalLinkService.Instance.PptOpen(D.DefaultPptPath));
        }

        private void btnPptCmd_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            UpdateStatus(ExternalLinkService.Instance.PptControl(btn?.Tag?.ToString()));
        }

        private void btnStartCapture_Click(object sender, RoutedEventArgs e)
        {
            D.CaptureTitleKeyword = tbCaptureTitle.Text.Trim();
            MarkDirty();
            if (!string.IsNullOrWhiteSpace(D.CaptureTitleKeyword))
                VideoBus.Instance.StartCapture(D.CaptureTitleKeyword);
        }

        private void btnStopCapture_Click(object sender, RoutedEventArgs e) => VideoBus.Instance.StopCapture();
        #endregion

        #region 编辑 / 设置 / 保存 / 帮助
        private void OpenCueEditor(int slot, bool externalPreset)
        {
            var page = CurrentPage;
            if (page == null) return;
            var cue = page.Get(slot)?.Clone();
            bool isNew = cue == null;
            if (isNew) cue = new CueItem();
            if (externalPreset && isNew) { cue.Type = CueType.External; cue.Action = CueAction.LaunchApp; cue.Title = "外部联动"; }
            var dlg = new CueEditorWindow(cue, slot, D.BroadcastHotkeys);
            dlg.Owner = this;
            if (dlg.ShowDialog() == true)
            {
                page.Set(slot, dlg.Result);
                RenderCueGrid();
                MarkDirty();
                UpdateStatus($"{(isNew ? "已添加" : "已更新")}按钮「{dlg.Result.Title}」");
            }
        }

        private void btnSave_Click(object sender, RoutedEventArgs e)
        {
            WorkspaceStore.Instance.Save();
            UpdateStatus("工程已保存：" + WorkspaceStore.Instance.WorkspaceFile);
        }

        private void btnSettings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SettingsWindow();
            dlg.Owner = this;
            if (dlg.ShowDialog() == true)
            {
                FillThemes();
                FillOutputScreens();
                FillControls();
                FillPageTabs();
                SyncSettings();
                ThemeService.Instance.Apply(D.ThemeKey, D.CustomAccent);
                RenderCueGrid();
                UpdateLotteryStatus();
                UpdateStatus("设置已保存");
            }
        }

        private void btnHelp_Click(object sender, RoutedEventArgs e)
        {
            new ShortcutHelpWindow { Owner = this }.ShowDialog();
        }

        private void markAndSave() => MarkDirty();
        #endregion

        #region 快捷键
        private bool IsTextInputFocused()
        {
            var el = Keyboard.FocusedElement;
            if (el is System.Windows.Controls.TextBox || el is PasswordBox) return true;
            if (el is ComboBox cb && cb.IsDropDownOpen) return true;
            return false;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (IsTextInputFocused())
            {
                if (e.Key == Key.Escape) { (Keyboard.FocusedElement as UIElement)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); e.Handled = true; }
                return;
            }

            var mods = Keyboard.Modifiers;
            if ((e.Key == Key.LeftShift || e.Key == Key.RightShift) && mods == ModifierKeys.Shift && !_shiftDown)
            {
                _shiftDown = true;
                SetDuck(true);
                UpdateStatus("解说闪避：背景音自动降低");
                e.Handled = true;
                return;
            }

            if (mods == ModifierKeys.Control)
            {
                if (e.Key >= Key.D1 && e.Key <= Key.D6)
                {
                    int i = e.Key - Key.D1;
                    if (i < ThemeService.Instance.Themes.Count) { SetTheme(ThemeService.Instance.Themes[i].Key); MarkDirty(); UpdateStatus("主题 → " + ThemeService.Instance.Themes[i].Name); }
                    e.Handled = true; return;
                }
                if (e.Key == Key.M) { tglMultiPlay.IsChecked = !tglMultiPlay.IsChecked; ApplyToggleOptions(); e.Handled = true; return; }
                if (e.Key == Key.A) { tglAutoNext.IsChecked = !tglAutoNext.IsChecked; ApplyToggleOptions(); e.Handled = true; return; }
                if (e.Key == Key.D) { tglDuck.IsChecked = !tglDuck.IsChecked; SetDuck(tglDuck.IsChecked == true); e.Handled = true; return; }
            }

            if (mods == ModifierKeys.Alt && e.Key >= Key.D1 && e.Key <= Key.D6)
            {
                int i = e.Key - Key.D1;
                if (i < D.Scenes.Count)
                {
                    cbScene.SelectedIndex = i;
                    e.Handled = true;
                }
                return;
            }

            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;

            switch (e.Key)
            {
                case Key.Space: VideoBus.Instance.Take(); e.Handled = true; return;
                case Key.OemBackslash: btnStopAll_Click(sender, e); e.Handled = true; return;
                case Key.P: AudioEngine.Instance.TogglePause(); e.Handled = true; return;
                case Key.PageUp: SwitchPage(-1); e.Handled = true; return;
                case Key.PageDown: SwitchPage(1); e.Handled = true; return;
                case Key.Home: SwitchScene(-1); e.Handled = true; return;
                case Key.End: SwitchScene(1); e.Handled = true; return;
                case Key.F1: btnHelp_Click(sender, e); e.Handled = true; return;
                case Key.F2: ToggleOutput(); e.Handled = true; return;
                case Key.F3: VideoBus.Instance.Blackout(); e.Handled = true; return;
                case Key.F4: btnAudition_Click(sender, e); e.Handled = true; return;
                case Key.F5: btnSave_Click(sender, e); e.Handled = true; return;
                case Key.F6: btnWarmup_Click(sender, e); e.Handled = true; return;
                case Key.F8: btnLottery_Click(sender, e); e.Handled = true; return;
                case Key.F9: btnShowMode_Click(sender, e); e.Handled = true; return;
                case Key.Left: MoveCursor(-1, 0); e.Handled = true; return;
                case Key.Right: MoveCursor(1, 0); e.Handled = true; return;
                case Key.Up: MoveCursor(0, -1); e.Handled = true; return;
                case Key.Down: MoveCursor(0, 1); e.Handled = true; return;
                case Key.Enter:
                    if (_selectedSlot >= 0) TriggerCue(CurrentPage?.Get(_selectedSlot), true);
                    e.Handled = true; return;
            }

            var cue = HotkeyHelper.FindByKey(CurrentPage, e.Key, mods, D.BroadcastHotkeys);
            if (cue != null)
            {
                for (int i = 0; i < 24; i++)
                    if (ReferenceEquals(CurrentPage.Get(i), cue)) { _selectedSlot = i; break; }
                TriggerCue(cue, false);
                e.Handled = true;
            }
        }

        private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if ((e.Key == Key.LeftShift || e.Key == Key.RightShift) && _shiftDown)
            {
                _shiftDown = false;
                if (tglDuck.IsChecked != true) SetDuck(false);
                e.Handled = true;
            }
        }

        private void MoveCursor(int dx, int dy)
        {
            if (_selectedSlot < 0) _selectedSlot = 0;
            else
            {
                int col = (_selectedSlot % 6 + dx + 6) % 6;
                int row = (_selectedSlot / 6 + dy + 4) % 4;
                _selectedSlot = row * 6 + col;
            }
            RenderCueGrid();
        }

        private void SwitchPage(int delta)
        {
            var scene = CurrentScene;
            if (scene == null || scene.PageIds.Count == 0) return;
            int idx = scene.PageIds.IndexOf(D.ActivePageId);
            idx = (idx + delta + scene.PageIds.Count) % scene.PageIds.Count;
            D.ActivePageId = scene.PageIds[idx];
            FillPageTabs();
            RenderCueGrid();
            MarkDirty();
            UpdateStatus("页面 → " + CurrentPage?.Name);
        }

        private void SwitchScene(int delta)
        {
            int idx = cbScene.SelectedIndex + delta;
            if (idx < 0) idx = D.Scenes.Count - 1;
            if (idx >= D.Scenes.Count) idx = 0;
            cbScene.SelectedIndex = idx;
        }

        private void UpdateStatus(string text) => lblStatus.Text = text;
        #endregion
    }
}
