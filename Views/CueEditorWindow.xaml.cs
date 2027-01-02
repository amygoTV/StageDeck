using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    public partial class CueEditorWindow : Window
    {
        private static readonly string[] MediaExt =
        {
            ".mp4",".mkv",".mov",".avi",".webm",".wmv",".m4v",".ts",
            ".png",".jpg",".jpeg",".bmp",".gif",".webp",
            ".mp3",".wav",".flac",".m4a",".aac",".ogg",".wma",
            ".ppt",".pptx",".ppsx",".exe"
        };

        public CueItem Result { get; private set; }
        private readonly int _slot;

        public CueEditorWindow(CueItem source, int slot, bool broadcast)
        {
            InitializeComponent();
            _slot = slot;
            cbType.ItemsSource = new List<string> { "视频", "图片", "音乐", "音效", "纯色", "联动" };
            cbAction.ItemsSource = new List<string>
            {
                "媒体播放/上屏", "启动/激活程序", "激活窗口", "发送按键",
                "音乐播放器控制", "打开并放映PPT", "PPT翻页/控制", "窗口画面投屏", "年会抽奖系统控制"
            };
            cbType.SelectedIndex = (int)source.Type;
            cbAction.SelectedIndex = (int)source.Action;

            cbStretch.ItemsSource = new List<string> { "适应（等比 · 可能留黑边）", "填充（等比裁剪铺满）", "拉伸（满屏 · 可能变形）" };
            cbStretch.SelectedIndex = source.Stretch == "Fill" ? 2 : source.Stretch == "UniformToFill" ? 1 : 0;
            sldScreenVol.Value = Math.Max(0, Math.Min(100, source.ScreenVolume));
            lblScreenVol.Text = ((int)sldScreenVol.Value) + "%";
            pnlDisplay.Visibility = source.Type == CueType.Video || source.Type == CueType.Image
                ? Visibility.Visible : Visibility.Collapsed;
            pnlLinkage.Visibility = source.Type == CueType.Audio || source.Type == CueType.Sfx
                ? Visibility.Visible : Visibility.Collapsed;
            tbLinkImage.Text = source.LinkImagePath ?? "";
            tbLinkPptPage.Text = source.LinkPptPage.ToString();
            // 联动三选一：有联动图 → 联动图片；仅页码 → 联动 PPT；都没有 → 不联动
            if (!string.IsNullOrWhiteSpace(source.LinkImagePath)) rbLinkImage.IsChecked = true;
            else if (source.LinkPptPage > 0) rbLinkPpt.IsChecked = true;
            else rbLinkNone.IsChecked = true;

            tbTitle.Text = source.Title;
            tbFile.Text = source.FilePath ?? "";
            tbColor.Text = source.ColorHex ?? "#000000";
            sldVolume.Value = source.Volume;
            tbFadeIn.Text = source.FadeInMs.ToString();
            tbFadeOut.Text = source.FadeOutMs.ToString();
            tbOffset.Text = source.StartOffsetMs.ToString();
            chkLoop.IsChecked = source.Loop;
            chkLocked.IsChecked = source.Locked;
            chkHighlight.IsChecked = source.Highlight;
            tbHotKey.Text = source.HotKey ?? "";
            tbNote.Text = source.Note ?? "";
            tbTarget.Text = source.ActionTarget ?? "";
            tbParam.Text = source.ActionParam ?? "";
            lblBroadcast.Text = "广播快捷键：" + (BroadcastKeys.At(slot) ?? "无") + "（自定义热键优先）";
        }

        private void cbType_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (cbType == null || cbAction == null) return;
            if (cbType.SelectedIndex == 5 && cbAction.SelectedIndex == 0) cbAction.SelectedIndex = 1;
            if (pnlDisplay != null)
                pnlDisplay.Visibility = cbType.SelectedIndex == 0 || cbType.SelectedIndex == 1
                    ? Visibility.Visible : Visibility.Collapsed;
            if (pnlLinkage != null)
                pnlLinkage.Visibility = cbType.SelectedIndex == 2 || cbType.SelectedIndex == 3
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        private void sldScreenVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (lblScreenVol != null) lblScreenVol.Text = ((int)sldScreenVol.Value) + "%";
        }

        private void btnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择媒体 / PPT / 程序",
                Filter = "全部支持|" + string.Join(";", MediaExt) + "|所有文件|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                tbFile.Text = dlg.FileName;
                if (string.IsNullOrWhiteSpace(tbTitle.Text))
                    tbTitle.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                var ext = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant();
                if (cbType.SelectedIndex == 5)
                {
                    if (ext == ".ppt" || ext == ".pptx" || ext == ".ppsx") cbAction.SelectedIndex = (int)CueAction.PptOpen;
                    else if (ext == ".exe") cbAction.SelectedIndex = (int)CueAction.LaunchApp;
                }
                else if (new[] { ".mp4",".mkv",".mov",".avi",".webm",".wmv",".m4v",".ts" }.Contains(ext))
                    cbType.SelectedIndex = (int)CueType.Video;
                else if (new[] { ".png",".jpg",".jpeg",".bmp",".gif",".webp" }.Contains(ext))
                    cbType.SelectedIndex = (int)CueType.Image;
                else if (cbType.SelectedIndex < 2)
                    cbType.SelectedIndex = (int)CueType.Audio;
            }
        }

        private void btnBrowseLinkImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择联动图片",
                Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff|所有文件|*.*"
            };
            if (dlg.ShowDialog() == true) tbLinkImage.Text = dlg.FileName;
        }

        private void btnClearLinkImage_Click(object sender, RoutedEventArgs e) => tbLinkImage.Text = "";

        private void btnPickColor_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.ColorDialog();
            try
            {
                dlg.Color = (System.Drawing.Color)new System.Drawing.ColorConverter().ConvertFromString(tbColor.Text);
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    tbColor.Text = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            }
            catch { tbColor.Text = "#000000"; }
        }

        private CueItem Build()
        {
            int.TryParse(tbFadeIn.Text, out int fi);
            int.TryParse(tbFadeOut.Text, out int fo);
            int.TryParse(tbOffset.Text, out int off);
            var action = (CueAction)cbAction.SelectedIndex;
            return new CueItem
            {
                Title = string.IsNullOrWhiteSpace(tbTitle.Text) ? "未命名按钮" : tbTitle.Text.Trim(),
                Type = (CueType)cbType.SelectedIndex,
                Action = action,
                FilePath = tbFile.Text.Trim(),
                ColorHex = tbColor.Text.Trim(),
                Volume = (int)sldVolume.Value,
                FadeInMs = Math.Max(0, Math.Min(5000, fi)),
                FadeOutMs = Math.Max(0, Math.Min(5000, fo)),
                StartOffsetMs = Math.Max(0, Math.Min(60000, off)),
                Loop = chkLoop.IsChecked == true,
                Locked = chkLocked.IsChecked == true,
                Highlight = chkHighlight.IsChecked == true,
                HotKey = tbHotKey.Text.Trim().ToUpperInvariant(),
                Note = tbNote.Text.Trim(),
                Stretch = new[] { "Uniform", "UniformToFill", "Fill" }[Math.Max(0, Math.Min(2, cbStretch.SelectedIndex))],
                ScreenVolume = (int)sldScreenVol.Value,
                ActionTarget = tbTarget.Text.Trim(),
                ActionParam = tbParam.Text.Trim(),
                LinkImagePath = rbLinkImage.IsChecked == true ? tbLinkImage.Text.Trim() : "",
                LinkPptPage = rbLinkPpt.IsChecked == true
                    ? Math.Max(0, Math.Min(500, int.TryParse(tbLinkPptPage.Text, out int lp) ? lp : 0))
                    : 0
            };
        }

        private void btnTest_Click(object sender, RoutedEventArgs e)
        {
            var cue = Build();
            if (cue.Action != CueAction.Media || cue.Type == CueType.External)
                MessageBox.Show(ExternalLinkService.Instance.Execute(cue, WorkspaceStore.Instance.Data));
            else if (cue.Type == CueType.Audio || cue.Type == CueType.Sfx)
                AudioEngine.Instance.Trigger(cue);
            else
                VideoBus.Instance.SetPreview(cue);
        }

        private void btnOk_Click(object sender, RoutedEventArgs e)
        {
            var cue = Build();
            if (cue.Action == CueAction.Media && (cue.Type == CueType.Video || cue.Type == CueType.Image ||
                cue.Type == CueType.Audio || cue.Type == CueType.Sfx) &&
                (string.IsNullOrWhiteSpace(cue.FilePath) || !System.IO.File.Exists(cue.FilePath)))
            {
                if (MessageBox.Show("媒体文件尚未设置或不存在，仍要保存按钮吗？", "确认",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            }
            Result = cue;
            DialogResult = true;
            Close();
        }

        private void btnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
