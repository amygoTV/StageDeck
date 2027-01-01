using System;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    public partial class SettingsWindow : Window
    {
        private static WorkspaceData D => WorkspaceStore.Instance.Data;
        private string _accent;

        public SettingsWindow()
        {
            InitializeComponent();
            _accent = D.CustomAccent;

            var themes = ThemeService.Instance.Themes;
            cbTheme.ItemsSource = themes.Select(t => t.Name).ToList();
            cbTheme.SelectedIndex = Math.Max(0, themes.ToList().FindIndex(t => t.Key == D.ThemeKey));
            tbAccent.Text = _accent ?? "";

            cbTransition.SelectedIndex = (int)D.Transition;
            tbTransitionMs.Text = D.TransitionMs.ToString();
            tbMaxMulti.Text = D.MaxMultiPlay.ToString();
            chkBroadcast.IsChecked = D.BroadcastHotkeys;

            sldMaster.Value = D.MasterVolume;
            sldMusic.Value = D.MusicVolume;
            sldSfx.Value = D.SfxVolume;
            sldVideo.Value = D.VideoVolume;
            sldDuck.Value = D.DuckLevel;
            sldDuckFade.Value = D.DuckFadeMs;
            UpdateLabels();

            tbLotteryExe.Text = D.LotteryExePath ?? "";
            tbLotteryMusicDir.Text = D.LotteryMusicDir ?? "";
            // 旧默认 F5/F6 与本程序热键冲突（F5 保存工程 / F6 暖场模式），统一迁移到 F10/F11
            if (D.LotteryStartKey == "F5") D.LotteryStartKey = "F10";
            if (D.LotteryStopKey == "F6") D.LotteryStopKey = "F11";
            tbStartKey.Text = D.LotteryStartKey ?? "F10";
            tbStopKey.Text = D.LotteryStopKey ?? "F11";
            tbPlayerExe.Text = D.PlayerExePath ?? "";
            tbPptPath.Text = D.DefaultPptPath ?? "";
            tbCaptureTitle.Text = D.CaptureTitleKeyword ?? "PowerPoint";
            tbMasterPath.Text = D.MasterVideoPath ?? "";
            chkMasterAuto.IsChecked = D.MasterAutoSwitch;
            chkExternalCapture.IsChecked = D.ExternalAppAutoCapture;
            tbStandbyPath.Text = D.StandbyImagePath ?? "";
            tbWarmupSec.Text = Math.Max(1, D.WarmupImageSeconds).ToString();
            chkSoftwareRender.IsChecked = D.SoftwareRender;
            chkAutoUpdate.IsChecked = D.AutoUpdateCheck;
            tbRemotePort.Text = D.RemotePort.ToString();
            lblRemoteAddr.Text = RemoteControlService.Instance.IsRunning
                ? "遥控中：" + RemoteControlService.Instance.AddressText : "";

            foreach (var sld in new[] { sldMaster, sldMusic, sldSfx, sldVideo, sldDuck, sldDuckFade })
                sld.ValueChanged += (s, ev) => UpdateLabels();
        }

        private void UpdateLabels()
        {
            lblMaster.Text = ((int)sldMaster.Value) + "%";
            lblMusic.Text = ((int)sldMusic.Value) + "%";
            lblSfx.Text = ((int)sldSfx.Value) + "%";
            lblVideo.Text = ((int)sldVideo.Value) + "%";
            lblDuck.Text = ((int)sldDuck.Value) + "%";
            lblDuckFade.Text = ((int)sldDuckFade.Value) + "ms";
        }

        private void btnOpenSoundSettings_Click(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
            catch
            {
                try { System.Diagnostics.Process.Start("control", "mmsys.cpl"); } catch { }
            }
        }

        private void cbTheme_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (cbTheme.SelectedIndex < 0) return;
            var t = ThemeService.Instance.Themes[cbTheme.SelectedIndex];
            lblThemeDesc.Text = t.Scenario;
            ThemeService.Instance.Apply(t.Key, _accent);
        }

        private void btnPickAccent_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.ColorDialog();
            try
            {
                dlg.Color = (System.Drawing.Color)new System.Drawing.ColorConverter().ConvertFromString(
                    string.IsNullOrWhiteSpace(_accent) ? "#4DA6FF" : _accent);
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _accent = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                    tbAccent.Text = _accent;
                    ThemeService.Instance.Apply(ThemeService.Instance.Themes[cbTheme.SelectedIndex].Key, _accent);
                }
            }
            catch { }
        }

        private void btnClearAccent_Click(object sender, RoutedEventArgs e)
        {
            _accent = "";
            tbAccent.Text = "";
            ThemeService.Instance.Apply(ThemeService.Instance.Themes[cbTheme.SelectedIndex].Key, null);
        }

        private void btnBrowseLottery_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "可执行文件|*.exe", Title = "选择年会抽奖系统主程序" };
            if (dlg.ShowDialog() == true) tbLotteryExe.Text = dlg.FileName;
        }

        private void btnBrowseMusicDir_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "选择年会抽奖系统备选音乐目录" };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) tbLotteryMusicDir.Text = dlg.SelectedPath;
        }

        private void btnBrowsePlayer_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "可执行文件|*.exe", Title = "选择音乐播放器" };
            if (dlg.ShowDialog() == true) tbPlayerExe.Text = dlg.FileName;
        }

        private void btnBrowsePpt_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "PowerPoint|*.pptx;*.ppt;*.ppsx;*.pps", Title = "选择默认 PPT" };
            if (dlg.ShowDialog() == true) tbPptPath.Text = dlg.FileName;
        }

        private void btnBrowseMaster_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "视频文件|*.mp4;*.wmv;*.mov;*.mkv;*.avi;*.m4v;*.ts;*.flv|图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff|所有文件|*.*",
                Title = "选择主素材（图片或视频，节目播完自动切到此素材）"
            };
            if (dlg.ShowDialog() == true) tbMasterPath.Text = dlg.FileName;
        }

        private void btnClearMaster_Click(object sender, RoutedEventArgs e) => tbMasterPath.Text = "";

        private void btnBrowseStandby_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff|所有文件|*.*",
                Title = "选择待机图（开场前 / 间隙显示的画面）"
            };
            if (dlg.ShowDialog() == true) tbStandbyPath.Text = dlg.FileName;
        }

        private void btnClearStandby_Click(object sender, RoutedEventArgs e) => tbStandbyPath.Text = "";

        private void btnToggleRemote_Click(object sender, RoutedEventArgs e)
        {
            var svc = RemoteControlService.Instance;
            if (svc.IsRunning)
            {
                svc.Stop();
                lblRemoteAddr.Text = "";
                ((System.Windows.Controls.Button)sender).Content = "启用遥控";
                UpdateStatus("手机遥控已停止");
            }
            else
            {
                if (!int.TryParse(tbRemotePort.Text, out int port)) port = 8866;
                svc.Start(port);
                lblRemoteAddr.Text = svc.IsRunning ? "遥控中：" + svc.AddressText : "启动失败（端口被占用？换一个端口）";
                ((System.Windows.Controls.Button)sender).Content = "停止遥控";
                UpdateStatus(svc.IsRunning ? "手机遥控已开启：" + svc.AddressText : "遥控启动失败");
            }
        }

        private async void btnCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            lblUpdateState.Text = "正在检查…";
            var r = await UpdateService.Instance.CheckAsync(false);
            lblUpdateState.Text = r;
        }

        private void UpdateStatus(string msg) => AppLog.Write("设置: " + msg);

        private void btnReset_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("确定恢复出厂工程？自定义按钮与页面将被清空。", "恢复默认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            WorkspaceStore.Instance.ResetToDefault();
            DialogResult = true;
            Close();
        }

        private void btnOk_Click(object sender, RoutedEventArgs e)
        {
            if (cbTheme.SelectedIndex >= 0)
                D.ThemeKey = ThemeService.Instance.Themes[cbTheme.SelectedIndex].Key;
            D.CustomAccent = _accent ?? "";
            D.Transition = (TransitionType)cbTransition.SelectedIndex;
            if (int.TryParse(tbTransitionMs.Text, out int ms)) D.TransitionMs = Math.Max(0, Math.Min(5000, ms));
            if (int.TryParse(tbMaxMulti.Text, out int max)) D.MaxMultiPlay = Math.Max(1, Math.Min(12, max));
            D.BroadcastHotkeys = chkBroadcast.IsChecked == true;
            D.MasterVolume = (int)sldMaster.Value;
            D.MusicVolume = (int)sldMusic.Value;
            D.VideoVolume = (int)sldVideo.Value;
            D.SfxVolume = (int)sldSfx.Value;
            D.DuckLevel = (int)sldDuck.Value;
            D.DuckFadeMs = (int)sldDuckFade.Value;
            D.LotteryExePath = tbLotteryExe.Text.Trim();
            D.LotteryMusicDir = tbLotteryMusicDir.Text.Trim();
            D.LotteryStartKey = tbStartKey.Text.Trim().ToUpperInvariant();
            D.LotteryStopKey = tbStopKey.Text.Trim().ToUpperInvariant();
            D.PlayerExePath = tbPlayerExe.Text.Trim();
            D.DefaultPptPath = tbPptPath.Text.Trim();
            D.CaptureTitleKeyword = tbCaptureTitle.Text.Trim();
            D.MasterVideoPath = tbMasterPath.Text.Trim();
            D.MasterAutoSwitch = chkMasterAuto.IsChecked == true;
            D.ExternalAppAutoCapture = chkExternalCapture.IsChecked == true;
            D.StandbyImagePath = tbStandbyPath.Text.Trim();
            if (int.TryParse(tbWarmupSec.Text, out int wsec)) D.WarmupImageSeconds = Math.Max(1, Math.Min(600, wsec));
            D.SoftwareRender = chkSoftwareRender.IsChecked == true;
            D.AutoUpdateCheck = chkAutoUpdate.IsChecked == true;
            if (int.TryParse(tbRemotePort.Text, out int port)) D.RemotePort = Math.Max(1024, Math.Min(65535, port));
            WorkspaceStore.Instance.Save();
            DialogResult = true;
            Close();
        }

        private void btnCancel_Click(object sender, RoutedEventArgs e)
        {
            ThemeService.Instance.Apply(D.ThemeKey, D.CustomAccent);
            DialogResult = false;
            Close();
        }
    }
}
