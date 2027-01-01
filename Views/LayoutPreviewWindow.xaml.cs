using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using StarStage.Models;
using StarStage.Services;

namespace StarStage.Views
{
    /// <summary>字幕与主 KV 单位信息的实时画面预览（按 16:9 大屏比例缩放，编辑即刷新）</summary>
    public partial class LayoutPreviewWindow : Window
    {
        private static WorkspaceData D => WorkspaceStore.Instance.Data;
        private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

        public LayoutPreviewWindow()
        {
            InitializeComponent();
            Refresh();
        }

        public void Refresh()
        {
            double W = canvasRoot.Width, H = canvasRoot.Height;
            if (double.IsNaN(W) || double.IsNaN(H) || double.IsInfinity(W) || double.IsInfinity(H) ||
                W < 100 || H < 100) return;
            double s = W / 1920.0; // 预览 960×540 = 1920×1080 的 0.5 倍
            DrawBackdrop();
            DrawGrid(W, H);
            DrawKvInfos(W, H, s);
            DrawCaptions(W, H, s);
        }

        private static double ClampPct(double v) => Math.Max(0, Math.Min(100, v));
        private static int ClampFont(int v) => Math.Max(12, Math.Min(120, v));

        private static Color ParseColor(string hex, Color fallback)
        {
            try
            {
                return string.IsNullOrWhiteSpace(hex)
                    ? fallback : (Color)ColorConverter.ConvertFromString(hex.Trim());
            }
            catch { return fallback; }
        }

        private static Color WithAlpha(Color rgb, int opacity)
        {
            byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(opacity / 100.0 * 255)));
            return Color.FromArgb(a, rgb.R, rgb.G, rgb.B);
        }

        private static DropShadowEffect Shadow()
        {
            var sh = new DropShadowEffect
            {
                BlurRadius = 3, ShadowDepth = 1, Direction = 270, Opacity = 0.85, Color = Colors.Black
            };
            sh.Freeze();
            return sh;
        }

        private static BitmapImage LoadResourceImage(string key)
        {
            try
            {
                var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Resources/standby/{key}.png"));
                if (info == null)
                    info = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/standby/gala.png"));
                if (info == null) return null;
                using (var ms = new MemoryStream())
                {
                    info.Stream.CopyTo(ms);
                    ms.Position = 0;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
            }
            catch { return null; }
        }

        private static BitmapImage LoadFileImage(string path)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(path);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        private void DrawBackdrop()
        {
            backdrop.Source = null;
            string tag = (cbBackdrop.SelectedItem as ComboBoxItem)?.Tag as string ?? "master";
            if (tag == "black") return;
            string theme = string.IsNullOrWhiteSpace(D.ThemeKey) ? "gala" : D.ThemeKey;
            if (tag == "master")
            {
                string p = D.MasterVideoPath;
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p) &&
                    Array.IndexOf(ImageExts, System.IO.Path.GetExtension(p).ToLowerInvariant()) >= 0)
                {
                    backdrop.Source = LoadFileImage(p) ?? LoadResourceImage(theme);
                    return;
                }
            }
            backdrop.Source = LoadResourceImage(theme);
        }

        private void DrawGrid(double W, double H)
        {
            gridHost.Children.Clear();
            if (chkGrid.IsChecked != true) return;
            for (int i = 1; i <= 3; i++)
            {
                bool mid = i == 2;
                var brush = new SolidColorBrush(mid
                    ? Color.FromArgb(150, 255, 215, 0)
                    : Color.FromArgb(75, 255, 255, 255));
                double x = W * i / 4.0, y = H * i / 4.0;
                var vl = new Line { X1 = x, Y1 = 0, X2 = x, Y2 = H, Stroke = brush, StrokeThickness = mid ? 1.2 : 0.7 };
                var hl = new Line { X1 = 0, Y1 = y, X2 = W, Y2 = y, Stroke = brush, StrokeThickness = mid ? 1.2 : 0.7 };
                vl.StrokeDashArray = new DoubleCollection { 4, 3 };
                hl.StrokeDashArray = new DoubleCollection { 4, 3 };
                gridHost.Children.Add(vl);
                gridHost.Children.Add(hl);
            }
            var label = new TextBlock
            {
                Text = "50% / 50%",
                Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 215, 0)),
                FontSize = 10
            };
            Canvas.SetLeft(label, W / 2 + 4);
            Canvas.SetTop(label, H / 2 + 3);
            gridHost.Children.Add(label);
        }

        private void DrawKvInfos(double W, double H, double s)
        {
            kvHost.Children.Clear();
            if (D.KvInfos == null) return;
            foreach (var it in D.KvInfos)
            {
                if (it == null || !it.Enabled || string.IsNullOrWhiteSpace(it.Text)) continue;
                var tb = new TextBlock
                {
                    Text = it.Text,
                    FontSize = Math.Max(6, ClampFont(it.FontSize) * s),
                    FontWeight = it.Bold ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(ParseColor(it.Color, Colors.White)),
                    TextAlignment = TextAlignment.Center
                };
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double tw = tb.DesiredSize.Width, th = tb.DesiredSize.Height;
                double cx = W * ClampPct(it.X) / 100.0, cy = H * ClampPct(it.Y) / 100.0;
                Canvas.SetLeft(tb, Math.Max(0, Math.Min(Math.Max(0, W - tw), cx - tw / 2)));
                Canvas.SetTop(tb, Math.Max(0, Math.Min(Math.Max(0, H - th), cy - th / 2)));
                kvHost.Children.Add(tb);
            }
        }

        private void DrawCaptions(double W, double H, double s)
        {
            captionHost.Children.Clear();
            bool ovOn = D.ShowOverlay && !string.IsNullOrWhiteSpace(D.OverlayText);
            bool tkOn = D.ShowTicker && !string.IsNullOrWhiteSpace(D.TickerText);

            Border ovBar = null;
            double ovH = 0;
            if (ovOn)
            {
                var tb = new TextBlock
                {
                    Text = D.OverlayText,
                    FontSize = Math.Max(6, ClampFont(D.OverlayFontSize) * s),
                    Foreground = new SolidColorBrush(ParseColor(D.OverlayColor, Colors.White)),
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center
                };
                ovBar = new Border
                {
                    Width = W,
                    Background = new SolidColorBrush(WithAlpha(ParseColor(D.OverlayBgColor, Colors.Black), D.OverlayBgOpacity)),
                    BorderBrush = ThemeService.Instance.GetBrush("Accent"),
                    BorderThickness = new Thickness(0, Math.Max(1, 2 * s), 0, 0),
                    Padding = new Thickness(32 * s, 14 * s, 32 * s, 14 * s),
                    Child = tb
                };
                ovBar.Measure(new Size(W, double.PositiveInfinity));
                ovH = ovBar.DesiredSize.Height;
            }

            double tkH = tkOn ? Math.Max(46, Math.Ceiling(ClampFont(D.TickerFontSize) * 1.6)) * s : 0;
            if (tkOn)
            {
                var tb = new TextBlock
                {
                    Text = D.TickerText,
                    FontSize = Math.Max(6, ClampFont(D.TickerFontSize) * s),
                    Foreground = new SolidColorBrush(ParseColor(D.TickerColor, Colors.White)),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(10 * s, 0, 10 * s, 0)
                };
                var bar = new Border
                {
                    Width = W,
                    Height = tkH,
                    Background = new SolidColorBrush(WithAlpha(ParseColor(D.TickerBgColor, Colors.Black), D.TickerBgOpacity)),
                    Child = tb
                };
                double ty = (H - tkH) * ClampPct(D.TickerPosition) / 100.0;
                Canvas.SetTop(bar, Math.Max(0, Math.Min(Math.Max(0, H - tkH), ty)));
                captionHost.Children.Add(bar);
            }

            if (ovOn)
            {
                double oy = (H - ovH) * ClampPct(D.OverlayPosition) / 100.0;
                if (tkOn && Math.Abs(D.OverlayPosition - D.TickerPosition) <= 8)
                    oy = Math.Max(0, oy - tkH);
                Canvas.SetTop(ovBar, Math.Max(0, Math.Min(Math.Max(0, H - ovH), oy)));
                captionHost.Children.Add(ovBar);
            }
        }

        private void chkGrid_Changed(object sender, RoutedEventArgs e) => Refresh();
        private void chkTopmost_Changed(object sender, RoutedEventArgs e) => Topmost = chkTopmost.IsChecked == true;
        private void cbBackdrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (backdrop == null) return; // XAML 加载期间事件可能早于字段赋值
            DrawBackdrop();
        }
        private void btnRefresh_Click(object sender, RoutedEventArgs e) => Refresh();
    }
}
