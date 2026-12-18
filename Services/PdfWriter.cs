using System.IO;
using System.IO.Compression;
using System.Text;

namespace Img2Pdf;

/// <summary>PDF 页面尺寸，单位 pt（1pt = 1/72 inch）。</summary>
public readonly record struct PageSizePt(double Width, double Height)
{
    public static readonly PageSizePt A4 = new(595.276, 841.890);
    public static readonly PageSizePt A3 = new(841.890, 1190.551);
    public static readonly PageSizePt Letter = new(612, 792);
}

/// <summary>一页的渲染描述：已准备好写入 PDF 的图像数据流。</summary>
public sealed class PdfPageData
{
    /// <summary>编码后的图像字节（JPEG 原始字节，或 Flate 压缩后的像素）。</summary>
    public required byte[] Data { get; init; }
    /// <summary>图像像素宽。</summary>
    public required int PixelWidth { get; init; }
    /// <summary>图像像素高。</summary>
    public required int PixelHeight { get; init; }
    /// <summary>通道数：1 = DeviceGray，3 = DeviceRGB。</summary>
    public required int Components { get; init; }
    /// <summary>PDF 过滤器：/DCTDecode 或 /FlateDecode。</summary>
    public required string Filter { get; init; }
    /// <summary>顺时针旋转角度（0/90/180/270），写入 /Rotate。</summary>
    public int Rotate { get; init; }
    /// <summary>页面尺寸（pt）；为空则使用图像原始比例，长边映射为 A4 长边。</summary>
    public PageSizePt? PageSize { get; init; }
    /// <summary>页面四周留白（pt），图像按比例铺满可用区域。</summary>
    public double MarginPt { get; init; }
}

/// <summary>归一化裁剪区域，原点在图像左上角。</summary>
public readonly record struct CropRect(double X, double Y, double W, double H)
{
    public static readonly CropRect Full = new(0, 0, 1, 1);
    public bool IsFull => X <= 0.0001 && Y <= 0.0001 && W >= 0.9999 && H >= 0.9999;
}

/// <summary>
/// 零依赖 PDF 写入器。使用 PDF 1.4 子集，xref 表 + trailer。
/// JPEG 以 /DCTDecode 内嵌（不重编码，无损）；其他像素数据以 /FlateDecode 内嵌。
/// 旋转通过页面 /Rotate 属性表达，同样不触碰像素。裁剪由 PdfExporter 在像素级完成。
/// </summary>
public static class PdfWriter
{
    public static void Write(string path, IReadOnlyList<PdfPageData> pages, string? title = null)
    {
        if (pages.Count == 0) throw new ArgumentException("没有可写入的页面。", nameof(pages));

        // 对象编号：1 = Catalog，2 = Pages，之后每页 3 个对象（Page / Contents / Image）
        var objects = new List<byte[]>(2 + pages.Count * 3);
        var pageIds = new List<int>(pages.Count);

        objects.Add([]); // 占位：Catalog
        objects.Add([]); // 占位：Pages

        for (int i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            int pageId = 3 + i * 3;
            int contentId = pageId + 1;
            int imageId = pageId + 2;
            pageIds.Add(pageId);

            // ---- 计算页面尺寸与绘制矩形 ----
            // /Rotate 是阅读器「显示时」顺时针旋转整页，MediaBox 与内容流都处在未旋转的页面空间：
            // - 跟随原图：MediaBox 直接按原图像素比例生成，/Rotate 后显示尺寸自动互换；
            // - 固定纸张：A4/A3/Letter 表示「显示后的页面尺寸」，因此旋转 90/270 时需先交换 MediaBox 宽高。
            var pageSize = p.PageSize ?? DerivePageSize(p);
            if (p.PageSize is not null && p.Rotate % 180 != 0)
                pageSize = new PageSizePt(pageSize.Height, pageSize.Width);
            double margin = Math.Max(0, p.MarginPt);
            double availW = Math.Max(1, pageSize.Width - margin * 2);
            double availH = Math.Max(1, pageSize.Height - margin * 2);

            double scale = Math.Min(availW / p.PixelWidth, availH / p.PixelHeight);
            double drawW = p.PixelWidth * scale;
            double drawH = p.PixelHeight * scale;
            double drawX = margin + (availW - drawW) / 2.0;
            double drawY = margin + (availH - drawH) / 2.0;

            // ---- 构建内容流 ----
            string content = BuildContent(p, drawX, drawY, drawW, drawH);
            byte[] contentBytes = Encoding.ASCII.GetBytes(content);

            // ---- 页面对象 ----
            var sb = new StringBuilder();
            sb.Append("<< /Type /Page")
              .Append(" /Parent 2 0 R")
              .Append($" /MediaBox [0 0 {F(pageSize.Width)} {F(pageSize.Height)}]");
            if (p.Rotate % 360 != 0)
                sb.Append($" /Rotate {(p.Rotate % 360 + 360) % 360}");
            sb.Append($" /Resources << /XObject << /Im0 {imageId} 0 R >> /ProcSet [/PDF /ImageB /ImageC /ImageI] >>");
            sb.Append($" /Contents {contentId} 0 R >>");
            objects.Add(Encoding.ASCII.GetBytes(sb.ToString()));

            // ---- 内容流 ----
            var cs = new MemoryStream();
            var cw = new BinaryWriter(cs);
            cw.Write(Encoding.ASCII.GetBytes($"<< /Length {contentBytes.Length} >>\nstream\n"));
            cw.Write(contentBytes);
            cw.Write(Encoding.ASCII.GetBytes("endstream"));
            cw.Flush();
            objects.Add(cs.ToArray());

            // ---- 图像对象 ----
            var colorSpace = p.Components == 1 ? "/DeviceGray" : "/DeviceRGB";
            var header = $"<< /Type /XObject /Subtype /Image /Width {p.PixelWidth} /Height {p.PixelHeight} " +
                         $"/ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /{(p.Filter == "DCT" ? "DCTDecode" : "FlateDecode")} " +
                         $"/Length {p.Data.Length} >>\nstream\n";
            var is2 = new MemoryStream(p.Data.Length + header.Length + 16);
            var iw = new BinaryWriter(is2);
            iw.Write(Encoding.ASCII.GetBytes(header));
            iw.Write(p.Data);
            iw.Write(Encoding.ASCII.GetBytes("\nendstream"));
            iw.Flush();
            objects.Add(is2.ToArray());
        }

        objects[0] = Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>");
        objects[1] = Encoding.ASCII.GetBytes(
            $"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(" ", pageIds.ConvertAll(id => $"{id} 0 R"))}] >>");

        // ---- 组装文件 ----
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        void W(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b); }

        W("%PDF-1.4\n");
        fs.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]); // 二进制标记，提示这是二进制文件

        var offsets = new long[objects.Count + 1];
        for (int i = 0; i < objects.Count; i++)
        {
            offsets[i + 1] = fs.Position;
            W($"{i + 1} 0 obj\n");
            fs.Write(objects[i]);
            W("\nendobj\n");
        }

        long xrefPos = fs.Position;
        W($"xref\n0 {objects.Count + 1}\n");
        W("0000000000 65535 f \n");
        for (int i = 1; i <= objects.Count; i++)
            W($"{offsets[i]:D10} 00000 n \n");

        W($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R");

        if (!string.IsNullOrWhiteSpace(title))
        {
            W($" /Info << /Title {PdfTextString(title)} /Producer (Img2Pdf) >>");
        }
        else
        {
            W(" /Info << /Producer (Img2Pdf) >>");
        }
        W(" >>\n");
        W($"startxref\n{xrefPos}\n%%EOF\n");
    }

    /// <summary>根据未旋转的图像比例推导 MediaBox 尺寸：长边映射为 A4 长边。</summary>
    private static PageSizePt DerivePageSize(PdfPageData p)
    {
        const double longEdge = 841.89;
        double w = p.PixelWidth, h = p.PixelHeight;
        if (w >= h) return new PageSizePt(longEdge, longEdge * h / w);
        return new PageSizePt(longEdge * w / h, longEdge);
    }

    /// <summary>生成图像绘制指令：把图像缩放到 drawW × drawH 并平移到 drawX, drawY。</summary>
    private static string BuildContent(PdfPageData p, double drawX, double drawY, double drawW, double drawH)
    {
        return $"q\n{F(drawW)} 0 0 {F(drawH)} {F(drawX)} {F(drawY)} cm\n/Im0 Do\nQ\n";
    }

    private static string F(double v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>PDF 文本字符串（UTF-16BE 十六进制，带 BOM），正确处理中文等非 ASCII 字符。</summary>
    private static string PdfTextString(string s)
    {
        var sb = new StringBuilder("<FEFF", 6 + s.Length * 4);
        foreach (char ch in s) sb.Append(((int)ch).ToString("X4"));
        return sb.Append('>').ToString();
    }

    // ---------- 图像数据准备 ----------

    /// <summary>把原始像素（BGRA/RGBA 等已转为 8bpc 的 BGR 或 Gray）压缩成 Flate 流。</summary>
    public static byte[] FlateCompress(byte[] raw)
    {
        using var outMs = new MemoryStream(raw.Length / 2 + 64);
        // zlib 头：0x78 0x9C = deflate, 默认压缩
        outMs.WriteByte(0x78);
        outMs.WriteByte(0x9C);
        using (var ds = new DeflateStream(outMs, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(raw, 0, raw.Length);
        // Adler-32 校验
        uint a = 1, b = 0;
        foreach (byte by in raw)
        {
            a = (a + by) % 65521;
            b = (b + a) % 65521;
        }
        uint adler = (b << 16) | a;
        outMs.WriteByte((byte)(adler >> 24));
        outMs.WriteByte((byte)(adler >> 16));
        outMs.WriteByte((byte)(adler >> 8));
        outMs.WriteByte((byte)adler);
        return outMs.ToArray();
    }
}
