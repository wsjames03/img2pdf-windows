using System.IO;
using System.Windows;
using Img2Pdf.Tests;

namespace Img2Pdf;

public partial class App : Application
{
    private static void LogCrash(string tag, Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Img2Pdf");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{tag}] =====\n{ex}\n\n");
        }
        catch { /* 日志失败不影响主流程 */ }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ---- CLI 模式：自测 ----
        if (e.Args.Length >= 1 && e.Args[0] == "--selftest")
        {
            string outDir = e.Args.Length >= 2
                ? e.Args[1]
                : Path.Combine(Path.GetTempPath(), "img2pdf-selftest");
            Directory.CreateDirectory(outDir);
            var images = e.Args.Skip(2).Where(File.Exists).ToArray();
            int code = SelfTest.Run(outDir, images);
            Shutdown(code);
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash("AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash("TaskScheduler", args.Exception);
            args.SetObserved();
        };

        // ---- CLI 模式：离屏截图 ----
        if (e.Args.Length >= 2 && e.Args[0] == "--shot")
        {
            string outPng = e.Args[1];
            // 保留全部参数（含 --crop 等开关与数字），不做过滤
            var imgs = e.Args.Skip(2).ToArray();
            int code = UiShot.Capture(outPng, imgs);
            Shutdown(code);
            return;
        }

        // 全局异常兜底：避免静默崩溃
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("Dispatcher", args.Exception);
            MessageBox.Show(
                "程序遇到未处理的错误：\n\n" + args.Exception.Message +
                "\n\n" + args.Exception.StackTrace,
                "图片转PDF小工具 — 错误", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            // 支持命令行传入文件：Img2Pdf.exe a.jpg b.png
            var files = e.Args.Where(File.Exists).ToArray();

            // ---- 探针模式：创建窗口后立即退出，用于无人值守验证 UI 能否初始化 ----
            if (e.Args.Contains("--probe"))
            {
                try
                {
                    var probe = new MainWindow();
                    probe.Show();
                    probe.UpdateLayout();
                    Console.WriteLine("PROBE_OK title=" + probe.Title);
                    probe.Close();
                    Shutdown(0);
                }
                catch (Exception ex)
                {
                    LogCrash("Probe", ex);
                    Console.WriteLine("PROBE_FAIL " + ex.GetType().Name + ": " + ex.Message);
                    Shutdown(3);
                }
                return;
            }

            var win = new MainWindow();
            win.Show();
            if (files.Length > 0) win.AddFilesFromArgs(files);
        }
        catch (Exception ex)
        {
            LogCrash("Startup", ex);
            throw;
        }
    }
}
