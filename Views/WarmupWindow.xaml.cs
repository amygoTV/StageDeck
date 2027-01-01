using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    public partial class WarmupWindow : Window
    {
        private static WorkspaceData D => WorkspaceStore.Instance.Data;

        public WarmupWindow()
        {
            InitializeComponent();
            Reload();
            WarmupService.Instance.StateChanged += OnWarmupStateChanged;
            Closed += (s, e) => WarmupService.Instance.StateChanged -= OnWarmupStateChanged;
            RefreshState();
        }

        private void Reload()
        {
            lstFiles.Items.Clear();
            foreach (var f in D.WarmupFiles ?? new List<string>())
                lstFiles.Items.Add(f);
            tbImageSec.Text = Math.Max(1, D.WarmupImageSeconds).ToString();
        }

        private void Save()
        {
            D.WarmupFiles = lstFiles.Items.Cast<string>().ToList();
            WorkspaceStore.Instance.Save();
        }

        private void RefreshState()
        {
            bool active = WarmupService.Instance.IsActive;
            btnToggle.Content = active ? "停止暖场" : "开始暖场";
            int n = lstFiles.Items.Count;
            lblState.Text = active
                ? $"暖场进行中：第 {WarmupService.Instance.CurrentIndex + 1}/{WarmupService.Instance.TotalCount} 个"
                : (n == 0 ? "列表为空：添加视频 / 图片后开始" : $"待开始 · 共 {n} 个素材（循环播放）");
        }

        private void OnWarmupStateChanged() => Dispatcher.BeginInvoke(RefreshState);

        private void btnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Multiselect = true,
                Title = "添加暖场素材（视频或图片）",
                Filter = "视频 / 图片|*.mp4;*.wmv;*.mov;*.mkv;*.avi;*.m4v;*.ts;*.flv;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|所有文件|*.*"
            };
            if (dlg.ShowDialog() != true) return;
            foreach (var f in dlg.FileNames) lstFiles.Items.Add(f);
            Save();
            RefreshState();
        }

        private void btnRemove_Click(object sender, RoutedEventArgs e)
        {
            var sel = lstFiles.SelectedItems.Cast<string>().ToList();
            foreach (var f in sel) lstFiles.Items.Remove(f);
            Save();
            RefreshState();
        }

        private void Move(int delta)
        {
            var idx = lstFiles.SelectedIndex;
            if (idx < 0 || idx + delta < 0 || idx + delta >= lstFiles.Items.Count) return;
            var item = lstFiles.Items[idx];
            var selList = lstFiles.SelectedItems.Cast<object>().ToList();
            lstFiles.Items.RemoveAt(idx);
            lstFiles.Items.Insert(idx + delta, item);
            lstFiles.SelectedIndex = idx + delta;
            Save();
        }

        private void btnUp_Click(object sender, RoutedEventArgs e) => Move(-1);
        private void btnDown_Click(object sender, RoutedEventArgs e) => Move(1);

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            if (lstFiles.Items.Count == 0) return;
            if (MessageBox.Show("确定清空暖场片列表？", "清空列表", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            lstFiles.Items.Clear();
            Save();
            RefreshState();
        }

        private void tbImageSec_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (int.TryParse(tbImageSec.Text, out int sec))
            {
                D.WarmupImageSeconds = Math.Max(1, Math.Min(600, sec));
                WorkspaceStore.Instance.Save();
            }
        }

        private void btnToggle_Click(object sender, RoutedEventArgs e)
        {
            if (WarmupService.Instance.IsActive) WarmupService.Instance.Stop();
            else WarmupService.Instance.Start();
            RefreshState();
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void lstFiles_DragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void lstFiles_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = ((string[])e.Data.GetData(DataFormats.FileDrop))
                .Where(f => File.Exists(f) &&
                    (f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".wmv", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".mov", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".avi", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                     f.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var f in files) lstFiles.Items.Add(f);
            if (files.Count > 0) { Save(); RefreshState(); }
            e.Handled = true;
        }
    }
}
