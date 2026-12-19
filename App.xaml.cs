using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace KLineStudio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            TryLog(args.ExceptionObject as Exception);
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        TryLog(e.Exception);
        MessageBox.Show(
            "程序遇到未预期的错误：\n\n" + e.Exception.Message +
            "\n\n已记录错误日志，程序将尝试继续运行。如问题反复出现，请重新启动本程序。",
            "K线绘制图 · 运行提示",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    private static void TryLog(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KLineStudio");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "error.log");
            File.AppendAllText(file,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}\n\n",
                Encoding.UTF8);
        }
        catch
        {
            // 忽略日志写入失败
        }
    }
}
