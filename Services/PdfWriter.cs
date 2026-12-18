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
    /// <summary>裁剪矩形（归一化 0..1，相对图像自身坐标）；null 表示不裁剪。</summary>
    public CropRect? Crop { get; init; }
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
/// 旋转与裁剪通过变换矩阵表达，同样不触碰像素。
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
            var pageSize = p.PageSize ?? DerivePageSize(p, 0);
            double margin = Math.Max(0, p.MarginPt);
            double availW = Math.Max(1, pageSize.Width - margin * 2);
            double availH = Math.Max(1, pageSize.Height - margin * 2);

            // 图像可见尺寸（考虑裁剪后再参与缩放）
            double visW = p.PixelWidth * (p.Crop?.W ?? 1.0);
            double visH = p.PixelHeight * (p.Crop?.H ?? 1.0);
            if (visW <= 0 || visH <= 0) { visW = p.PixelWidth; visH = p.PixelHeight; }

            double scale = Math.Min(availW / visW, availH / visH);
            double drawW = visW * scale;
            double drawH = visH * scale;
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
            W($" /Info << /Title ({EscapePdfString(title)}) /Producer (Img2Pdf) >>");
        }
        else
        {
            W(" /Info << /Producer (Img2Pdf) >>");
        }
        W(" >>\n");
        W($"startxref\n{xrefPos}\n%%EOF\n");
    }

    /// <summary>根据图像比例推导页面尺寸：长边映射为 A4 长边。</summary>
    private static PageSizePt DerivePageSize(PdfPageData p, double margin)
    {
        const double longEdge = 841.89;
        double w = p.PixelWidth, h = p.PixelHeight;
        // 旋转 90/270 时交换宽高
        if (p.Rotate % 180 != 0) (w, h) = (h, w);
        if (w >= h) return new PageSizePt(longEdge, longEdge * h / w);
        return new PageSizePt(longEdge * w / h, longEdge);
    }

    /// <summary>生成图像绘制指令：先按裁剪框缩放平移，再放置到页面。</summary>
    private static string BuildContent(PdfPageData p, double drawX, double drawY, double drawW, double drawH)
    {
        var sb = new StringBuilder();
        sb.Append("q\n");

        // 页面坐标系中放置图像：把它缩放到 drawW × drawH 并平移到 drawX,drawY
        sb.Append($"{F(drawW)} 0 0 {F(drawH)} {F(drawX)} {F(drawY)} cm\n");

        // 裁剪：用裁剪路径限制可见区域；裁剪框是图像内归一化矩形，需要在图像单位坐标系中处理。
        // 简化做法：整体缩放因子已经隐含在 cm 中，这里用 clip 在页面坐标里切。
        if (p.Crop is { } crop && !crop.IsFull)
        {
            double cx = drawX + crop.X * drawW;
            double cy = drawY + (1 - crop.Y - crop.H) * drawH;
            double cw = crop.W * drawW;
            double ch = crop.H * drawH;
            sb.Append($"{F(cx)} {F(cy)} {F(cw)} {F(ch)} re W n\n");
        }

        // 图像自身坐标系 0..1，铺满裁剪后可见区域
        // 通过单位变换映射到裁剪区
        double ix = 0, iy = 0, iw = 1, ih = 1;
        if (p.Crop is { } c && !c.IsFull)
        {
            ix = c.X; iy = 1 - c.Y - c.H; iw = c.W; ih = c.H;
        }
        sb.Append($"{F(iw)} 0 0 {F(ih)} {F(ix)} {F(iy)} cm\n");
        sb.Append("/Im0 Do\n");
        sb.Append("Q\n");
        return sb.ToString();
    }

    private static string F(double v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    private static string EscapePdfString(string s) =>
        s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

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
