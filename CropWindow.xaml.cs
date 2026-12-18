using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Img2Pdf;

/// <summary>裁剪编辑窗口：在旋转后的预览图上框选区域，输出归一化裁剪框。</summary>
public partial class CropWindow : Window
{
    private readonly LoadedImage _image;

    private BitmapSource? _rotated;          // 当前旋转后的位图（预览用）
    private Rect _imageRect;                // 图像在 Canvas 中的显示矩形
    private Rect _cropRect;                 // 当前裁剪框（Canvas 坐标）
    private double _ratio;                  // 锁定比例，0 = 自由

    private enum DragMode { None, Move, TL, TR, BL, BR }
    private DragMode _drag = DragMode.None;
    private Point _dragStart;
    private Rect _dragStartRect;

    public int ResultRotate { get; private set; }
    public CropRect? ResultCrop { get; private set; }

    public CropWindow(LoadedImage image, int rotate, CropRect? crop)
    {
        InitializeComponent();
        _image = image;
        ResultRotate = rotate;

        ApplyRotation(rotate);
        Loaded += (_, _) => InitializeCropRect(crop);
    }

    // ---------- 旋转 ----------

    private void ApplyRotation(int deg)
    {
        deg = ((deg % 360) + 360) % 360;
        var src = _image.GetFullBitmap();
        _rotated = deg switch
        {
            90 => new TransformedBitmap(src, new RotateTransform(90)),
            180 => new TransformedBitmap(src, new RotateTransform(180)),
            270 => new TransformedBitmap(src, new RotateTransform(270)),
            _ => src,
        };
        _rotated.Freeze();
        Img.Source = _rotated;
        ResultRotate = deg;

        if (IsLoaded) Relayout(keepCrop: false);
    }

    private void RotL_Click(object sender, RoutedEventArgs e) => ApplyRotation(ResultRotate - 90);
    private void RotR_Click(object sender, RoutedEventArgs e) => ApplyRotation(ResultRotate + 90);

    // ---------- 布局 ----------

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => Relayout(keepCrop: true);

    private void Relayout(bool keepCrop)
    {
        double availW = Stage.ActualWidth, availH = Stage.ActualHeight;
        if (availW < 20 || availH < 20 || _rotated == null) return;

        // 窗口缩放时按归一化坐标保留裁剪框，避免它停在旧布局的像素位置
        CropRect? keep = null;
        if (keepCrop && _imageRect.Width > 1 && _imageRect.Height > 1 &&
            _cropRect.Width > 0 && _cropRect.Height > 0)
        {
            keep = new CropRect(
                (_cropRect.X - _imageRect.X) / _imageRect.Width,
                (_cropRect.Y - _imageRect.Y) / _imageRect.Height,
                _cropRect.Width / _imageRect.Width,
                _cropRect.Height / _imageRect.Height);
        }

        double s = Math.Min(availW / _rotated.PixelWidth, availH / _rotated.PixelHeight);
        s = Math.Min(s, 3.0); // 小图不要过度放大
        double w = _rotated.PixelWidth * s, h = _rotated.PixelHeight * s;
        double x = (availW - w) / 2, y = (availH - h) / 2;

        _imageRect = new Rect(x, y, w, h);

        Canvas.SetLeft(ImageLayer, x);
        Canvas.SetTop(ImageLayer, y);
        ImageLayer.Width = w;
        ImageLayer.Height = h;

        if (keep is { } k)
        {
            _cropRect = new Rect(
                _imageRect.X + k.X * _imageRect.Width,
                _imageRect.Y + k.Y * _imageRect.Height,
                k.W * _imageRect.Width,
                k.H * _imageRect.Height);
        }
        else
        {
            _cropRect = _imageRect;
        }

        UpdateVisuals();
    }

    private void InitializeCropRect(CropRect? crop)
    {
        Relayout(keepCrop: false);
        if (crop is { } c && !c.IsFull)
        {
            _cropRect = new Rect(
                _imageRect.X + c.X * _imageRect.Width,
                _imageRect.Y + c.Y * _imageRect.Height,
                c.W * _imageRect.Width,
                c.H * _imageRect.Height);
        }
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        double x = _cropRect.X, y = _cropRect.Y, w = _cropRect.Width, h = _cropRect.Height;

        Canvas.SetLeft(CropRect, x); Canvas.SetTop(CropRect, y);
        CropRect.Width = w; CropRect.Height = h;

        // 四块遮罩
        SetRect(ShadeTop, _imageRect.X, _imageRect.Y, _imageRect.Width, Math.Max(0, y - _imageRect.Y));
        SetRect(ShadeBottom, _imageRect.X, y + h, _imageRect.Width, Math.Max(0, _imageRect.Bottom - (y + h)));
        SetRect(ShadeLeft, _imageRect.X, y, Math.Max(0, x - _imageRect.X), h);
        SetRect(ShadeRight, x + w, y, Math.Max(0, _imageRect.Right - (x + w)), h);

        // 三分线
        SetLine(GridV1, x + w / 3, y, x + w / 3, y + h);
        SetLine(GridV2, x + w * 2 / 3, y, x + w * 2 / 3, y + h);
        SetLine(GridH1, x, y + h / 3, x + w, y + h / 3);
        SetLine(GridH2, x, y + h * 2 / 3, x + w, y + h * 2 / 3);

        // 手柄
        PlaceHandle(HandleTL, x, y);
        PlaceHandle(HandleTR, x + w, y);
        PlaceHandle(HandleBL, x, y + h);
        PlaceHandle(HandleBR, x + w, y + h);

        double pctW = _imageRect.Width > 0 ? w / _imageRect.Width * 100 : 0;
        double pctH = _imageRect.Height > 0 ? h / _imageRect.Height * 100 : 0;
        TxtInfo.Text = $"{pctW:0.#}% × {pctH:0.#}%   ({w:0}×{h:0} px)";
    }

    private static void SetRect(Rectangle r, double x, double y, double w, double h)
    {
        Canvas.SetLeft(r, x); Canvas.SetTop(r, y);
        r.Width = Math.Max(0, w); r.Height = Math.Max(0, h);
        r.Visibility = (w <= 0.01 || h <= 0.01) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void SetLine(Line l, double x1, double y1, double x2, double y2)
    {
        l.X1 = x1; l.Y1 = y1; l.X2 = x2; l.Y2 = y2;
    }

    private void PlaceHandle(FrameworkElement h, double cx, double cy)
    {
        Canvas.SetLeft(h, cx - h.Width / 2);
        Canvas.SetTop(h, cy - h.Height / 2);
    }

    // ---------- 拖拽 ----------

    private void Handle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag as string;
        var mode = tag switch
        {
            "TL" => DragMode.TL,
            "TR" => DragMode.TR,
            "BL" => DragMode.BL,
            "BR" => DragMode.BR,
            _ => DragMode.None,
        };
        StartDrag(mode, e);
    }

    private void CropRect_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => StartDrag(DragMode.Move, e);

    private void StartDrag(DragMode mode, MouseButtonEventArgs e)
    {
        if (mode == DragMode.None) return;
        _drag = mode;
        _dragStart = e.GetPosition(Stage);
        _dragStartRect = _cropRect;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == DragMode.None) return;

        var p = e.GetPosition(Stage);
        double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
        var r = _dragStartRect;
        const double minSize = 24;

        if (_drag == DragMode.Move)
        {
            double nx = Clamp(r.X + dx, _imageRect.X, _imageRect.Right - r.Width);
            double ny = Clamp(r.Y + dy, _imageRect.Y, _imageRect.Bottom - r.Height);
            _cropRect = new Rect(nx, ny, r.Width, r.Height);
        }
        else
        {
            double left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;

            if (_drag is DragMode.TL or DragMode.BL) left = Clamp(r.Left + dx, _imageRect.Left, right - minSize);
            if (_drag is DragMode.TR or DragMode.BR) right = Clamp(r.Right + dx, left + minSize, _imageRect.Right);
            if (_drag is DragMode.TL or DragMode.TR) top = Clamp(r.Top + dy, _imageRect.Top, bottom - minSize);
            if (_drag is DragMode.BL or DragMode.BR) bottom = Clamp(r.Bottom + dy, top + minSize, _imageRect.Bottom);

            if (_ratio > 0)
                ApplyRatio(ref left, ref top, ref right, ref bottom);

            _cropRect = new Rect(left, top, right - left, bottom - top);
        }

        UpdateVisuals();
    }

    private void ApplyRatio(ref double left, ref double top, ref double right, ref double bottom)
    {
        double w = right - left, h = bottom - top;
        if (w <= 0 || h <= 0) return;

        // 在鼠标给出的候选框内缩到目标比例，再从被拖动的角向对角方向收缩，
        // 这样对角（锚点）保持不动，且结果不会越出图像范围。
        if (w / h > _ratio) w = h * _ratio;
        else h = w / _ratio;

        switch (_drag)
        {
            case DragMode.TL: // 锚定右下角
                left = right - w;
                top = bottom - h;
                break;
            case DragMode.TR: // 锚定左下角
                right = left + w;
                top = bottom - h;
                break;
            case DragMode.BL: // 锚定右上角
                left = right - w;
                bottom = top + h;
                break;
            case DragMode.BR: // 锚定左上角
                right = left + w;
                bottom = top + h;
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag != DragMode.None)
        {
            _drag = DragMode.None;
            ReleaseMouseCapture();
        }
    }

    private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);

    // ---------- 按钮 ----------

    private void ResetCrop_Click(object sender, RoutedEventArgs e)
    {
        _cropRect = _imageRect;
        UpdateVisuals();
    }

    private void CmbRatio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbRatio?.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        _ratio = double.TryParse(tag, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_imageRect.Width <= 0 || _imageRect.Height <= 0) { DialogResult = false; return; }

        double nx = (_cropRect.X - _imageRect.X) / _imageRect.Width;
        double ny = (_cropRect.Y - _imageRect.Y) / _imageRect.Height;
        double nw = _cropRect.Width / _imageRect.Width;
        double nh = _cropRect.Height / _imageRect.Height;

        nx = Clamp(nx, 0, 1); ny = Clamp(ny, 0, 1);
        nw = Clamp(nw, 0.01, 1 - nx); nh = Clamp(nh, 0.01, 1 - ny);

        var c = new CropRect(nx, ny, nw, nh);
        ResultCrop = c.IsFull ? null : c;
        DialogResult = true;
    }
}
