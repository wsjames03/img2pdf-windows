# Changelog

## [1.3.1] - 2026-12-18

### Added
- `new-signing-cert.ps1`：在新电脑上生成 / 导入（PFX）/ 导出（PFX）MSIX 签名证书并更新 `signing\`
- `build-msix.ps1 -NewCert`：证书缺失时自动生成新证书后继续构建
- 证书缺失时输出原因与解决步骤提示；`.gitignore` 忽略 `*.pfx` 私钥文件

### Fixed
- MSIX 打包改为非单文件自包含发布（`PublishSingleFile=false`），修复在某些电脑上 `--probe` / 启动时因向 TEMP 解压原生 DLL 失败而退出（`0x8000809F` / `0x800080A0`，退出码 -2147450720）的问题
- `--probe` 失败时输出十六进制错误码与排查提示

## [1.3.0] - 2026-12-18

### Fixed
- 旋转页面的 PDF 页面方向错误：`/Rotate` 与 MediaBox 宽高被重复交换，导致「跟随原图」旋转后页面方向不对、A4 等固定尺寸旋转后显示为横向
- 裁剪比例锁失效：拖动底角不保持比例、拖动顶角时锚点跟着移动
- 改变裁剪窗口大小时裁剪框未随图像重新布局，停留在旧像素位置
- 导出时后台线程访问 UI 线程创建的全尺寸位图可能抛出跨线程异常
- CMYK JPEG 被误按 DeviceRGB 直嵌导致颜色错乱（现改用 WIC 解码为 RGB）
- 透明 PNG 的透明区域未合成白色背景，导出后变黑
- 导出 PDF 的标题含中文时被写成 `?`（改用 UTF-16BE 字符串）
- 打包脚本：`-OutputDir` 指向仓库根或盘符根时会清空该目录，增加防护
- 打包脚本在未安装 Windows SDK 时自动下载 `Microsoft.Windows.SDK.BuildTools`（含 makeappx/signtool）
- 打包脚本构建前显示版本/输出路径/证书等信息并等待回车确认（`-Yes` 可跳过）

### Changed
- 移除遗留未使用的 `RuntimeCheck.cs` 与 `PdfPageData` 中已不生效的裁剪字段
- `--selftest` 增加旋转页 MediaBox 方向校验与 A4+旋转用例

## [1.2.0] - 2026-12-18

### Changed
- 应用名、窗口标题、开始菜单快捷方式统一为「图片转PDF小工具」
- MSIX 改为**自包含单文件**发布（自带 .NET 运行时，约 54 MB），包内只保留 `Img2Pdf.exe` 一个可执行文件，清单入口直指主程序
- MSIX 支持覆盖安装：同一 `Identity Name` + 同一签名证书 + 版本号递增即可原地升级

### Fixed
- 启动时弹出两个窗口（`App.xaml` 的 `StartupUri` 与 `OnStartup` 手动建窗重复）
- 导出时旋转与裁剪的坐标不一致（裁剪框定义在旋转后坐标系，导出前逆旋转映射回原图再裁剪）
- 列表拖拽排序插入位置索引计算错误
- 灰度检测抽样可能漏检少量彩色像素导致误判

### Added
- `build-msix.ps1` 一键构建/签名/打包/分发脚本
- README 重写为新版技术路线说明

## [1.1.0] - 2026-12-18

### Changed
- 更名为「图片转PDF小工具」
- 引入自签名 MSIX 打包与分发（附 `install-cert.bat` 一键信任证书）

## [1.0.0] - 2026-12-18

### Added
- 初版：图片拖拽/文件夹添加、自然排序、列表拖拽排序
- 无损旋转（PDF `/Rotate`）与裁剪（四角拖拽、比例锁）
- 自研零依赖 PDF 生成器：JPEG 原样内嵌（`/DCTDecode`），其他走 `FlateDecode`
- 导出页面尺寸（原图/A4/A3/Letter）与留白选项
- 内置 `--selftest` / `--probe` / `--shot` 调试与回归测试