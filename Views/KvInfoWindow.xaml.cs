using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>主 KV 单位信息配置窗：主办 / 协办 / 承办 / 自定义，逐条独立设置文字、位置、字号、颜色</summary>
    public partial class KvInfoWindow : Window
    {
        private readonly Action _onChanged;
        private readonly Action _onPreview;
        private static WorkspaceData D => WorkspaceStore.Instance.Data;

        public KvInfoWindow(Action onChanged, Action onPreview = null)
        {
            InitializeComponent();
            _onChanged = onChanged;
            _onPreview = onPreview;
            chkOnlyMaster.IsChecked = D.KvInfoOnlyOnMaster;
            Rebuild();
        }

        private void Notify() => _onChanged?.Invoke();
        private void btnPreview_Click(object sender, RoutedEventArgs e) => _onPreview?.Invoke();

        private static Color ParseHex(string hex)
        {
            try
            {
                return string.IsNullOrWhiteSpace(hex)
                    ? Colors.White : (Color)ColorConverter.ConvertFromString(hex.Trim());
            }
            catch { return Colors.White; }
        }

        private TextBlock Cap(string text, double marginLeft = 0)
            => new TextBlock
            {
                Text = text,
                Foreground = ThemeService.Instance.GetBrush("TextSecondary"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(marginLeft, 0, 4, 0)
            };

        private TextBox NumBox(string value, double width, Action<double> onValue, double min, double max)
        {
            var tb = new TextBox
            {
                Text = value,
                Style = (Style)FindResource("DarkTextBox"),
                Width = width,
                Margin = new Thickness(0, 0, 6, 0)
            };
            tb.TextChanged += (s, e) =>
            {
                if (double.TryParse(tb.Text, out double v))
                    onValue(Math.Max(min, Math.Min(max, v)));
            };
            return tb;
        }

        private void Rebuild()
        {
            itemList.Children.Clear();
            if (D.KvInfos == null) D.KvInfos = KvInfoItem.Defaults();
            var items = D.KvInfos;

            for (int idx = 0; idx < items.Count; idx++)
            {
                var it = items[idx];
                int i = idx;
                var card = new Border
                {
                    Background = ThemeService.Instance.GetBrush("BgCard"),
                    BorderBrush = ThemeService.Instance.GetBrush("Border"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var sp = new StackPanel();

                // 第一行：启用 / 名称标签 / 加粗 / 删除
                var r1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                var chk = new CheckBox
                {
                    Content = "启用",
                    IsChecked = it.Enabled,
                    Foreground = ThemeService.Instance.GetBrush("TextPrimary"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                chk.Checked += (s, e) => { it.Enabled = true; Notify(); };
                chk.Unchecked += (s, e) => { it.Enabled = false; Notify(); };
                r1.Children.Add(chk);

                var tbLabel = new TextBox
                {
                    Text = it.Label,
                    Style = (Style)FindResource("DarkTextBox"),
                    Width = 150,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                tbLabel.TextChanged += (s, e) => { it.Label = tbLabel.Text; Notify(); };
                r1.Children.Add(tbLabel);
                r1.Children.Add(Cap("（名称仅用于识别）", 4));

                var chkBold = new CheckBox
                {
                    Content = "加粗",
                    IsChecked = it.Bold,
                    Foreground = ThemeService.Instance.GetBrush("TextPrimary"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0)
                };
                chkBold.Checked += (s, e) => { it.Bold = true; Notify(); };
                chkBold.Unchecked += (s, e) => { it.Bold = false; Notify(); };
                r1.Children.Add(chkBold);

                var btnDel = new Button
                {
                    Content = "删除",
                    Style = (Style)FindResource("ToolButton"),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(12, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                btnDel.Click += (s, e) => { D.KvInfos.RemoveAt(i); Rebuild(); Notify(); };
                r1.Children.Add(btnDel);
                sp.Children.Add(r1);

                // 第二行：显示文字内容
                var tbText = new TextBox
                {
                    Text = it.Text,
                    Style = (Style)FindResource("DarkTextBox"),
                    ToolTip = "留空则不显示这一条",
                    Margin = new Thickness(0, 0, 0, 6)
                };
                tbText.TextChanged += (s, e) => { it.Text = tbText.Text; Notify(); };
                sp.Children.Add(tbText);

                // 第三行：X% / Y% 位置、字号、文字颜色
                var r3 = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                r3.Children.Add(Cap("横向位置 X%"));
                r3.Children.Add(NumBox(it.X.ToString("0.#"), 54, v => { it.X = v; Notify(); }, 0, 100));
                r3.Children.Add(Cap("纵向位置 Y%", 8));
                r3.Children.Add(NumBox(it.Y.ToString("0.#"), 54, v => { it.Y = v; Notify(); }, 0, 100));
                r3.Children.Add(Cap("字号", 8));
                r3.Children.Add(NumBox(it.FontSize.ToString(), 54, v => { it.FontSize = (int)Math.Round(v); Notify(); }, 12, 120));
                r3.Children.Add(Cap("颜色", 8));

                var btnColor = new Button
                {
                    Width = 36,
                    Height = 24,
                    Padding = new Thickness(0),
                    Style = (Style)FindResource("ToolButton"),
                    Background = new SolidColorBrush(ParseHex(it.Color)),
                    ToolTip = "点击选择文字颜色"
                };
                btnColor.Click += (s, e) =>
                {
                    var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true };
                    try { dlg.Color = System.Drawing.ColorTranslator.FromHtml(it.Color); }
                    catch { }
                    if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    string hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                    it.Color = hex;
                    btnColor.Background = new SolidColorBrush(ParseHex(hex));
                    Notify();
                };
                r3.Children.Add(btnColor);
                r3.Children.Add(Cap(it.Color, 4));
                sp.Children.Add(r3);

                card.Child = sp;
                itemList.Children.Add(card);
            }
        }

        private void chkOnlyMaster_Changed(object sender, RoutedEventArgs e)
        {
            D.KvInfoOnlyOnMaster = chkOnlyMaster.IsChecked == true;
            Notify();
        }

        private void btnAdd_Click(object sender, RoutedEventArgs e)
        {
            var it = new KvInfoItem
            {
                Label = "自定义信息",
                Text = "",
                Y = Math.Max(10, Math.Min(95, 70 + D.KvInfos.Count * 5)),
                FontSize = 26,
                Color = "#FFFFFF"
            };
            D.KvInfos.Add(it);
            Rebuild();
            Notify();
        }

        private void btnReset_Click(object sender, RoutedEventArgs e)
        {
            D.KvInfos = KvInfoItem.Defaults();
            Rebuild();
            Notify();
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
