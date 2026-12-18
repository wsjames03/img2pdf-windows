using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Img2Pdf;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<PageItem> _pages = [];
    private Point _dragStartPoint;
    private PageItem? _dragSource;

    private static readonly string[] SupportedExt =
        [".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".gif", ".jfif"];

    public MainWindow()
    {
        InitializeComponent();
        ListPages.ItemsSource = _pages;
        _pages.CollectionChanged += Pages_CollectionChanged;
        Title = $"Img2Pdf — 图片转 PDF  (v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)})";

        Loaded += (_, _) =>
        {
            UpdateEmptyState();
            SetStatus("就绪。把图片拖进来，或用「添加图片」选择文件。");
        };
    }

    private void Pages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        for (int i = 0; i < _pages.Count; i++)
            _pages[i].IndexLabel = (i + 1).ToString();
        UpdateEmptyState();
        UpdateCount();
    }

    private void UpdateEmptyState()
    {
        bool empty = _pages.Count == 0;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ListPages.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        BtnExport.IsEnabled = !empty;
        BtnClear.IsEnabled = !empty;
    }

    private void UpdateCount()
    {
        long bytes = _pages.Sum(p => p.Image.FileSize);
        TxtCount.Text = _pages.Count == 0
            ? ""
            : $"共 {_pages.Count} 页 · 原图 {bytes / 1024.0 / 1024.0:0.#} MB";
    }

    private void SetStatus(string s) => TxtStatus.Text = s;

    /// <summary>供命令行参数调用。</summary>
    public void AddFilesFromArgs(IEnumerable<string> paths) => AddFiles(paths);

    /// <summary>供自动化探针读取/修改页面状态。</summary>
    public IList<PageItem> Pages => _pages;

    // ================= 添加图片 =================

    private void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择图片",
            Multiselect = true,
            Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif;*.jfif|所有文件|*.*",
            // 与保存对话框同理：目录被重定向时旧式校验会误判
            CheckPathExists = false,
            ValidateNames = false,
        };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        if (_pages.Count == 0) return;
        if (MessageBox.Show(this, $"确定要清空全部 {_pages.Count} 页吗？", "清空",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _pages.Clear();
        SetStatus("已清空。");
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
                files.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories));
            else if (File.Exists(p))
                files.Add(p);
        }

        var images = files
            .Where(f => SupportedExt.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, NaturalComparer.Instance)
            .ToList();

        if (images.Count == 0)
        {
            SetStatus("没有找到支持的图片文件。");
            return;
        }

        int ok = 0, fail = 0;
        var errors = new List<string>();
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (var f in images)
            {
                try
                {
                    var img = LoadedImage.Load(f);
                    _pages.Add(new PageItem { Image = img });
                    ok++;
                }
                catch (Exception ex)
                {
                    fail++;
                    errors.Add($"{Path.GetFileName(f)}: {ex.Message}");
                }
            }
        }
        finally { Mouse.OverrideCursor = null; }

        SetStatus(fail == 0
            ? $"已添加 {ok} 张图片。"
            : $"已添加 {ok} 张，{fail} 张失败：{string.Join("；", errors.Take(3))}");
    }

    // ================= 窗口级拖放 =================

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private void Window_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var paths = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        AddFiles(paths);
        e.Handled = true;
    }

    // ================= 列表内拖拽排序 =================

    private void ListPages_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(ListPages);
        _dragSource = FindAncestor<FrameworkElement>(e.OriginalSource as DependencyObject)
            ?.DataContext as PageItem;
    }

    private void ListPages_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragSource is null) return;

        var p = e.GetPosition(ListPages);
        if (Math.Abs(p.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var data = new DataObject("Img2Pdf.Page", _dragSource);
        try { DragDrop.DoDragDrop(ListPages, data, DragDropEffects.Move); }
        finally { _dragSource = null; }
    }

    private void ListPages_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("Img2Pdf.Page")) { e.Effects = DragDropEffects.Move; e.Handled = true; }
    }

    private void ListPages_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("Img2Pdf.Page")) return;

        if (e.Data.GetData("Img2Pdf.Page") is not PageItem src) return;
        var targetEl = FindAncestor<FrameworkElement>(e.OriginalSource as DependencyObject);
        var target = targetEl?.DataContext as PageItem;

        int from = _pages.IndexOf(src);
        if (from < 0) return;

        int to;
        if (target is null || target == src)
        {
            if (target is null) to = _pages.Count - 1; // 拖到空白处 → 末尾
            else { e.Handled = true; return; }          // 拖回自身 → 不动
        }
        else
        {
            int t = _pages.IndexOf(target);
            if (t < 0) { e.Handled = true; return; }
            // 移除 src 后目标卡片的索引（src 在目标之前时会左移一位）
            int tAfter = from < t ? t - 1 : t;
            // 落在目标卡片右半边 → 插到其后，否则插到其前
            bool after = e.GetPosition(targetEl).X > targetEl!.ActualWidth / 2;
            to = after ? tAfter + 1 : tAfter;
        }
        to = Math.Clamp(to, 0, _pages.Count - 1);

        if (to != from)
        {
            _pages.Move(from, to);
            ListPages.SelectedItem = src;
            SetStatus($"已将「{src.DisplayName}」移动到第 {to + 1} 页。");
        }
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    // ================= 选择与操作 =================

    private void ListPages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        bool any = ListPages.SelectedItems.Count > 0;
        BtnRotateL.IsEnabled = any;
        BtnRotateR.IsEnabled = any;
        BtnCrop.IsEnabled = any;
        BtnReset.IsEnabled = any;
    }

    private List<PageItem> SelectedPages => ListPages.SelectedItems.Cast<PageItem>().ToList();

    private void BtnRotateL_Click(object sender, RoutedEventArgs e) => RotateSelected(-90);
    private void BtnRotateR_Click(object sender, RoutedEventArgs e) => RotateSelected(90);

    private void RotateSelected(int delta)
    {
        var sel = SelectedPages;
        if (sel.Count == 0) return;
        foreach (var p in sel) p.Rotate += delta;
        SetStatus($"已旋转 {sel.Count} 页（{(delta > 0 ? "顺时针" : "逆时针")} 90°）。");
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        var sel = SelectedPages;
        if (sel.Count == 0) return;
        foreach (var p in sel) { p.Rotate = 0; p.Crop = null; }
        SetStatus($"已还原 {sel.Count} 页的旋转与裁剪。");
    }

    private void BtnCrop_Click(object sender, RoutedEventArgs e)
    {
        var sel = SelectedPages;
        if (sel.Count != 1)
        {
            MessageBox.Show(this, "请选择一页后再裁剪。", "裁剪", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var page = sel[0];
        var win = new CropWindow(page.Image, page.Rotate, page.Crop) { Owner = this };
        if (win.ShowDialog() == true)
        {
            page.Rotate = win.ResultRotate;
            page.Crop = win.ResultCrop;
            SetStatus($"「{page.DisplayName}」已裁剪。");
        }
    }

    private void ListPages_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            var sel = SelectedPages;
            if (sel.Count == 0) return;
            int idx = _pages.IndexOf(sel[0]);
            foreach (var p in sel) _pages.Remove(p);
            if (_pages.Count > 0) ListPages.SelectedIndex = Math.Min(idx, _pages.Count - 1);
            SetStatus($"已移除 {sel.Count} 页。");
            e.Handled = true;
        }
        else if (e.Key == Key.OemOpenBrackets) { RotateSelected(-90); e.Handled = true; }
        else if (e.Key == Key.OemCloseBrackets) { RotateSelected(90); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ListPages.SelectAll();
            e.Handled = true;
        }
    }

    // ================= 导出 =================

    private ExportOptions BuildOptions()
    {
        var sizeMode = PageSizeMode.Original;
        if (CmbSize.SelectedItem is ComboBoxItem { Tag: string tag })
            sizeMode = tag switch
            {
                "A4" => PageSizeMode.A4,
                "A3" => PageSizeMode.A3,
                "Letter" => PageSizeMode.Letter,
                _ => PageSizeMode.Original,
            };

        double margin = 0;
        if (CmbMargin.SelectedItem is ComboBoxItem { Tag: string mt })
            double.TryParse(mt, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out margin);

        return new ExportOptions { SizeMode = sizeMode, MarginPt = margin };
    }

    private async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_pages.Count == 0) return;

        var dlg = new SaveFileDialog
        {
            Title = "导出 PDF",
            Filter = "PDF 文件|*.pdf",
            FileName = SuggestFileName(),
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            // ↓↓ 关键：关闭旧式路径校验。
            // 当「文档」「桌面」被重定向到其他盘（如 D:\Users\...）而 C:\Users\... 下的同名
            // 目录也存在时，IFileDialog 的旧式校验会拿错基准目录，误报
            // “你没有权限在此位置保存文件”。这两项默认 true，是本次报错的根因。
            CheckPathExists = false,
            ValidateNames = false,
        };

        // 给一个确定可写的初始目录，避免对话框停在重定向的历史位置上
        string? preferred = PreferredExportDirectory();
        if (preferred is not null) dlg.InitialDirectory = preferred;

        if (dlg.ShowDialog(this) != true) return;

        string outPath = dlg.FileName;

        // 兜底：目标目录不存在则尝试创建；不可写则自动回落到用户文档目录
        string? resolved = EnsureWritableTarget(dlg.FileName);
        if (resolved is null)
        {
            MessageBox.Show(this,
                "所有候选位置都无法写入。\n\n请换一个保存位置，或检查杀毒软件是否拦截了本程序。",
                "导出 PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        outPath = resolved;

        var opts = BuildOptions();
        var snapshot = _pages.ToList();

        BtnExport.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = false;
        Progress.Minimum = 0;
        Progress.Maximum = snapshot.Count;

        try
        {
            await Task.Run(() =>
                PdfExporter.Export(snapshot, outPath, opts,
                    (i, total, name) => Dispatcher.Invoke(() =>
                    {
                        Progress.Value = i;
                        SetStatus($"正在导出 {i}/{total}：{name}");
                    })));
            Progress.Value = Progress.Maximum;
            SetStatus($"导出完成：{outPath}");

            var fi = new FileInfo(outPath);
            MessageBox.Show(this,
                $"已生成 {snapshot.Count} 页 PDF\n{outPath}\n\n大小：{fi.Length / 1024.0 / 1024.0:0.##} MB",
                "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);

            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(outPath) { UseShellExecute = true }); }
            catch { /* 打开失败不影响导出 */ }
        }
        catch (Exception ex)
        {
            SetStatus("导出失败：" + ex.Message);
            MessageBox.Show(this, "导出失败：\n" + ex.Message + "\n\n" + ex.StackTrace,
                "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnExport.IsEnabled = _pages.Count > 0;
            Progress.Visibility = Visibility.Collapsed;
        }
    }

    private string SuggestFileName()
    {
        var first = _pages.FirstOrDefault();
        string baseName = first is null ? "合并" : Path.GetFileNameWithoutExtension(first.DisplayName);
        // 去掉微信自动加的前缀噪音
        baseName = baseName.Replace("微信图片_", "").Trim();
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "合并";
        if (baseName.Length > 40) baseName = baseName[..40];
        return $"{baseName}.pdf";
    }

    /// <summary>挑选一个确定可写的初始目录（桌面/文档可能被重定向，逐个探测）。</summary>
    private static string? PreferredExportDirectory()
    {
        var candidates = new List<string?>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        return candidates.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d) && CanWrite(d!));
    }

    /// <summary>探测目录是否可写（真实创建再删除一个临时文件）。</summary>
    private static bool CanWrite(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            string probe = Path.Combine(dir, $".wtest_{Guid.NewGuid():N}.tmp");
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                fs.WriteByte(0);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// 确保目标路径可写：目录不存在则创建；不可写则回落到文档/桌面。返回 null 表示全部失败。
    /// </summary>
    private static string? EnsureWritableTarget(string outPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (!Directory.Exists(dir))
                {
                    try { Directory.CreateDirectory(dir); } catch { }
                }
                if (Directory.Exists(dir) && CanWrite(dir)) return outPath;
            }
        }
        catch { }

        // 回落：同名文件写到文档目录，然后提示用户
        string name = Path.GetFileName(outPath);
        foreach (var sp in new[]
                 {
                     Environment.SpecialFolder.MyDocuments,
                     Environment.SpecialFolder.Desktop,
                     Environment.SpecialFolder.UserProfile,
                 })
        {
            string? d = Environment.GetFolderPath(sp);
            if (string.IsNullOrWhiteSpace(d) || !CanWrite(d)) continue;
            string alt = Path.Combine(d, name);
            MessageBox.Show(
                $"原位置无法写入：\n{outPath}\n\n已改为保存到：\n{alt}",
                "导出 PDF", MessageBoxButton.OK, MessageBoxImage.Information);
            return alt;
        }
        return null;
    }
}

/// <summary>按自然顺序排序文件名（2 在 10 之前）。</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        if (a is null || b is null) return string.CompareOrdinal(a, b);
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                int cmp = na.Length.CompareTo(nb.Length);
                if (cmp != 0) return cmp;
                cmp = string.CompareOrdinal(na, nb);
                if (cmp != 0) return cmp;
            }
            else
            {
                int cmp = a[i].CompareTo(b[j]);
                if (cmp != 0) return cmp;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
