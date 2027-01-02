using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using StarStage.Models;

namespace StarStage.Services
{
    /// <summary>
    /// 手机网页遥控：同一 WiFi 下手机浏览器打开控制页即可切屏 / 触发按钮。
    /// 用 TcpListener 手写最小 HTTP（免管理员权限、免 netsh URL ACL、零配置）。
    /// </summary>
    public sealed class RemoteControlService
    {
        public static RemoteControlService Instance { get; } = new RemoteControlService();

        public event Action<string> StatusMessage;

        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;

        public bool IsRunning { get; private set; }
        public int Port { get; private set; }
        public MainWindow Main { get; set; }

        /// <summary>给设置窗口显示的遥控地址</summary>
        public string AddressText => LocalUrl;

        private RemoteControlService() { }

        /// <summary>本机局域网地址（优先 192.168 / 10. / 172.16-31 网段）</summary>
        public string LocalUrl
        {
            get
            {
                string best = null;
                try
                {
                    foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                            ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                        foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                        {
                            var ip = addr.Address;
                            if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                            string s = ip.ToString();
                            if (s.StartsWith("192.168.") || s.StartsWith("10.") || s.StartsWith("172.")) return $"http://{s}:{Port}/";
                            best ??= s;
                        }
                    }
                }
                catch { }
                return best == null ? $"http://localhost:{Port}/" : $"http://{best}:{Port}/";
            }
        }

        public bool Start(int port)
        {
            Stop();
            try
            {
                Port = port;
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                _running = true;
                _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "RemoteControl" };
                _thread.Start();
                IsRunning = true;
                StatusMessage?.Invoke($"手机遥控已启动：{LocalUrl}（同一 WiFi 手机浏览器打开即可控屏）");
                return true;
            }
            catch (Exception ex)
            {
                IsRunning = false;
                StatusMessage?.Invoke($"手机遥控启动失败（端口 {port}）：{ex.Message}");
                AppLog.Write("RemoteControl.Start 失败: " + ex);
                return false;
            }
        }

        public void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
            IsRunning = false;
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client = null;
                try { client = _listener.AcceptTcpClient(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
            }
            IsRunning = false;
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, new UTF8Encoding(false));
                    string line = reader.ReadLine();
                    if (string.IsNullOrEmpty(line)) return;
                    // 只解析 GET 行：GET /path?query HTTP/1.1
                    var parts = line.Split(' ');
                    if (parts.Length < 2 || (parts[0] != "GET" && parts[0] != "HEAD")) { Write(stream, 400, "text/plain", "bad request"); return; }
                    string raw = parts[1];

                    string path = raw, query = "";
                    int q = raw.IndexOf('?');
                    if (q >= 0) { path = raw.Substring(0, q); query = raw.Substring(q + 1); }

                    if (path == "/" || path == "/index.html") { Write(stream, 200, "text/html; charset=utf-8", BuildPage()); return; }
                    if (path == "/api/state") { Write(stream, 200, "application/json; charset=utf-8", StateJson()); return; }
                    if (path == "/api/trigger")
                    {
                        int slot = ParseQ(query, "slot", -1);
                        var main = Main;
                        if (main == null || slot < 0) { Write(stream, 200, "application/json; charset=utf-8", "{\"ok\":false}"); return; }
                        main.Dispatcher.BeginInvoke(new Action(() => main.RemoteTrigger(slot)));
                        Write(stream, 200, "application/json; charset=utf-8", "{\"ok\":true}");
                        return;
                    }
                    if (path == "/api/cmd")
                    {
                        string cmd = ParseQ(query, "name", "");
                        var main = Main;
                        if (main == null || string.IsNullOrEmpty(cmd)) { Write(stream, 200, "application/json; charset=utf-8", "{\"ok\":false}"); return; }
                        main.Dispatcher.BeginInvoke(new Action(() => main.RemoteCmd(cmd)));
                        Write(stream, 200, "application/json; charset=utf-8", "{\"ok\":true}");
                        return;
                    }
                    Write(stream, 404, "text/plain", "not found");
                }
            }
            catch { }
        }

        private static int ParseQ(string query, string key, int def)
        {
            foreach (var kv in query.Split('&'))
            {
                var p = kv.Split(new[] { '=' }, 2);
                if (p.Length == 2 && p[0] == key && int.TryParse(p[1], out int v)) return v;
            }
            return def;
        }

        private static string ParseQ(string query, string key, string def)
        {
            foreach (var kv in query.Split('&'))
            {
                var p = kv.Split(new[] { '=' }, 2);
                if (p.Length == 2 && p[0] == key) return Uri.UnescapeDataString(p[1].Replace("+", " "));
            }
            return def;
        }

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ").Replace("<", "&lt;");
        }

        private string StateJson()
        {
            var main = Main;
            var sb = new StringBuilder(1024);
            sb.Append("{\"page\":\"").Append(Esc(main?.RemotePageName)).Append('"');
            sb.Append(",\"scene\":\"").Append(Esc(main?.RemoteSceneName)).Append('"');
            sb.Append(",\"program\":\"").Append(Esc(main?.RemoteProgramTitle)).Append('"');
            sb.Append(",\"slots\":[");
            var page = main?.RemotePage;
            if (page != null)
            {
                bool first = true;
                for (int i = 0; i < page.SlotCount; i++)
                {
                    var cue = page.Get(i);
                    if (first) first = false; else sb.Append(',');
                    sb.Append("{\"i\":").Append(i)
                      .Append(",\"t\":\"").Append(Esc(cue?.Title)).Append('"');
                    if (cue == null) { sb.Append(",\"y\":\"\""); }
                    else
                    {
                        sb.Append(",\"y\":\"").Append(Esc(CueTypes.Label(cue.Type))).Append('"')
                          .Append(",\"lock\":").Append(cue.Locked ? "true" : "false")
                          .Append(",\"playing\":").Append(AudioEngine.Instance.IsPlaying(cue) ? "true" : "false");
                    }
                    sb.Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private string BuildPage()
        {
            var url = LocalUrl;
            return """
<!DOCTYPE html>
<html lang="zh-CN"><head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no">
<title>星幕控屏 · 遥控</title>
<style>
:root{--bg:#0e1420;--card:#1a2233;--btn:#232f47;--txt:#e8eef8;--mut:#8fa0bd;--acc:#4da6ff;--gold:#f5c04e}
*{box-sizing:border-box;margin:0;padding:0;-webkit-tap-highlight-color:transparent}
body{background:var(--bg);color:var(--txt);font-family:-apple-system,"PingFang SC","Microsoft YaHei",sans-serif;padding:12px;max-width:680px;margin:0 auto}
h1{font-size:17px;margin:4px 0 2px}
#meta{color:var(--mut);font-size:12px;margin-bottom:10px}
#prog{color:var(--gold);font-size:12px;margin-bottom:8px}
.row{display:grid;grid-template-columns:repeat(4,1fr);gap:7px;margin-bottom:10px}
.grid{display:grid;grid-template-columns:repeat(4,1fr);gap:7px}
button{background:var(--btn);color:var(--txt);border:1px solid #33415e;border-radius:9px;padding:12px 4px;font-size:13px;text-align:center;word-break:break-all}
button:active{background:var(--acc);color:#fff}
button.sys{background:#2a2536;border-color:#4a3f63}
button.warn{background:#3a2020;border-color:#633333}
button.small{padding:10px 2px;font-size:12px}
button.play{border-color:var(--gold);box-shadow:0 0 0 1px var(--gold) inset}
.empty{color:#566480}
.tag{color:var(--mut);font-size:10px}
</style></head><body>
<h1>星幕控屏 遥控</h1>
<div id="meta">加载中…</div>
<div id="prog">PROGRAM：-</div>
<div class="row">
  <button class="sys" onclick="cmd('blackout')">黑场</button>
  <button class="sys" onclick="cmd('master')">主素材</button>
  <button class="sys" onclick="cmd('standby')">待机图</button>
  <button class="sys" onclick="cmd('warmup')">暖场模式</button>
  <button class="sys" onclick="cmd('showmode')">演出模式</button>
  <button class="sys" onclick="cmd('pause')">暂停/继续</button>
  <button class="warn" onclick="cmd('stopall')">停止全部</button>
  <button onclick="cmd('prevpage')">◀ 上一页</button>
  <button onclick="cmd('nextpage')">下一页 ▶</button>
  <button class="small" onclick="cmd('ppt_prev')">PPT◀</button>
  <button class="small" onclick="cmd('ppt_next')">PPT▶</button>
  <button class="small" onclick="cmd('lottery')">抽奖面板</button>
</div>
<div class="grid" id="grid"></div>
<p class="tag" style="margin-top:10px">视频/图片点击直接上屏；音乐/音效点击播放、再点停止。请连同一 WiFi。</p>
<script>
let slots=[];
async function refresh(){
  try{
    const r=await fetch('/api/state');const s=await r.json();
    document.getElementById('meta').textContent=s.scene+' · '+s.page;
    document.getElementById('prog').textContent='PROGRAM：'+s.program;
    const g=document.getElementById('grid');g.innerHTML='';
    slots=s.slots;
    for(const c of slots){
      const b=document.createElement('button');
      if(!c.t){b.className='empty';b.textContent='空槽';}
      else{b.textContent=c.t;if(c.playing)b.className='play';if(c.lock)b.textContent='🔒'+c.t;}
      b.onclick=()=>trigger(c.i);
      g.appendChild(b);
    }
  }catch(e){document.getElementById('meta').textContent='连接断开，重试中…'}
}
async function trigger(i){try{await fetch('/api/trigger?slot='+i);}catch(e){}}
async function cmd(n){try{await fetch('/api/cmd?name='+n);}catch(e){}}
setInterval(refresh,2000);refresh();
</script>
</body></html>
""";
        }

        private static void Write(NetworkStream stream, int code, string contentType, string body)
        {
            byte[] payload = Encoding.UTF8.GetBytes(body ?? "");
            var head = Encoding.UTF8.GetBytes(
                $"HTTP/1.1 {code} OK\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\n" +
                "Cache-Control: no-store\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }
    }
}
