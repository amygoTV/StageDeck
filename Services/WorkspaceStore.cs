using System;
using System.IO;
using System.Text;
using System.Text.Json;
using StarStage.Models;

namespace StarStage.Services
{
    public sealed class WorkspaceStore
    {
        public static WorkspaceStore Instance { get; } = new WorkspaceStore();

        private readonly string _dir;
        private readonly string _file;
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public WorkspaceData Data { get; private set; }

        public string DataDirectory => _dir;
        public string WorkspaceFile => _file;

        private WorkspaceStore()
        {
            _dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
            _file = Path.Combine(_dir, "workspace.json");
            Directory.CreateDirectory(_dir);
            Data = Load();
        }

        private WorkspaceData Load()
        {
            try
            {
                if (File.Exists(_file))
                {
                    var text = File.ReadAllText(_file, Encoding.UTF8);
                    var data = JsonSerializer.Deserialize<WorkspaceData>(text, JsonOpts);
                    if (data != null && data.Pages != null && data.Scenes != null && data.Pages.Count > 0)
                    {
                        EnsureDefaults(data);
                        Save(data); // 把启动时抢修的迁移结果立即落盘
                        return data;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("载入工程失败: " + ex.Message);
            }
            var fresh = CreateDefault();
            Save(fresh);
            return fresh;
        }

        public void Save() => Save(Data);

        public void Save(WorkspaceData data)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts), new UTF8Encoding(false));
                if (File.Exists(_file)) File.Delete(_file);
                File.Move(tmp, _file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("保存工程失败: " + ex.Message);
            }
        }

        public void ResetToDefault()
        {
            Data = CreateDefault();
            Save(Data);
        }

        private static void EnsureDefaults(WorkspaceData d)
        {
            if (d.Pages == null) d.Pages = new System.Collections.Generic.List<BoardPage>();
            if (d.Scenes == null) d.Scenes = new System.Collections.Generic.List<SceneProfile>();
            if (d.MaxMultiPlay < 1) d.MaxMultiPlay = 5;
            if (d.SchemaVersion < 2)
            {
                // v1 工程视频声音默认静音，迁移为开启（用户此后仍可手动关闭）
                d.AudioFollowVideo = true;
                if (d.VideoVolume <= 0) d.VideoVolume = 100;
                d.SchemaVersion = 2;
            }
            if (d.TransitionMs < 0) d.TransitionMs = 450;
            if (d.KvInfos == null) d.KvInfos = KvInfoItem.Defaults();
            foreach (var p in d.Pages)
            {
                if (p.Slots == null || p.Slots.Count < p.Columns * p.Rows)
                {
                    p.Slots = BoardPage.NewSlots();
                    continue;
                }
                // 抢修旧版闭包 bug 写入 24 号及以后隐藏槽位的素材：迁回可见空槽并截断
                if (p.Slots.Count > 24)
                {
                    for (int i = 24; i < p.Slots.Count; i++)
                    {
                        var stray = p.Slots[i];
                        if (stray == null) continue;
                        for (int j = 0; j < 24; j++)
                            if (p.Slots[j] == null) { p.Slots[j] = stray; break; }
                    }
                    p.Slots.RemoveRange(24, p.Slots.Count - 24);
                }
            }
        }

        private static CueItem ColorCue(string title, string note, string hex)
            => new CueItem
            {
                Title = title, Note = note, Type = CueType.Color, ColorHex = hex,
                Volume = 0, FadeInMs = 0, FadeOutMs = 0, Highlight = false
            };

        private static BoardPage Page(string id, string name, string note, CueItem[] preset)
        {
            var p = new BoardPage { Id = id, Name = name, Note = note, Slots = BoardPage.NewSlots() };
            if (preset != null)
                for (int i = 0; i < preset.Length && i < 24; i++) p.Slots[i] = preset[i];
            return p;
        }

        private static WorkspaceData CreateDefault()
        {
            var d = new WorkspaceData
            {
                ActiveSceneId = "scene-gala",
                ActivePageId = "page-gala-open",
                ThemeKey = "gala"
            };

            var black = () => ColorCue("黑场", "干净黑场 / 转场缓冲", "#000000");
            var blue = () => ColorCue("蓝场", "冷场待机底色", "#0A2240");

            d.Pages.Add(Page("page-gala-open", "开场暖场", "嘉宾入场 · 循环暖场音乐（拖入素材 / 右键添加）",
                new[] { black(), blue() }));
            d.Pages.Add(Page("page-gala-speech", "领导致辞", "大屏主画面 + 舞台背景音乐", new[] { black() }));
            d.Pages.Add(Page("page-gala-draw", "抽奖环节", "抽奖滚动音效 / 中奖欢呼一键触发", new[] { black(), blue() }));
            d.Pages.Add(Page("page-gala-award", "颁奖盛典", "颁奖进行曲 + 合影背景", new[] { black() }));
            d.Pages.Add(Page("page-sports-pre", "赛前热身", "入场音乐 / 阵容展示", new[] { black(), blue() }));
            d.Pages.Add(Page("page-sports-live", "比赛进行", "进球 / 犯规 / 暂停音效垫", new[] { black() }));
            d.Pages.Add(Page("page-sports-break", "中场休息", "中场表演与互动", new[] { black() }));
            d.Pages.Add(Page("page-conf-open", "签到暖场", "会议主视觉与暖场", new[] { blue() }));
            d.Pages.Add(Page("page-conf-keynote", "主题演讲", "PPT / 视频 / 演讲配乐", new[] { black() }));
            d.Pages.Add(Page("page-conf-launch", "产品发布", "发布会主画面与揭幕音效", new[] { black() }));
            d.Pages.Add(Page("page-stage-open", "开场灯光", "灯光秀视频与开场音效", new[] { black() }));
            d.Pages.Add(Page("page-stage-show", "节目切换", "节目单逐个触发", new[] { black() }));
            d.Pages.Add(Page("page-stage-end", "谢幕", "谢幕音乐与致谢画面", new[] { black() }));
            d.Pages.Add(Page("page-awards-red", "红毯入场", "红毯背景与入场乐", new[] { black() }));
            d.Pages.Add(Page("page-awards-give", "颁奖进行", "颁奖乐 + 掌声音效", new[] { black() }));
            d.Pages.Add(Page("page-rehearsal", "排练总控", "日间调试 / 全素材总览", new[] { black(), blue() }));
            d.Pages.Add(Page("page-audition", "选听页", "右键任意音频按钮 →「选听它」收集在此", null));

            d.Scenes.Add(new SceneProfile
            {
                Id = "scene-gala", Name = "年会庆典", ThemeKey = "gala",
                Description = "红金主题 · 暖场/致辞/抽奖/颁奖",
                PageIds = new System.Collections.Generic.List<string>
                { "page-gala-open", "page-gala-speech", "page-gala-draw", "page-gala-award" }
            });
            d.Scenes.Add(new SceneProfile
            {
                Id = "scene-sports", Name = "体育赛事", ThemeKey = "sports",
                Description = "赛场蓝橙 · 赛前/进行/中场",
                PageIds = new System.Collections.Generic.List<string>
                { "page-sports-pre", "page-sports-live", "page-sports-break" }
            });
            d.Scenes.Add(new SceneProfile
            {
                Id = "scene-conference", Name = "商务发布", ThemeKey = "conference",
                Description = "科技蓝 · 签到/演讲/发布",
                PageIds = new System.Collections.Generic.List<string>
                { "page-conf-open", "page-conf-keynote", "page-conf-launch" }
            });
            d.Scenes.Add(new SceneProfile
            {
                Id = "scene-stage", Name = "演出舞台", ThemeKey = "stage",
                Description = "暗紫品红 · 灯光/节目/谢幕",
                PageIds = new System.Collections.Generic.List<string>
                { "page-stage-open", "page-stage-show", "page-stage-end" }
            });
            d.Scenes.Add(new SceneProfile
            {
                Id = "scene-awards", Name = "颁奖盛典", ThemeKey = "awards",
                Description = "黑金典雅 · 红毯/颁奖",
                PageIds = new System.Collections.Generic.List<string>
                { "page-awards-red", "page-awards-give" }
            });
            d.Scenes.Add(new SceneProfile
            {
                Id = "scene-rehearsal", Name = "日间排练", ThemeKey = "rehearsal",
                Description = "浅色高对比 · 调试与排练",
                PageIds = new System.Collections.Generic.List<string> { "page-rehearsal" }
            });
            return d;
        }
    }
}
