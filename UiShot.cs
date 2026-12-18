using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Img2Pdf;

/// <summary>
/// 离屏渲染窗口为 PNG：不需要可见桌面，用于自动化验证界面外观。
/// 用法：Img2Pdf.exe --shot &lt;输出png&gt; [要加载的图片...]
/// </summary>
public static class UiShot
{
    public static int Capture(string outPath, string[] images)
    {
        try
        {
            // --crop 模式：渲染裁剪窗口。调用形式：--shot out.png --crop <img> [rotate]
            int cropIdx = Array.IndexOf(images, "--crop");
            if (cropIdx >= 0)
            {
                string srcPath = images[cropIdx + 1];
                int rot = images.Length > cropIdx + 2 && int.TryParse(images[cropIdx + 2], out var r0) ? r0 : 0;
                var img = LoadedImage.Load(srcPath);
                var cw = new CropWindow(img, rot, null)
                {
                    Width = 900,
                    Height = 820,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowInTaskbar = false,
                };
                cw.Show();
                for (int i = 0; i < 12; i++) { DoEvents(); Thread.Sleep(60); }
                cw.UpdateLayout();
                DoEvents();

                var content = (FrameworkElement)cw.Content;
                double cwW = content.ActualWidth > 0 ? content.ActualWidth : 900;
                double cwH = content.ActualHeight > 0 ? content.ActualHeight : 820;
                var crtb = new RenderTargetBitmap((int)cwW, (int)cwH, 96, 96, PixelFormats.Pbgra32);
                var cbg = new DrawingVisual();
                using (var d2 = cbg.RenderOpen())
                    d2.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x28)), null, new Rect(0, 0, cwW, cwH));
                crtb.Render(cbg);
                crtb.Render(content);
                SavePng(crtb, outPath);
                Console.WriteLine($"SHOT_OK {outPath} ({cwW}x{cwH})");
                cw.Close();
                return 0;
            }

            var win = new MainWindow
            {
                Width = 1180,
                Height = 760,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,   // 移出屏幕，避免干扰
                Top = -20000,
                ShowInTaskbar = false,
            };
            win.Show();
            DoEvents();

            if (images.Length > 0)
            {
                // 过滤掉开关参数
                var files = images.Where(p => !p.StartsWith("--") && File.Exists(p)).ToArray();
                win.AddFilesFromArgs(files);

                // 可选：模拟编辑状态（--edit 让第1页旋转90°+裁剪，第2页旋转90°）
                if (images.Contains("--edit") && win.Pages.Count >= 2)
                {
                    win.Pages[0].Rotate = 90;
                    win.Pages[0].Crop = new CropRect(0.1, 0.1, 0.8, 0.8);
                    win.Pages[1].Rotate = 90;
                }

                // 等缩略图与布局稳定
                for (int i = 0; i < 20; i++) { DoEvents(); Thread.Sleep(50); }
            }

            win.UpdateLayout();
            DoEvents();

            var root = (FrameworkElement)win.Content;
            double w = win.ActualWidth > 0 ? win.ActualWidth : 1180;
            double h = win.ActualHeight > 0 ? win.ActualHeight : 760;

            RenderTargetBitmap rtb = new((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA)), null, new Rect(0, 0, w, h));
            rtb.Render(bg);
            rtb.Render(root);

            SavePng(rtb, outPath);
            Console.WriteLine($"SHOT_OK {outPath}");
            win.Close();
            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Img2Pdf");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"), $"===== {DateTime.Now} [Shot] =====\n{ex}\n\n");
            }
            catch { }
            Console.WriteLine("SHOT_FAIL " + ex);
            return 1;
        }
    }

    private static void SavePng(RenderTargetBitmap bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }

    private static void DoEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
