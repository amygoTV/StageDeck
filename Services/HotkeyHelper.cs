using System;
using System.Collections.Generic;
using System.Windows.Input;
using StarStage.Models;

namespace StarStage.Services
{
    public static class HotkeyHelper
    {
        /// <summary>把 WPF Key 转成单键名称（A-Z / 0-9 / F1-F12 等）</summary>
        public static string KeyName(Key key)
        {
            if (key >= Key.A && key <= Key.Z) return key.ToString();
            if (key >= Key.D0 && key <= Key.D9) return ((int)(key - Key.D0)).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return "N" + ((int)(key - Key.NumPad0));
            if (key >= Key.F1 && key <= Key.F12) return key.ToString();
            return "";
        }

        public static bool Matches(string assigned, Key key, ModifierKeys modifiers)
        {
            if (string.IsNullOrWhiteSpace(assigned)) return false;
            var parts = assigned.Split('+');
            string main = parts[parts.Length - 1].Trim().ToUpperInvariant();
            bool needCtrl = false, needAlt = false, needShift = false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var m = parts[i].Trim().ToUpperInvariant();
                if (m == "CTRL") needCtrl = true;
                else if (m == "ALT") needAlt = true;
                else if (m == "SHIFT") needShift = true;
            }
            if (((modifiers & ModifierKeys.Control) != 0) != needCtrl) return false;
            if (((modifiers & ModifierKeys.Alt) != 0) != needAlt) return false;
            if (((modifiers & ModifierKeys.Shift) != 0) != needShift) return false;
            return string.Equals(main, KeyName(key), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>当前页中按广播位置或自定义热键查找按钮</summary>
        public static CueItem FindByKey(BoardPage page, Key key, ModifierKeys modifiers, bool broadcast)
        {
            if (page == null) return null;
            string kn = KeyName(key);
            if (string.IsNullOrEmpty(kn)) return null;

            // 自定义热键优先（避免位置热键抢占）
            if (modifiers != ModifierKeys.None)
            {
                foreach (var cue in page.Slots)
                    if (cue != null && Matches(cue.HotKey, key, modifiers)) return cue;
                return null;
            }

            foreach (var cue in page.Slots)
                if (cue != null && Matches(cue.HotKey, key, ModifierKeys.None)) return cue;

            if (broadcast)
            {
                int index = Array.IndexOf(BroadcastKeys.Keys, kn);
                if (index >= 0 && index < page.SlotCount) return page.Get(index);
            }
            return null;
        }

        public static string HotkeyLabel(BoardPage page, int slot, bool broadcast, CueItem cue)
        {
            if (cue != null && !string.IsNullOrWhiteSpace(cue.HotKey)) return cue.HotKey;
            return broadcast ? BroadcastKeys.At(slot) : "";
        }

        public static readonly KeyValuePair<string, string>[] Help =
        {
            new("A–Y（按位置）", "触发当前页对应位置的按钮（广播快捷键，翻页不换键位）"),
            new("Space", "CUT 切播：把预览画面推上大屏节目输出"),
            new("\\", "淡出停止全部音频（再按一次立即停止）"),
            new("P", "暂停 / 继续全部音频"),
            new("按住 Shift", "语音闪避（解说）：背景音自动降音，松开恢复"),
            new("PgUp / PgDn", "上一页 / 下一页"),
            new("Home / End", "上一个 / 下一个使用场景"),
            new("方向键 + Enter", "移动选择光标并触发选中按钮"),
            new("F1", "打开快捷键帮助"),
            new("F2", "打开 / 关闭全屏大屏输出"),
            new("F3", "一键黑场"),
            new("F4", "切换到「选听页」"),
            new("F5", "立即保存工程"),
            new("F6", "暖场模式：循环播放当前素材页中的视频 / 图片 / 音乐（再按退出）"),
            new("F8", "内置抽奖面板（名单滚动抽取 + 彩带特效）"),
            new("F9", "演出模式：素材播完自动回主 KV，点素材/热键再播下一个"),
            new("Alt + 1–6", "快速切换使用场景（同时切换主题配色）"),
            new("Ctrl + 1–6", "只切换主题配色，不改变当前页面"),
            new("Ctrl + M / A / D", "多曲套播 / 自动连播 / 语音闪避开关")
        };
    }
}
