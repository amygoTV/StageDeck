using System;
using System.IO;

namespace StarStage.Services
{
    /// <summary>轻量文件日志：Data/app.log（超 1MB 轮转为 app.log.old），供现场排障与崩溃自愈回溯</summary>
    public static class AppLog
    {
        private static readonly object _lock = new object();

        private static string LogFile => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "app.log");

        public static void Write(Exception ex) => Write(ex?.ToString() ?? "(null exception)");

        public static void Write(string message)
        {
            try
            {
                lock (_lock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                    var fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        string old = LogFile + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(LogFile, old);
                    }
                    File.AppendAllText(LogFile,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
                }
            }
            catch { /* 日志失败不干扰主流程 */ }
        }
    }
}
