using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SpaceMap;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var logPath = Path.Combine(Path.GetTempPath(), "SpaceMap-error.log");
            File.WriteAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + e.Exception);
        }
        catch
        {
            // 日志写入失败时忽略，不影响提示。
        }

        MessageBox.Show(
            "程序遇到未处理的错误：\n\n" + e.Exception.Message,
            "SpaceMap",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
