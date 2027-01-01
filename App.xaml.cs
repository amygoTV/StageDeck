using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace StarStage
{
    public partial class App : Application
    {
        private int _uiErrorCount;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 崩溃自愈：全局异常捕获并写日志，UI 线程异常默认保持程序存活
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            Services.AppLog.Write($"==== 星幕控屏启动 {Services.UpdateService.CurrentVersionText}（软件渲染={(Services.WorkspaceStore.Instance.Data.SoftwareRender || Array.IndexOf(e.Args, "--software-render") >= 0)}）====");

            // 默认使用系统渲染（有显卡时 H.264 等全格式正常）；远程桌面/无独显环境可按需开启软件渲染兼容模式
            var data = Services.WorkspaceStore.Instance.Data;
            if (data.SoftwareRender || Array.IndexOf(e.Args, "--software-render") >= 0)
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            Services.ThemeService.Instance.Apply(data.ThemeKey, data.CustomAccent);
            new MainWindow().Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            _uiErrorCount++;
            Services.AppLog.Write("UI 线程异常（已自动恢复）: " + e.Exception);
            e.Handled = true;
            if (_uiErrorCount <= 5)
                MessageBox.Show($"程序遇到一个问题但已自动恢复，现场可继续使用。\n\n{e.Exception.Message}\n\n详细日志：Data\\app.log",
                    "星幕控屏 · 自愈提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (_uiErrorCount > 50) Shutdown(-1);
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Services.AppLog.Write($"非 UI 线程致命异常（IsTerminating={e.IsTerminating}）: {e.ExceptionObject}");
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            Services.AppLog.Write("未观察任务异常: " + e.Exception);
            e.SetObserved();
        }
    }
}
