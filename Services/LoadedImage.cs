using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Img2Pdf;

/// <summary>单张图片在内存中的表示：保留原始字节，按需生成位图。</summary>
public sealed class LoadedImage
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required long FileSize { get; init; }
    public required int PixelWidth { get; init; }
    public required int PixelHeight { get; init; }
    /// <summary>原始文件字节；JPEG 可直接嵌入 PDF。</summary>
    public required byte[] OriginalBytes { get; init; }
    public required string Extension { get; init; }

    private BitmapFrame? _frame;
    public BitmapSource Thumbnail { get; init; } = null!;

    /// <summary>是否为可直接 DCTDecode 嵌入的 8bit 基线 JPEG。</summary>
    public bool IsBaselineJpeg { get; private init; }
    public bool IsProgressiveJpeg { get; private init; }

    public double AspectRatio => PixelHeight == 0 ? 1 : (double)PixelWidth / PixelHeight;

    public static LoadedImage Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("文件不存在", path);

        var fi = new FileInfo(path);
        byte[] bytes = File.ReadAllBytes(path);

        var decoder = BitmapDecoder.Create(
            new MemoryStream(bytes, writable: false),
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);

        var frame = decoder.Frames[0];
        bool isJpeg = decoder is JpegBitmapDecoder;

        bool progressive = false;
        if (isJpeg) progressive = DetectProgressive(bytes);

        var thumb = CreateThumbnail(frame, 320);

        return new LoadedImage
        {
            FilePath = path,
            FileName = fi.Name,
            FileSize = fi.Length,
            PixelWidth = frame.PixelWidth,
            PixelHeight = frame.PixelHeight,
            OriginalBytes = bytes,
            Extension = fi.Extension.ToLowerInvariant(),
            Thumbnail = thumb,
            IsBaselineJpeg = isJpeg && !progressive,
            IsProgressiveJpeg = progressive,
        };
    }

    /// <summary>获取全分辨率位图（用于预览和重新编码）。</summary>
    public BitmapSource GetFullBitmap()
    {
        if (_frame is null)
        {
            var frame = BitmapFrame.Create(
                new MemoryStream(OriginalBytes, writable: false),
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            // 冻结后可在导出后台线程安全访问（未冻结的 Freezable 绑定在创建它的 UI 线程）
            if (frame.CanFreeze) frame.Freeze();
            _frame = frame;
        }
        return _frame;
    }

    private static BitmapSource CreateThumbnail(BitmapSource src, int maxEdge)
    {
        double scale = Math.Min((double)maxEdge / src.PixelWidth, (double)maxEdge / src.PixelHeight);
        if (scale >= 1.0) scale = 1.0;
        var transformed = new TransformedBitmap(
            src, new ScaleTransform(scale, scale));
        var cloned = new WriteableBitmap(transformed);
        cloned.Freeze();
        return cloned;
    }

    /// <summary>扫描 JPEG 头判断是否渐进式（SOF2/SOF6/SOF10/SOF14）。</summary>
    private static bool DetectProgressive(byte[] d)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return false;
        int i = 2;
        while (i < d.Length - 1)
        {
            if (d[i] != 0xFF) { i++; continue; }
            byte m = d[i + 1];
            if (m == 0xD8 || m == 0xD9 || (m >= 0xD0 && m <= 0xD7) || m == 0x01) { i += 2; continue; }
            if (i + 3 >= d.Length) break;
            int len = (d[i + 2] << 8) | d[i + 3];
            if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                return m == 0xC2 || m == 0xC6 || m == 0xCA || m == 0xCE;
            i += 2 + len;
        }
        return false;
    }

    /// <summary>把位图转换成 PDF 可用的原始像素（RGB 或 Gray）与通道数。</summary>
    public static (byte[] raw, int components) ToPdfPixels(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        byte[] rgb;

        if (HasAlpha(source.Format))
        {
            // PDF 图像不支持透明：把透明区域合成到白色背景
            BitmapSource straight = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int stride4 = w * 4;
            var bgra = new byte[stride4 * h];
            straight.CopyPixels(bgra, stride4, 0);

            rgb = new byte[w * h * 3];
            for (int i = 0, j = 0; i < bgra.Length; i += 4, j += 3)
            {
                int a = bgra[i + 3];
                int inv = 255 - a;
                rgb[j] = (byte)((bgra[i + 2] * a + 255 * inv + 127) / 255);
                rgb[j + 1] = (byte)((bgra[i + 1] * a + 255 * inv + 127) / 255);
                rgb[j + 2] = (byte)((bgra[i] * a + 255 * inv + 127) / 255);
            }
        }
        else
        {
            BitmapSource src = source;
            if (src.Format != PixelFormats.Bgr24)
            {
                src = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
            }

            int stride = w * 3;
            var bgr = new byte[stride * h];
            src.CopyPixels(bgr, stride, 0);

            // PDF DeviceRGB 期望 RGB 顺序，这里做一次交换
            rgb = new byte[bgr.Length];
            for (int i = 0; i < bgr.Length; i += 3)
            {
                rgb[i] = bgr[i + 2];
                rgb[i + 1] = bgr[i + 1];
                rgb[i + 2] = bgr[i];
            }
        }

        // 若图像完全灰度，转为单通道以减小体积
        if (IsGrayscale(rgb))
        {
            var gray = new byte[w * h];
            for (int i = 0, j = 0; i < rgb.Length; i += 3, j++)
                gray[j] = rgb[i];
            return (gray, 1);
        }

        return (rgb, 3);
    }

    private static bool HasAlpha(PixelFormat format)
    {
        var masks = format.Masks;
        if (masks is null || masks.Count < 4) return false;
        foreach (byte b in masks[3].Mask)
            if (b != 0) return true;
        return false;
    }

    private static bool IsGrayscale(byte[] rgb)
    {
        // 先抽样快速排除彩色图（避免全量扫描拖慢大图），
        // 抽样通过后再全量确认，防止少量彩色像素被漏检导致误判为灰度。
        int step = Math.Max(3, (rgb.Length / 4096) / 3 * 3);
        for (int i = 0; i < rgb.Length - 2; i += step)
        {
            if (Math.Abs(rgb[i] - rgb[i + 1]) > 2 || Math.Abs(rgb[i + 1] - rgb[i + 2]) > 2)
                return false;
        }
        for (int i = 0; i < rgb.Length - 2; i += 3)
        {
            if (Math.Abs(rgb[i] - rgb[i + 1]) > 2 || Math.Abs(rgb[i + 1] - rgb[i + 2]) > 2)
                return false;
        }
        return true;
    }
}
