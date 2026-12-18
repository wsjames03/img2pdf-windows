using System.IO;
using System.Windows.Media.Imaging;

namespace Img2Pdf;

/// <summary>把页面列表导出为 PDF。</summary>
public static class PdfExporter
{
    public static void Export(IReadOnlyList<PageItem> pages, string outPath, ExportOptions options,
                              Action<int, int, string>? progress = null)
    {
        if (pages.Count == 0) throw new InvalidOperationException("没有可导出的页面。");

        var datas = new List<PdfPageData>(pages.Count);

        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            progress?.Invoke(i + 1, pages.Count, page.DisplayName);
            datas.Add(BuildPageData(page, options));
        }

        progress?.Invoke(pages.Count, pages.Count, "正在写入 PDF…");
        PdfWriter.Write(outPath, datas, Path.GetFileNameWithoutExtension(outPath));
    }

    private static PdfPageData BuildPageData(PageItem page, ExportOptions opt)
    {
        var img = page.Image;
        PageSizePt? size = opt.SizeMode switch
        {
            PageSizeMode.A4 => PageSizePt.A4,
            PageSizeMode.A3 => PageSizePt.A3,
            PageSizeMode.Letter => PageSizePt.Letter,
            _ => null,
        };

        // 关键优化：基线 JPEG 且无裁剪时，直接嵌入原始字节，完全无损
        if (img.IsBaselineJpeg && !(page.Crop is { } cc && !cc.IsFull))
        {
            var (w, h) = JpegSize(img.OriginalBytes);
            return new PdfPageData
            {
                Data = img.OriginalBytes,
                PixelWidth = w,
                PixelHeight = h,
                Components = JpegComponents(img.OriginalBytes),
                Filter = "DCT",
                Rotate = page.Rotate,
                PageSize = size,
                MarginPt = opt.MarginPt,
                Crop = null,
            };
        }

        // 其他情况：解码 → 原始像素 → Flate
        BitmapSource src = img.GetFullBitmap();
        int fullW = src.PixelWidth, fullH = src.PixelHeight;

        // 若以转码方式处理且需要裁剪，直接裁剪像素比用 PDF 裁剪路径更省体积
        if (page.Crop is { } crop && !crop.IsFull)
        {
            int x = (int)Math.Round(crop.X * fullW);
            int y = (int)Math.Round(crop.Y * fullH);
            int w = (int)Math.Round(crop.W * fullW);
            int h = (int)Math.Round(crop.H * fullH);
            x = Math.Clamp(x, 0, fullW - 1);
            y = Math.Clamp(y, 0, fullH - 1);
            w = Math.Clamp(w, 1, fullW - x);
            h = Math.Clamp(h, 1, fullH - y);
            src = new CroppedBitmap(src, new System.Windows.Int32Rect(x, y, w, h));
        }

        var (raw, comps) = LoadedImage.ToPdfPixels(src);
        byte[] flate = PdfWriter.FlateCompress(raw);

        return new PdfPageData
        {
            Data = flate,
            PixelWidth = src.PixelWidth,
            PixelHeight = src.PixelHeight,
            Components = comps,
            Filter = "FLATE",
            Rotate = page.Rotate,
            PageSize = size,
            MarginPt = opt.MarginPt,
            Crop = null, // 已在像素级应用
        };
    }

    private static (int w, int h) JpegSize(byte[] d)
    {
        int i = 2;
        while (i < d.Length - 9)
        {
            if (d[i] != 0xFF) { i++; continue; }
            byte m = d[i + 1];
            if (m == 0xD8 || m == 0xD9 || (m >= 0xD0 && m <= 0xD7) || m == 0x01) { i += 2; continue; }
            int len = (d[i + 2] << 8) | d[i + 3];
            if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
            {
                int h = (d[i + 5] << 8) | d[i + 6];
                int w = (d[i + 7] << 8) | d[i + 8];
                return (w, h);
            }
            i += 2 + len;
        }
        throw new InvalidDataException("无法解析 JPEG 尺寸。");
    }

    private static int JpegComponents(byte[] d)
    {
        int i = 2;
        while (i < d.Length - 9)
        {
            if (d[i] != 0xFF) { i++; continue; }
            byte m = d[i + 1];
            if (m == 0xD8 || m == 0xD9 || (m >= 0xD0 && m <= 0xD7) || m == 0x01) { i += 2; continue; }
            int len = (d[i + 2] << 8) | d[i + 3];
            if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                return d[i + 9];
            i += 2 + len;
        }
        return 3;
    }
}
