using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Img2Pdf;

/// <summary>PDF 中一页的编辑状态。</summary>
public sealed class PageItem : INotifyPropertyChanged
{
    private int _rotate;
    private CropRect? _crop;
    private bool _isSelected;

    public required LoadedImage Image { get; init; }

    public string DisplayName => Image.FileName;

    /// <summary>顺时针旋转角度，0/90/180/270。</summary>
    public int Rotate
    {
        get => _rotate;
        set { _rotate = ((value % 360) + 360) % 360; OnPropertyChanged(); OnPropertyChanged(nameof(Thumbnail)); OnPropertyChanged(nameof(RotateLabel)); OnPropertyChanged(nameof(HasRotation)); }
    }

    /// <summary>裁剪区域（归一化，相对旋转后的预览图）。null 表示不裁剪。</summary>
    public CropRect? Crop
    {
        get => _crop;
        set
        {
            _crop = value;
            if (_crop is { } c && c.IsFull) _crop = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(HasCrop));
            OnPropertyChanged(nameof(CropLabel));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool HasCrop => _crop.HasValue && !_crop.Value.IsFull;
    public bool HasRotation => Rotate != 0;
    public string RotateLabel => Rotate == 0 ? "" : $"{Rotate}°";
    public string CropLabel => HasCrop ? "已裁剪" : "";

    private string _indexLabel = "";
    /// <summary>显示在缩略图左上角的页码。</summary>
    public string IndexLabel
    {
        get => _indexLabel;
        set { if (_indexLabel != value) { _indexLabel = value; OnPropertyChanged(); } }
    }

    /// <summary>缩略图，叠加旋转与裁剪效果。</summary>
    public ImageSource Thumbnail
    {
        get
        {
            BitmapSource src = Image.Thumbnail;

            // 裁剪框坐标是相对旋转后图像定义的，所以先旋转再裁剪
            if (Rotate % 360 != 0)
                src = new TransformedBitmap(src, new RotateTransform(Rotate));

            if (HasCrop)
            {
                var c = _crop!.Value;
                int x = (int)Math.Round(c.X * src.PixelWidth);
                int y = (int)Math.Round(c.Y * src.PixelHeight);
                int w = (int)Math.Round(c.W * src.PixelWidth);
                int h = (int)Math.Round(c.H * src.PixelHeight);
                x = Math.Clamp(x, 0, src.PixelWidth - 1);
                y = Math.Clamp(y, 0, src.PixelHeight - 1);
                w = Math.Max(1, Math.Min(w, src.PixelWidth - x));
                h = Math.Max(1, Math.Min(h, src.PixelHeight - y));
                src = new CroppedBitmap(src, new Int32Rect(x, y, w, h));
            }

            return src;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public enum PageSizeMode { Original, A4, A3, Letter }

/// <summary>导出设置。</summary>
public sealed class ExportOptions
{
    public PageSizeMode SizeMode { get; set; } = PageSizeMode.Original;
    public double MarginPt { get; set; } = 0;
}
