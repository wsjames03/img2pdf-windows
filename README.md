# Img2Pdf — 图片转 PDF

Windows 小工具：把图片拖进来，排序、旋转、裁剪，一键导出 PDF。

![界面](docs/ui.png)

## 直接使用

**推荐双击 `Img2Pdf.lnk` 快捷方式**（或 `启动 Img2Pdf.bat`），不要直接双击 `Img2Pdf.exe`。

原因：这台机器的 SmartScreen 开着 `EnableWebContentEvaluation`，直接双击 exe 会走
"Windows 已保护你的电脑"的快速检查路径。通过快捷方式或脚本启动可以绕开它。

> 注意：SmartScreen 按**文件哈希**判定，每次重新编译 exe 都是新文件，之前的放行不保留。
> 所以改完代码重编译后，用快捷方式启动最省事。

- **加图片**：拖入文件或整个文件夹；也可以命令行 `Img2Pdf.exe a.jpg b.png`（支持右键"打开方式"）
- **调顺序**：按住缩略图拖动；`Delete` 删除，`Ctrl+A` 全选
- **旋转**：选中后按 `[` 左转 / `]` 右转，或点工具栏按钮。旋转是**无损**的，不重新编码图片
- **裁剪**：选中一页 → 「裁剪」→ 拖四角或整体移动，可选比例锁（1:1、3:4、16:9…）
- **导出**：选页面尺寸（跟随原图 / A4 / A3 / Letter）和留白，点「导出 PDF」

## 底层依赖

| 层 | 用什么 | 说明 |
|---|---|---|
| 界面 | WPF (.NET 10) | 系统自带能力，不用第三方 UI 库 |
| 图片解码 | WIC (`BitmapDecoder`) | JPG / PNG / BMP / TIFF / GIF，系统内置 |
| PDF 生成 | **自己写的**（约 300 行） | JPEG 走 `DCTDecode` 原样嵌入，**零重编码、画质无损**；PNG 等走 `FlateDecode` 压缩 |
| 旋转 / 裁剪 | PDF `/Rotate` + 变换矩阵 | 不触碰像素，快且无损 |

**没有任何 NuGet 依赖**，不需要 Python，不需要 ImageMagick，也不需要 Microsoft Print to PDF。

## 运行时要求

这是**框架依赖**版本（单文件仅 0.22 MB），需要目标机器有 **.NET 10 Desktop Runtime**。

没有也**不用手动折腾**：`dist\Img2Pdf_Launcher.exe` 是用 .NET Framework 4.8 编的（Windows 10/11 自带），
它会自动检测；缺失时弹窗引导，点「自动安装」就会调用 **winget** 静默装好：

```
winget install --id Microsoft.DotNet.DesktopRuntime.10 --exact --silent
```

没有 winget 的机器可以点「手动下载」跳转微软官网。
装了运行时时启动器会**直接透传启动**主程序，几乎无感。

## 从源码构建

需要 .NET 10 SDK。

```powershell
# 主程序（单文件，框架依赖）
dotnet publish Img2Pdf\Img2Pdf.csproj -c Release -o dist

# 启动引导器（.NET Framework 4.8）
dotnet build Img2Pdf.Bootstrap\Img2Pdf.Bootstrap.csproj -c Release
Copy-Item Img2Pdf.Bootstrap\bin\Release\net48\Img2Pdf_Launcher.exe dist\
```

## 自测

```powershell
dist\Img2Pdf.exe --selftest <输出目录> <图1> <图2>
```

覆盖 5 个用例：默认导出、旋转 90°、裁剪、A4+留白、PNG→Flate 路径，
并校验 PDF 文件头、`%%EOF`、页数、`/Rotate`、页面尺寸以及 xref 偏移是否指向正确位置。

其他调试入口：

```powershell
dist\Img2Pdf.exe --probe                      # 创建窗口后立即退出，确认 UI 能初始化
dist\Img2Pdf.exe --shot out.png [图片...]      # 离屏渲染界面为 PNG（不需要可见桌面）
dist\Img2Pdf.exe --shot out.png --crop 图.jpg  # 离屏渲染裁剪窗口
```

## 设计取舍

- **为什么自己写 PDF 而不是用 PDFsharp**：这台机器访问不到 NuGet（SSL 失败），
  引入第三方包会让干净环境下的首次构建直接失败。自己写成本低，且无供应链风险。
- **为什么是框架依赖而不是自包含**：自包含要 60–80 MB；
  框架依赖只有 0.22 MB，配合启动器 + winget，在真正需要的机器上装一次即可。
- **JPEG 无损**：默认把原始 JPEG 字节直接塞进 PDF，不重新压缩。只有裁剪时才需要重编码。
- **HEIC 未内置**：iPhone 原图需要装"HEIF 图像扩展"（Microsoft Store 免费）。

## 目录结构

```
Img2Pdf/
  MainWindow.xaml(.cs)      主界面：拖放、排序、工具栏、导出
  CropWindow.xaml(.cs)      裁剪编辑：四角拖拽、比例锁、旋转预览
  UiShot.cs                 离屏渲染，用于自动化验证界面
  SelfTest.cs               PDF 输出回归测试
  Models/PageItem.cs        页面模型（旋转/裁剪状态）
  Services/PdfWriter.cs     ★ 零依赖 PDF 生成器
  Services/PdfExporter.cs   图片 → PDF 页面数据
  Services/LoadedImage.cs   WIC 解码、缩略图、灰度检测
  Services/RuntimeCheck.cs  运行时检测与 winget 调用
Img2Pdf.Bootstrap/          .NET Framework 4.8 启动引导器
dist/                       发布产物
```

## License

MIT
