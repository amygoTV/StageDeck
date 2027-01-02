using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace StarStage.Models
{
    public enum CueType
    {
        Video = 0,
        Image = 1,
        Audio = 2,
        Sfx = 3,
        Color = 4,
        External = 5
    }

    public enum CueAction
    {
        Media = 0,
        LaunchApp = 1,
        ActivateWindow = 2,
        SendKeys = 3,
        MediaControl = 4,
        PptOpen = 5,
        PptControl = 6,
        WindowCapture = 7,
        LotteryControl = 8
    }

    public enum TransitionType
    {
        Cut = 0,
        Fade = 1,
        Slide = 2
    }

    public static class CueTypes
    {
        public static string Label(CueType t) => t switch
        {
            CueType.Video => "视频",
            CueType.Image => "图片",
            CueType.Audio => "音乐",
            CueType.Sfx => "音效",
            CueType.Color => "纯色",
            CueType.External => "联动",
            _ => "?"
        };

        public static string ResourceKey(CueType t) => t switch
        {
            CueType.Video => "CueVideo",
            CueType.Image => "CueImage",
            CueType.Audio => "CueAudio",
            CueType.Sfx => "CueSfx",
            CueType.External => "Accent",
            _ => "CueColor"
        };

        public static string ActionLabel(CueAction a) => a switch
        {
            CueAction.Media => "媒体播放/上屏",
            CueAction.LaunchApp => "启动/激活程序",
            CueAction.ActivateWindow => "激活窗口",
            CueAction.SendKeys => "发送按键",
            CueAction.MediaControl => "音乐播放器控制",
            CueAction.PptOpen => "打开并放映PPT",
            CueAction.PptControl => "PPT翻页/控制",
            CueAction.WindowCapture => "窗口画面投屏",
            CueAction.LotteryControl => "年会抽奖系统控制",
            _ => "?"
        };
    }

    /// <summary>按页内位置自动分配的广播快捷键（保留 P 暂停、Space 切播、Shift 闪避）</summary>
    public static class BroadcastKeys
    {
        public static readonly string[] Keys =
        {
            "A","B","C","D","E","F",
            "G","H","I","J","K","L",
            "M","N","O","Q","R","S",
            "T","U","V","W","X","Y"
        };

        public static string At(int slot) => slot >= 0 && slot < Keys.Length ? Keys[slot] : "";
    }

    public class CueItem : INotifyPropertyChanged
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "";
        public string FilePath { get; set; } = "";
        public CueType Type { get; set; } = CueType.Sfx;
        public string HotKey { get; set; } = "";
        public int Volume { get; set; } = 85;
        public int FadeInMs { get; set; } = 120;
        public int FadeOutMs { get; set; } = 600;
        public int StartOffsetMs { get; set; } = 0;
        public bool Loop { get; set; } = false;
        public bool Locked { get; set; } = false;
        public bool Highlight { get; set; } = false;
        public string ColorHex { get; set; } = "#000000";
        public string Note { get; set; } = "";
        public double DurationSec { get; set; } = 0;

        // 画面显示（视频 / 图片）：拉伸模式与节目画面音量（保证多屏一致性）
        public string Stretch { get; set; } = "Uniform";
        public int ScreenVolume { get; set; } = 100;

        // 外部联动（年会抽奖系统 / 音乐播放器 / PPT / 任意程序窗口）
        public CueAction Action { get; set; } = CueAction.Media;
        public string ActionTarget { get; set; } = "";
        public string ActionParam { get; set; } = "";

        // —— 演出联动（音频素材触发时同步执行）——
        /// <summary>联动图片：音频触发时该图片自动上屏（空 = 不联动）</summary>
        public string LinkImagePath { get; set; } = "";
        /// <summary>联动 PPT 页码：音频触发时放映中的 PPT 自动跳到第 N 页（0 = 不联动）</summary>
        public int LinkPptPage { get; set; } = 0;

        private bool _isPlaying;
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsPlaying
        {
            get => _isPlaying;
            set { if (_isPlaying != value) { _isPlaying = value; OnPropertyChanged(); } }
        }

        private bool _hasPlayed;
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasPlayed
        {
            get => _hasPlayed;
            set { if (_hasPlayed != value) { _hasPlayed = value; OnPropertyChanged(); } }
        }

        private double _progress;
        [System.Text.Json.Serialization.JsonIgnore]
        public double Progress
        {
            get => _progress;
            set { if (Math.Abs(_progress - value) > 0.001) { _progress = value; OnPropertyChanged(); } }
        }

        public CueItem Clone()
        {
            return new CueItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = Title, FilePath = FilePath, Type = Type, HotKey = HotKey,
                Volume = Volume, FadeInMs = FadeInMs, FadeOutMs = FadeOutMs,
                StartOffsetMs = StartOffsetMs, Loop = Loop, Locked = Locked,
                Highlight = Highlight, ColorHex = ColorHex, Note = Note, DurationSec = DurationSec,
                Action = Action, ActionTarget = ActionTarget, ActionParam = ActionParam,
                Stretch = Stretch, ScreenVolume = ScreenVolume,
                LinkImagePath = LinkImagePath, LinkPptPage = LinkPptPage
            };
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class BoardPage
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "新页面";
        public string Note { get; set; } = "";
        public int Columns { get; set; } = 6;
        public int Rows { get; set; } = 4;
        public List<CueItem> Slots { get; set; } = NewSlots();

        public static List<CueItem> NewSlots()
        {
            var list = new List<CueItem>(24);
            for (int i = 0; i < 24; i++) list.Add(null);
            return list;
        }

        public int SlotCount => Columns * Rows;

        public CueItem Get(int index)
            => index >= 0 && index < Math.Min(Slots.Count, 24) ? Slots[index] : null;

        public void Set(int index, CueItem cue)
        {
            // 界面固定 24 槽；越界写入会生成不可见的幽灵槽位，必须拒绝
            if (index < 0 || index >= 24) return;
            while (Slots.Count <= index) Slots.Add(null);
            Slots[index] = cue;
        }

        public BoardPage Clone()
        {
            var p = new BoardPage
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = Name + " (副本)",
                Note = Note,
                Columns = Columns,
                Rows = Rows,
                Slots = NewSlots()
            };
            for (int i = 0; i < Math.Min(Slots.Count, 24); i++)
                p.Slots[i] = Slots[i]?.Clone();
            return p;
        }
    }

    public class SceneProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "年会庆典";
        public string ThemeKey { get; set; } = "gala";
        public string Description { get; set; } = "";
        public List<string> PageIds { get; set; } = new List<string>();
        public bool AudioFollowVideo { get; set; } = true;
    }

    public class WorkspaceData
    {
        public int SchemaVersion { get; set; } = 2;
        public string ActiveSceneId { get; set; } = "scene-gala";
        public string ActivePageId { get; set; } = "page-gala-open";
        public string ThemeKey { get; set; } = "gala";
        public string CustomAccent { get; set; } = "#4DA6FF";

        public TransitionType Transition { get; set; } = TransitionType.Fade;
        public int TransitionMs { get; set; } = 450;
        public int VideoVolume { get; set; } = 100;
        public int MasterVolume { get; set; } = 90;
        public int MusicVolume { get; set; } = 80;
        public int SfxVolume { get; set; } = 90;
        public int DuckLevel { get; set; } = 25;
        public int DuckFadeMs { get; set; } = 400;
        public int MaxMultiPlay { get; set; } = 5;
        public bool BroadcastHotkeys { get; set; } = true;
        public bool MultiPlayMode { get; set; } = false;
        public bool AutoPlayNext { get; set; } = false;
        public bool ManualNext { get; set; } = false;
        public bool FadeOnStop { get; set; } = true;
        public bool AudioFollowVideo { get; set; } = true;
        public int OutputScreenIndex { get; set; } = 0;
        public bool ShowOverlay { get; set; } = true;
        public string OverlayText { get; set; } = "";
        public int OverlayFontSize { get; set; } = 26;
        public string OverlayColor { get; set; } = "#FFFFFF";
        public string OverlayBgColor { get; set; } = "#000000";
        public int OverlayBgOpacity { get; set; } = 70;
        public int OverlayPosition { get; set; } = 100;
        public bool ShowTimer { get; set; } = false;
        public int TimerSeconds { get; set; } = 300;
        public bool ShowTicker { get; set; } = false;
        public string TickerText { get; set; } = "";
        public int TickerSpeedSec { get; set; } = 15;
        public int TickerFontSize { get; set; } = 26;
        public string TickerColor { get; set; } = "#FFFFFF";
        public string TickerBgColor { get; set; } = "#000000";
        public int TickerBgOpacity { get; set; } = 70;
        public int TickerPosition { get; set; } = 100;

        // 主素材：节目视频播放完成后自动无缝切到此素材循环播放
        public string MasterVideoPath { get; set; } = "";
        public bool MasterAutoSwitch { get; set; } = true;

        // 待机图：开场前 / 间隙一键显示的画面（类似倍好用待机图）
        public string StandbyImagePath { get; set; } = "";

        // 暖场模式：循环播放当前选中素材页中的视频/图片（图片驻留 N 秒）
        public int WarmupImageSeconds { get; set; } = 10;

        // PPT 页记忆：完整文件路径 → 上次放映到的页码，重新放映自动恢复
        public Dictionary<string, int> PptPageMemory { get; set; } = new Dictionary<string, int>();

        // 内置抽奖面板：名单（每行一个）与不重复抽取模式
        public string LotteryNames { get; set; } = "";
        public bool LotteryNoRepeat { get; set; } = true;

        // 手机网页遥控（同 WiFi）
        public bool RemoteEnabled { get; set; } = true;
        public int RemotePort { get; set; } = 8866;

        // 联网：自动检查更新（GitHub Releases）
        public bool AutoUpdateCheck { get; set; } = true;

        // 常用音效预置页是否已创建（只创建一次）
        public bool SfxPresetAdded { get; set; } = false;
        // 内置音效预置版本：v1=合成音效，v2=真实录音音效（升级时覆盖 Data/Sfx）
        public int SfxPresetVersion { get; set; } = 0;

        // 外部程序关联
        public string LotteryExePath { get; set; } = "";
        public string LotteryMusicDir { get; set; } = "";
        public string LotteryStartKey { get; set; } = "F10";
        public string LotteryStopKey { get; set; } = "F11";
        public string PlayerExePath { get; set; } = "";
        public string DefaultPptPath { get; set; } = "";
        public string CaptureTitleKeyword { get; set; } = "PowerPoint";
        // 外部应用启动/激活后自动把其窗口画面投到节目大屏（PROGRAM）
        public bool ExternalAppAutoCapture { get; set; } = true;
        public bool SoftwareRender { get; set; } = false;

        // 主 KV 单位信息叠加层（主办 / 协办 / 承办 / 自定义，每条独立可调位置、字号、颜色）
        public bool KvInfoOnlyOnMaster { get; set; } = true;
        public List<KvInfoItem> KvInfos { get; set; } = KvInfoItem.Defaults();

        public List<BoardPage> Pages { get; set; } = new List<BoardPage>();
        public List<SceneProfile> Scenes { get; set; } = new List<SceneProfile>();
    }

    /// <summary>主 KV 上的自定义信息（主办单位 / 协办单位 / 承办单位等），每条独立设置位置、字号、颜色</summary>
    public class KvInfoItem
    {
        public string Label { get; set; } = "自定义信息";
        public string Text { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public double X { get; set; } = 50;      // 水平中心位置（屏幕宽度百分比 0-100）
        public double Y { get; set; } = 85;      // 垂直中心位置（屏幕高度百分比 0-100）
        public int FontSize { get; set; } = 28;
        public string Color { get; set; } = "#FFFFFF";
        public bool Bold { get; set; } = false;

        public static List<KvInfoItem> Defaults() => new List<KvInfoItem>
        {
            new KvInfoItem { Label = "主办单位", Text = "", X = 50, Y = 74, FontSize = 32, Color = "#FFD700", Bold = true },
            new KvInfoItem { Label = "协办单位", Text = "", X = 50, Y = 81, FontSize = 24, Color = "#FFFFFF" },
            new KvInfoItem { Label = "承办单位", Text = "", X = 50, Y = 88, FontSize = 22, Color = "#FFFFFF" },
        };
    }

    public class ThemeDefinition
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Scenario { get; set; }
        public Dictionary<string, string> Colors { get; set; } = new Dictionary<string, string>();
    }
}
