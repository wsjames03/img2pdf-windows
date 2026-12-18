using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Img2Pdf;

namespace Img2Pdf.Tests;

/// <summary>
/// 无界面自测：验证 PDF 生成器在旋转 / 裁剪 / 多页面 / 页面尺寸下的输出。
/// 用法：Img2Pdf.exe --selftest &lt;输出目录&gt;
/// </summary>
public static class SelfTest
{
    public static int Run(string outDir, string[] imagePaths)
    {
        try
        {
            if (imagePaths.Length < 2)
            {
                Console.WriteLine("需要至少 2 张图片作为测试素材。");
                return 2;
            }

            var pages = imagePaths.Select(p => new PageItem { Image = LoadedImage.Load(p) }).ToList();

            // 用例 1：默认（无旋转、无裁剪、跟随原图）
            Export(pages, Path.Combine(outDir, "t1_default.pdf"), new ExportOptions());
            Verify(Path.Combine(outDir, "t1_default.pdf"), 2, "默认");

            // 用例 2：两页均右转 90°
            pages[0].Rotate = 90;
            pages[1].Rotate = 90;
            Export(pages, Path.Combine(outDir, "t2_rotate90.pdf"), new ExportOptions());
            Verify(Path.Combine(outDir, "t2_rotate90.pdf"), 2, "旋转 90°", requireRotate: 90);
            // 旋转 90° 时 MediaBox 保持未旋转的原图宽高比，由 /Rotate 负责显示时的旋转
            VerifyMediaBoxAspect(Path.Combine(outDir, "t2_rotate90.pdf"), pages);

            // 用例 3：裁剪中间 50%
            pages[0].Crop = new CropRect(0.25, 0.25, 0.5, 0.5);
            pages[0].Rotate = 0;
            pages[1].Rotate = 0;
            Export(pages, Path.Combine(outDir, "t3_crop.pdf"), new ExportOptions());
            Verify(Path.Combine(outDir, "t3_crop.pdf"), 2, "裁剪");

            // 用例 4：A4 + 留白
            pages[0].Crop = null;
            pages[1].Rotate = 0;
            Export(pages, Path.Combine(outDir, "t4_a4_margin.pdf"),
                   new ExportOptions { SizeMode = PageSizeMode.A4, MarginPt = 20 });
            Verify(Path.Combine(outDir, "t4_a4_margin.pdf"), 2, "A4+留白", requireA4: true);

            // 用例 5：PNG 源（非 JPEG 路径，走 Flate）
            var png = Path.Combine(outDir, "gen_sample.png");
            MakeTestPng(png);
            var pngPage = new PageItem { Image = LoadedImage.Load(png) };
            Export([pngPage], Path.Combine(outDir, "t5_png.pdf"), new ExportOptions());
            Verify(Path.Combine(outDir, "t5_png.pdf"), 1, "PNG→Flate");

            // 用例 6：A4 + 旋转 90°：MediaBox 应为横向，/Rotate 90 显示后是纵向 A4
            pages[1].Rotate = 90;
            var a4rot = Path.Combine(outDir, "t6_a4_rotate90.pdf");
            Export([pages[1]], a4rot, new ExportOptions { SizeMode = PageSizeMode.A4 });
            Verify(a4rot, 1, "A4+旋转90°", requireRotate: 90);
            string a4rotText = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(a4rot));
            Assert(a4rotText.Contains("/MediaBox [0 0 841.89 595.276]"),
                "A4+旋转90°: MediaBox 应为 841.89×595.276（旋转后显示尺寸为 595.276×841.89）");

            // 用例 7：旋转+裁剪坐标映射（旋转后坐标系 → 原图坐标系）
            VerifyCropMapping();

            Console.WriteLine("全部用例通过。");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("自测失败：" + ex);
            return 1;
        }
    }

    private static void VerifyMediaBoxAspect(string path, IReadOnlyList<PageItem> pages)
    {
        string s = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));
        var ms = System.Text.RegularExpressions.Regex.Matches(s, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert(ms.Count == pages.Count, $"MediaBox 数量应为 {pages.Count}，实际 {ms.Count}");
        for (int i = 0; i < pages.Count; i++)
        {
            double mw = double.Parse(ms[i].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double mh = double.Parse(ms[i].Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            double expect = (double)pages[i].Image.PixelWidth / pages[i].Image.PixelHeight;
            double actual = mw / mh;
            Assert(Math.Abs(actual - expect) < 1e-3 * expect,
                $"旋转页 MediaBox 宽高比应为原图比例 {expect:0.####}，实际 {actual:0.####}");
        }
        Console.WriteLine("  校验通过：旋转页 MediaBox 比例与 /Rotate 语义");
    }

    private static void VerifyCropMapping()
    {
        var c = new CropRect(0.1, 0.2, 0.3, 0.4);
        ExpectCrop(c, PdfExporter.MapCropToOriginal(c, 0), "映射 0°");
        ExpectCrop(new CropRect(0.2, 0.6, 0.4, 0.3), PdfExporter.MapCropToOriginal(c, 90), "映射 90°");
        ExpectCrop(new CropRect(0.6, 0.4, 0.3, 0.4), PdfExporter.MapCropToOriginal(c, 180), "映射 180°");
        ExpectCrop(new CropRect(0.4, 0.1, 0.4, 0.3), PdfExporter.MapCropToOriginal(c, 270), "映射 270°");
        Console.WriteLine("  校验通过：旋转+裁剪坐标映射");
    }

    private static void ExpectCrop(CropRect expected, CropRect actual, string label)
    {
        const double eps = 1e-9;
        Assert(Math.Abs(expected.X - actual.X) < eps && Math.Abs(expected.Y - actual.Y) < eps &&
               Math.Abs(expected.W - actual.W) < eps && Math.Abs(expected.H - actual.H) < eps,
               $"{label}: 期望 {expected}，实际 {actual}");
    }

    private static void Export(List<PageItem> pages, string path, ExportOptions opt)
    {
        PdfExporter.Export(pages, path, opt);
        Console.WriteLine($"  生成 {Path.GetFileName(path)}  ({new FileInfo(path).Length / 1024} KB)");
    }

    private static void Verify(string path, int expectPages, string label,
        int? requireRotate = null, bool requireA4 = false)
    {
        byte[] d = File.ReadAllBytes(path);
        string s = System.Text.Encoding.ASCII.GetString(d);

        Assert(s.StartsWith("%PDF-1.4"), $"{label}: 文件头错误");
        Assert(s.TrimEnd('\0', '\r', '\n').EndsWith("%%EOF"), $"{label}: 缺少 %%EOF");

        int count = ExtractInt(s, "/Count ") ?? -1;
        Assert(count == expectPages, $"{label}: 页数应为 {expectPages}，实际 {count}");

        int kids = System.Text.RegularExpressions.Regex.Matches(s, @"/Type /Page[^s]").Count;
        Assert(kids == expectPages, $"{label}: Page 对象应为 {expectPages}，实际 {kids}");

        if (requireRotate is { } rot)
            Assert(s.Contains($"/Rotate {rot}"), $"{label}: 缺少 /Rotate {rot}");

        if (requireA4)
            Assert(s.Contains("/MediaBox [0 0 595.276 841.89]"), $"{label}: 页面尺寸不是 A4");

        // startxref 指向的位置应当是 "xref"
        int sx = s.LastIndexOf("startxref", StringComparison.Ordinal);
        Assert(sx > 0, $"{label}: 缺少 startxref");
        var m = System.Text.RegularExpressions.Regex.Match(s[(sx)..], @"startxref\s+(\d+)");
        Assert(m.Success, $"{label}: startxref 解析失败");
        int off = int.Parse(m.Groups[1].Value);
        Assert(off > 0 && off < d.Length, $"{label}: xref 偏移越界");
        Assert(s.AsSpan(off).StartsWith("xref"), $"{label}: xref 偏移不指向 xref 表");

        Console.WriteLine($"  校验通过：{label}");
    }

    private static int? ExtractInt(string s, string key)
    {
        int i = s.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return null;
        i += key.Length;
        int j = i;
        while (j < s.Length && char.IsDigit(s[j])) j++;
        return j > i ? int.Parse(s[i..j]) : null;
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void MakeTestPng(string path)
    {
        int w = 400, h = 300;
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null);
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            pixels[i + 0] = (byte)(x * 255 / w);
            pixels[i + 1] = (byte)(y * 255 / h);
            pixels[i + 2] = 128;
            pixels[i + 3] = 255;
        }
        bmp.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
