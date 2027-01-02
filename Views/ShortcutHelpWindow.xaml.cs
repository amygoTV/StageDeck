using System.Windows;
using System.Windows.Controls;
using StarStage.Services;

namespace StarStage.Views
{
    public partial class ShortcutHelpWindow : Window
    {
        public ShortcutHelpWindow()
        {
            InitializeComponent();
            foreach (var kv in HotkeyHelper.Help)
            {
                var row = new Border
                {
                    Background = ThemeService.Instance.GetBrush("BgCard"),
                    BorderBrush = ThemeService.Instance.GetBrush("Border"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(155) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(new TextBlock
                {
                    Text = kv.Key, FontWeight = FontWeights.Bold, FontSize = 12,
                    Foreground = ThemeService.Instance.GetBrush("Accent"), VerticalAlignment = VerticalAlignment.Center
                });
                var desc = new TextBlock
                {
                    Text = kv.Value, FontSize = 11.5,
                    Foreground = ThemeService.Instance.GetBrush("TextPrimary"), TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(desc, 1);
                grid.Children.Add(desc);
                row.Child = grid;
                helpList.Children.Add(row);
            }

            var tip = new Border
            {
                Background = ThemeService.Instance.GetBrush("AccentSoft"),
                BorderBrush = ThemeService.Instance.GetBrush("Accent"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 8, 0, 0)
            };
            tip.Child = new TextBlock
            {
                Text = "现场建议：\n1) 把「素材」目录中的视频/音乐直接拖到按钮格，或右键任意空槽导入；\n" +
                       "2) 单击视频=载入预览，空格切播；双击或 GO 直接上屏；\n" +
                       "3) 节目视频播放完成后会自动无缝切到「主素材」循环播放（设置中指定主素材文件，左栏也有手动按钮）；\n" +
                       "4) 音频/音效点一下播放、再点一下淡出停止，最多 5 路同时套播，按住 Shift 解说自动闪避；\n" +
                       "5) 顶部切换使用场景会自动切换整套主题配色；Ctrl+1–6 只换配色、Alt+1–6 换场景页面；\n" +
                       "6) 右侧「外部联动」可直接控制年会抽奖系统、系统音乐播放器与 PowerPoint，也可把 PPT/窗口画面投到大屏；\n" +
                       "7) F6 暖场模式=循环播放当前素材页素材（视频播完自动下一个、图片驻留设置秒数、音乐播完下一首，再按退出）；\n" +
                       "8) F9 演出模式=每个素材播完自动回主 KV，按热键或点素材再播下一个；F8 内置抽奖（彩带特效）；主界面右下角显示音乐播放进度；\n" +
                       "9) 待机图已内置宣传图（首次启动自动生成到 Data 目录），也可在设置中换成自己的图，左栏一键上屏。",
                FontSize = 11.5, Foreground = ThemeService.Instance.GetBrush("TextPrimary"), TextWrapping = TextWrapping.Wrap
            };
            helpList.Children.Add(tip);
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
