using System;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace StarStage.Services
{
    /// <summary>
    /// v2.4.0 输出电平采集：WASAPI Loopback 捕获系统默认播放设备正在输出的混音
    /// （音频引擎的音乐/音效与节目视频声音都体现在同一电平上），
    /// 供界面双声道电平表实时指示，方便对比各素材响度、统一声音大小。
    /// 无可用输出设备或采集异常时优雅降级（IsCapturing=false + LastError），并在设备接入/切换后自动恢复。
    /// </summary>
    public sealed class AudioLevelService
    {
        public static AudioLevelService Instance { get; } = new AudioLevelService();

        private readonly object _sync = new object();     // 峰值 / RMS 累加器
        private readonly object _life = new object();     // 采集对象生命周期

        private WasapiLoopbackCapture _capture;
        private string _deviceId;
        private float _peakL, _peakR;
        private double _sumSqL, _sumSqR;
        private long _samples;

        private volatile bool _wanted;     // 已 Start 且未 Stop
        private volatile bool _capturing;
        private volatile string _lastError;
        private DateTime _lastCheck = DateTime.MinValue;

        private AudioLevelService() { }

        /// <summary>是否正在采集（默认输出设备可用）</summary>
        public bool IsCapturing => _capturing;

        /// <summary>最近一次失败原因（成功采集后清空）</summary>
        public string LastError => _lastError;

        /// <summary>开始采集（幂等）</summary>
        public void Start()
        {
            _wanted = true;
            lock (_sync) { _peakL = _peakR = 0; _sumSqL = _sumSqR = 0; _samples = 0; }
            EnsureAlive(true);
        }

        /// <summary>停止采集并释放音频设备</summary>
        public void Stop()
        {
            _wanted = false;
            StopCapture();
        }

        /// <summary>
        /// 由界面刷新定时器定期调用：启动失败重试 / 默认输出设备切换或拔出后自动重建采集（内部限频约 1.5 秒一次）。
        /// </summary>
        public void EnsureAlive(bool force = false)
        {
            if (!_wanted) return;
            var now = DateTime.UtcNow;
            if (!force && (now - _lastCheck).TotalMilliseconds < 1500) return;
            _lastCheck = now;

            string currentId = null;
            try
            {
                using (var en = new MMDeviceEnumerator())
                using (var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    currentId = dev?.ID;
            }
            catch (Exception ex)
            {
                // 没有可用的默认播放设备（无扬声器 / 音频服务未运行）
                StopCapture();
                _lastError = "未检测到可用的音频输出设备：" + ex.Message;
                return;
            }

            if (_capturing)
            {
                if (!force && _deviceId == currentId) return;  // 设备未变，继续采集
                StopCapture();                                 // 默认输出设备已切换
            }
            TryStart(currentId);
        }

        /// <summary>
        /// 取走自上次调用以来的电平数据（线性幅值 0..1）；返回这段时间内收到过采样数据。
        /// 系统无任何声音播放时 WASAPI Loopback 不产生数据回调，此时返回 false（界面电平自然回落到零）。
        /// </summary>
        public bool Consume(out float peakL, out float peakR, out float rmsL, out float rmsR)
        {
            lock (_sync)
            {
                peakL = _peakL; peakR = _peakR;
                bool had = _samples > 0;
                if (had)
                {
                    rmsL = (float)Math.Sqrt(_sumSqL / _samples);
                    rmsR = (float)Math.Sqrt(_sumSqR / _samples);
                }
                else rmsL = rmsR = 0f;
                _peakL = _peakR = 0f;
                _sumSqL = _sumSqR = 0;
                _samples = 0;
                return had && _capturing;
            }
        }

        private void TryStart(string deviceId)
        {
            WasapiLoopbackCapture cap = null;
            try
            {
                cap = new WasapiLoopbackCapture();
                var fmt = cap.WaveFormat;
                bool isFloat = IsFloatFormat(fmt);
                int bits = fmt.BitsPerSample;
                if (!isFloat && bits != 16 && bits != 24 && bits != 32)
                {
                    cap.Dispose();
                    _lastError = $"不支持的音频格式（{bits} 位）";
                    return;
                }
                cap.DataAvailable += OnDataAvailable;
                cap.RecordingStopped += OnRecordingStopped;
                lock (_sync) { _peakL = _peakR = 0; _sumSqL = _sumSqR = 0; _samples = 0; }
                cap.StartRecording();
                lock (_life)
                {
                    _capture = cap;
                    _deviceId = deviceId;
                    _capturing = true;
                }
                _lastError = null;
            }
            catch (Exception ex)
            {
                _capturing = false;
                _lastError = "无法采集输出电平：" + ex.Message;
                if (cap != null)
                {
                    try { cap.DataAvailable -= OnDataAvailable; } catch { }
                    try { cap.RecordingStopped -= OnRecordingStopped; } catch { }
                    try { cap.Dispose(); } catch { }
                }
            }
        }

        private void StopCapture()
        {
            WasapiLoopbackCapture cap;
            lock (_life)
            {
                cap = _capture;
                _capture = null;
                _deviceId = null;
                _capturing = false;
            }
            if (cap == null) return;
            try { cap.DataAvailable -= OnDataAvailable; } catch { }
            try { cap.RecordingStopped -= OnRecordingStopped; } catch { }
            try { cap.StopRecording(); } catch { }
            try
            {
                // 等采集线程收尾后再释放，避免在音频线程上释放自己造成死锁
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Thread.Sleep(80); cap.Dispose(); } catch { }
                });
            }
            catch { }
        }

        private void OnDataAvailable(object sender, WaveInEventArgs e)
        {
            var cap = sender as WasapiLoopbackCapture;
            if (cap == null || e == null || e.BytesRecorded <= 0) return;
            WaveFormat fmt;
            try { fmt = cap.WaveFormat; } catch { return; }
            if (fmt == null) return;

            int ch = Math.Max(1, fmt.Channels);
            int bits = fmt.BitsPerSample;
            int bps = Math.Max(1, bits / 8);
            bool isFloat = IsFloatFormat(fmt);
            int frames = e.BytesRecorded / (ch * bps);
            if (frames <= 0) return;

            float peakL = 0f, peakR = 0f;
            double sqL = 0, sqR = 0;
            int stride = ch * bps;
            byte[] buf = e.Buffer;
            for (int i = 0; i < frames; i++)
            {
                int off = i * stride;
                if (off + bps > e.BytesRecorded) break;
                float l = ReadSample(buf, off, bits, isFloat);
                float r = ch >= 2 ? ReadSample(buf, off + bps, bits, isFloat) : l;
                float al = Math.Abs(l), ar = Math.Abs(r);
                if (al > peakL) peakL = al;
                if (ar > peakR) peakR = ar;
                sqL += (double)l * l;
                sqR += (double)r * r;
            }

            lock (_sync)
            {
                if (peakL > _peakL) _peakL = peakL;
                if (peakR > _peakR) _peakR = peakR;
                _sumSqL += sqL;
                _sumSqR += sqR;
                _samples += frames;
            }
        }

        private void OnRecordingStopped(object sender, StoppedEventArgs e)
        {
            var cap = sender as WasapiLoopbackCapture;
            bool mine;
            lock (_life)
            {
                mine = ReferenceEquals(cap, _capture);
                if (mine)
                {
                    _capture = null;
                    _deviceId = null;
                    _capturing = false;
                }
            }
            if (mine && e?.Exception != null)
                _lastError = "电平采集中断：" + e.Exception.Message;
            // 采集线程已退出，转到线程池释放，避免在自身回调里阻塞
            if (cap != null)
            {
                try { ThreadPool.QueueUserWorkItem(_ => { try { cap.Dispose(); } catch { } }); } catch { }
            }
        }

        private static readonly Guid SubTypeIeeeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");

        private static bool IsFloatFormat(WaveFormat fmt)
        {
            if (fmt.Encoding == WaveFormatEncoding.IeeeFloat) return true;
            if (fmt is WaveFormatExtensible ext)
            {
                try { return ext.SubFormat == SubTypeIeeeFloat; }
                catch { return false; }
            }
            return false;
        }

        private static float ReadSample(byte[] buf, int off, int bits, bool isFloat)
        {
            if (isFloat) return BitConverter.ToSingle(buf, off);
            if (bits == 16) return BitConverter.ToInt16(buf, off) / 32768f;
            if (bits == 24)
            {
                int v = buf[off] | (buf[off + 1] << 8) | ((sbyte)buf[off + 2] << 16);
                return v / 8388608f;
            }
            if (bits == 32) return BitConverter.ToInt32(buf, off) / 2147483648f;
            return 0f;
        }
    }
}
