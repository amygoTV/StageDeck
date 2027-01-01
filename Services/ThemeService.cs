using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using StarStage.Models;

namespace StarStage.Services
{
    /// <summary>按使用场景整体切换界面语义色板；所有控件使用 DynamicResource，切换即时生效</summary>
    public sealed class ThemeService
    {
        public static ThemeService Instance { get; } = new ThemeService();

        public event EventHandler ThemeChanged;

        public string CurrentKey { get; private set; } = "gala";

        private static readonly string[] ColorKeys =
        {
            "BgRoot","BgHeader","BgPanel","BgCard","BgCardAlt","BgInput",
            "Accent","AccentDark","AccentSoft","OnAccent",
            "TextPrimary","TextSecondary","TextMuted","Border","BorderStrong",
            "ProgramColor","PreviewColor","PlayingColor","DangerColor",
            "CueVideo","CueImage","CueAudio","CueSfx","CueColor","MonitorBg"
        };

        public IReadOnlyList<ThemeDefinition> Themes { get; } = BuildThemes();

        public ThemeDefinition Get(string key)
        {
            foreach (var t in Themes) if (t.Key == key) return t;
            return Themes[0];
        }

        public void Apply(string key, string customAccentHex = null)
        {
            var theme = Get(key);
            CurrentKey = theme.Key;
            var palette = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in theme.Colors)
                if (Array.IndexOf(ColorKeys, kv.Key) >= 0 && TryParse(kv.Value, out var c))
                    palette[kv.Key] = c;

            if (!string.IsNullOrWhiteSpace(customAccentHex) && TryParse(customAccentHex, out var accent))
            {
                palette["Accent"] = accent;
                palette["AccentDark"] = Shade(accent, 0.72);
                palette["AccentSoft"] = Blend(palette["BgCard"], accent, 0.32);
                palette["BorderStrong"] = Blend(palette["Border"], accent, 0.55);
                palette["OnAccent"] = Luminance(accent) > 0.55 ? Color.FromRgb(22, 22, 26) : Colors.White;
            }

            var res = Application.Current?.Resources;
            if (res != null)
            {
                foreach (var k in ColorKeys)
                {
                    if (!palette.TryGetValue(k, out var color)) continue;
                    var brush = new SolidColorBrush(color);
                    brush.Freeze();
                    res[k] = brush;
                }
            }
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        public Color GetColor(string key)
        {
            if (Application.Current?.Resources[key] is SolidColorBrush b) return b.Color;
            return Colors.White;
        }

        public Brush GetBrush(string key)
            => Application.Current?.Resources[key] as Brush ?? Brushes.White;

        private static bool TryParse(string hex, out Color color)
        {
            try { color = (Color)ColorConverter.ConvertFromString(hex); return true; }
            catch { color = Colors.White; return false; }
        }

        private static Color Shade(Color c, double factor)
            => Color.FromRgb((byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor));

        private static Color Blend(Color a, Color b, double t)
            => Color.FromRgb(
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));

        private static double Luminance(Color c)
            => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

        private static Dictionary<string, string> P(
            string bgRoot, string bgHeader, string bgPanel, string bgCard, string bgCardAlt, string bgInput,
            string accent, string accentDark, string accentSoft, string onAccent,
            string text1, string text2, string text3, string border, string borderStrong,
            string program, string preview, string playing, string danger,
            string cueVideo, string cueImage, string cueAudio, string cueSfx, string cueColor, string monitorBg)
        {
            return new Dictionary<string, string>
            {
                ["BgRoot"] = bgRoot, ["BgHeader"] = bgHeader, ["BgPanel"] = bgPanel,
                ["BgCard"] = bgCard, ["BgCardAlt"] = bgCardAlt, ["BgInput"] = bgInput,
                ["Accent"] = accent, ["AccentDark"] = accentDark, ["AccentSoft"] = accentSoft,
                ["OnAccent"] = onAccent,
                ["TextPrimary"] = text1, ["TextSecondary"] = text2, ["TextMuted"] = text3,
                ["Border"] = border, ["BorderStrong"] = borderStrong,
                ["ProgramColor"] = program, ["PreviewColor"] = preview,
                ["PlayingColor"] = playing, ["DangerColor"] = danger,
                ["CueVideo"] = cueVideo, ["CueImage"] = cueImage, ["CueAudio"] = cueAudio,
                ["CueSfx"] = cueSfx, ["CueColor"] = cueColor, ["MonitorBg"] = monitorBg
            };
        }

        private static List<ThemeDefinition> BuildThemes()
        {
            return new List<ThemeDefinition>
            {
                new ThemeDefinition
                {
                    Key = "gala", Name = "年会庆典", Scenario = "红金喜庆 · 年会/春节/团建",
                    Colors = P("#14090C","#520610","#230D12","#2E1218","#3B1820","#190A0E",
                        "#F0B24C","#C58227","#62381A","#2A080B",
                        "#FFF3DF","#E9C3A5","#A67D6A","#653035","#C88B45",
                        "#F05A4F","#4DA6FF","#3AD79B","#F05265",
                        "#4DA6FF","#B388FF","#3AD79B","#FFB74D","#90A4AE","#050507")
                },
                new ThemeDefinition
                {
                    Key = "sports", Name = "体育赛事", Scenario = "赛场深蓝 · 荧光青橙",
                    Colors = P("#06101C","#0A2542","#0B1C30","#12263E","#1A3552","#071629",
                        "#00D4C8","#00A79E","#0B4A4A","#032326",
                        "#EAF7FF","#A9D5EA","#6C96AC","#1F4566","#00D4C8",
                        "#FF6B35","#00B4FF","#3BE38B","#FF4D6D",
                        "#00B4FF","#9B8CFF","#3BE38B","#FF9F43","#8FA8BC","#020812")
                },
                new ThemeDefinition
                {
                    Key = "conference", Name = "商务发布", Scenario = "石墨科技蓝 · 峰会/发布会",
                    Colors = P("#0E131A","#162436","#131B26","#1B2635","#243246","#0B1017",
                        "#4A9EFF","#2D78CC","#1C3A5E","#061224",
                        "#EEF4FB","#B9CCE0","#7B93AB","#2C3E55","#4A9EFF",
                        "#F56C6C","#4A9EFF","#3BD69E","#F05265",
                        "#4A9EFF","#A58CFF","#3BD69E","#FFB454","#94A3B8","#04070B")
                },
                new ThemeDefinition
                {
                    Key = "stage", Name = "演出舞台", Scenario = "暗紫品红 · 演唱会/晚会",
                    Colors = P("#120819","#2B0D3D","#1B0D29","#271439","#351D4A","#10071A",
                        "#F048A8","#BC2C80","#5B1D4B","#2B061D",
                        "#FCEEFF","#D9B6EA","#9C7BB0","#4B2A63","#F048A8",
                        "#FF5D8F","#7C9CFF","#42E3B5","#FF4D6D",
                        "#7C9CFF","#C38BFF","#42E3B5","#FFAE5C","#A69AB8","#05030A")
                },
                new ThemeDefinition
                {
                    Key = "awards", Name = "颁奖盛典", Scenario = "黑金典雅 · 颁奖/答谢",
                    Colors = P("#0B0B0D","#171612","#141311","#1E1C18","#292620","#0D0C0B",
                        "#E5C77E","#B8974A","#4A3F25","#1A1508",
                        "#FBF6E9","#D9CEB4","#968A70","#3E392B","#D9BE78",
                        "#E86A58","#6FA8DC","#3ECF9A","#E05260",
                        "#6FA8DC","#B897E0","#3ECF9A","#E5C77E","#9AA0A6","#040404")
                },
                new ThemeDefinition
                {
                    Key = "rehearsal", Name = "日间排练", Scenario = "浅色高对比 · 白天调试/排练",
                    Colors = P("#EBF0F5","#FFFFFF","#E2E9F0","#F7F9FC","#EDF3F9","#FFFFFF",
                        "#1B7FD4","#1262A8","#D3E6F8","#FFFFFF",
                        "#172534","#3A5066","#6A8096","#C3D2E0","#1B7FD4",
                        "#E5534B","#1B7FD4","#18A56B","#D93F54",
                        "#1B7FD4","#7B5CD6","#18A56B","#D9822B","#6B7C8C","#101820")
                }
            };
        }
    }
}
