# 图片转PDF小工具（img2pdf-windows）

> 仓库名 `img2pdf-windows`；程序集/进程内部名沿用 `Img2Pdf`。

Windows 桌面小工具：把图片拖进来，排序、旋转、裁剪，一键导出 PDF。

WPF + .NET 10，**零第三方 NuGet 依赖**，PDF 生成器自研；打包为自签名 **MSIX** 安装包分发给他人，支持覆盖升级。

---

## 功能

| 功能 | 说明 |
| --- | --- |
| 添加图片 | 拖入文件/文件夹（递归扫描）；「添加图片」对话框；命令行 `Img2Pdf.exe a.jpg b.png`；支持 JPG/PNG/BMP/TIF/GIF/JFIF，按**自然顺序**排序（2 在 10 之前） |
| 排序 | 列表内拖动卡片调整顺序（落左半边插前、右半边插后，拖到空白处移到末尾）；`Delete` 删除，`Ctrl+A` 全选 |
| 旋转 | 选中后按 `[` / `]` 或工具栏按钮，顺时针/逆时针 90°；**不触碰像素**，以 PDF `/Rotate` 实现 |
| 裁剪 | 弹窗编辑：拖四角或整体移动、三分线、比例锁（1:1 / 3:4 / 4:3 / 2:3 / 16:9）；裁剪框存归一化坐标，并与旋转联动（先旋转后裁剪） |
| 还原 | 还原所选页面的旋转与裁剪 |
| 导出 PDF | 页面尺寸（跟随原图 / A4 / A3 / Letter）+ 留白；后台线程导出并显示进度，完成后自动打开 |
| 画质 | 基线 JPEG 且未裁剪时把原始字节**原样嵌入**（`/DCTDecode`，零重编码、无损）；其他情况转像素（自动灰度检测）后 `FlateDecode` 压缩 |
| 容错 | 打开/保存对话框关闭旧式路径校验，规避目录重定向导致的“无权限”误报；目标不可写自动回落到文档/桌面；崩溃日志写入 `%LOCALAPPDATA%\Img2Pdf\crash.log` |

---

## 技术路线

| 层 | 方案 | 说明 |
| --- | --- | --- |
| 界面 | WPF（`net10.0-windows`, `UseWPF`） | 系统自带能力，无第三方 UI 库 |
| 图片解码 | WIC（`BitmapDecoder` / `BitmapFrame`） | 系统内置编解码器 |
| PDF 生成 | 自研 `Services/PdfWriter.cs` | PDF 1.4 子集：Catalog/Pages/Page/Contents/Image + xref + trailer；`/DCTDecode` 嵌 JPEG、`/FlateDecode` 嵌像素（自带 zlib 头与 Adler-32）；旋转用 `/Rotate`（不触碰像素，MediaBox 保持未旋转坐标）；裁剪在像素级 `CroppedBitmap` 后写入 |
| 发布 | `dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=false` | 自包含发布（自带 .NET 运行时），目标机器**无需安装任何依赖**，无需启动器；MSIX 内打包完整输出目录（不压缩成单文件自解压，避免运行时写 TEMP 解压原生 DLL 失败） |
| 分发 | 自签名 **MSIX**（Full Trust） | 清单入口直接指向 `Img2Pdf.exe`；开始菜单快捷方式名 = 清单 DisplayName「图片转PDF小工具」 |
| 信任 | 自签名代码签名证书 | 首次使用需把证书装到**本地计算机 → 受信任的人**（`LocalMachine\TrustedPeople`，需管理员/UAC 一次）；之后此证书签名的新版本直接安装 |
| 覆盖升级 | 同 `Identity Name` + 同 `Publisher` + 同签名证书 + 版本号递增 | 新 `.msix` 双击即原地升级，无需重装证书 |

几个关键设计点（踩过的坑）：

- **只有一个 exe**：MSIX 清单 `Executable` 直接指向 `Img2Pdf.exe`，包内不放额外启动器，避免多进程/多窗口。
- **不要同时用 `StartupUri` 和 `OnStartup` 手动建窗**：`App.xaml` 不设 `StartupUri`，窗口统一由 `App.OnStartup` 创建（这样才能同时支持命令行传文件、`--probe`、`--shot`），否则一次启动会弹出两个窗口。
- **证书信任库**：MSIX 部署只认本地计算机信任库，把证书装到当前用户信任库会报 `0x800B0109`。
- **裁剪坐标**：裁剪框定义在「旋转后」的预览图坐标系，导出前逆旋转映射回原图坐标系再裁剪像素，最后靠 `/Rotate` 旋转。

---

## 目录结构

```
Img2Pdf/
  App.xaml(.cs)             入口：全局异常兜底；--selftest / --shot / --probe CLI 模式；无 StartupUri
  MainWindow.xaml(.cs)      主界面：拖放、拖拽排序、快捷键、导出流程、自然排序
  CropWindow.xaml(.cs)      裁剪编辑：四角拖拽、比例锁、旋转预览
  Models/PageItem.cs        页面模型（旋转/裁剪状态）、导出选项
  Services/PdfWriter.cs     零依赖 PDF 生成器
  Services/PdfExporter.cs   页面 → PDF 数据（JPEG 直嵌 / 像素 Flate；裁剪坐标映射）
  Services/LoadedImage.cs   WIC 解码、缩略图、渐进式 JPEG 检测、灰度检测
  SelfTest.cs               --selftest 回归测试（PDF 结构 + 旋转/裁剪/尺寸/PNG 用例）
  UiShot.cs                 --shot 离屏渲染界面为 PNG
  msix/AppxManifest.xml     MSIX 清单模板（版本号、Publisher 由脚本动态填入）
  msix/Assets/              磁贴图标（脚本在缺失时自动生成）
  build-msix.ps1            一键构建 + 签名 + 打包 + 生成分发目录
  README.md
```

---

## 开发与本地运行

需要 **.NET 10 SDK**。

```powershell
dotnet build Img2Pdf.csproj
dotnet run --project Img2Pdf.csproj -- a.jpg b.png
```

直接运行输出目录下的 `Img2Pdf.exe` 也能启动（开发时是框架依赖版，需要本机有 .NET 10 Desktop Runtime）。

---

## 打包构建（MSIX）

### 前置条件

- .NET 10 SDK
- Windows SDK 的 `makeappx.exe` / `signtool.exe`（`C:\Program Files (x86)\Windows Kits\10\bin\<版本>\x64\`）；本机未安装时脚本会自动从 NuGet 下载 `Microsoft.Windows.SDK.BuildTools` 到 `%LOCALAPPDATA%\Img2Pdf\tools` 并解压使用，无需管理员权限
- 签名证书在当前用户证书存储 `Cert:\CurrentUser\My` 中（含私钥）
- 证书指纹文件：`signing\thumbprint.txt`（默认查找仓库内 `signing\` 或上一级 `..\signing\`，如当前工作区布局）

### 一键构建

```powershell
pwsh -File build-msix.ps1
```

脚本流程：

1. 检查 `dotnet`、`makeappx`、`signtool`
2. 定位签名证书（校验存在且有私钥）
3. `dotnet publish` **自包含**输出（win-x64，`PublishSingleFile=false`，不依赖 TEMP 解压）到 `msix\staging\`
4. 准备磁贴图标与 `AppxManifest.xml`（版本号取自 `Img2Pdf.csproj`，`Publisher` 自动取自证书主题）
5. 运行 `Img2Pdf.exe --probe` 做 UI 冒烟
6. `makeappx pack` 打包 → `signtool` 签名（DigiCert 时间戳）→ 输出分发目录

### 参数

| 参数 | 默认值 | 说明 |
| --- | --- | --- |
| `-Configuration` | `Release` | 构建配置 |
| `-OutputDir` | `<仓库根>\dist-msix` | 产物目录 |
| `-SigningDir` | 自动查找 `signing\` 或 `..\signing\` | 含 `thumbprint.txt` 的目录 |
| `-CertThumbprint` | — | 直接指定证书指纹（优先于 thumbprint.txt） |
| `-NewCert` | — | 签名证书在本机不存在时，自动生成新证书并更新 `signing\` 后继续构建 |
| `-Version` | csproj 的 `<Version>` | 覆盖版本号（如 `1.3.0`，脚本自动补成 4 段） |
| `-SkipProbe` | — | 跳过 UI 冒烟 |

示例：

```powershell
# 发新版：版本递增即可覆盖安装
pwsh -File build-msix.ps1 -Version 1.3.0

# 指定证书与输出目录
pwsh -File build-msix.ps1 -SigningDir .\signing -OutputDir .\dist-msix
```

### 产物（默认 `dist-msix\`）

| 文件 | 说明 |
| --- | --- |
| `Img2Pdf_msix_package.zip` | **直接发给对方这个 zip**（内含下列全部文件） |
| `Img2Pdf_<版本>_x64.msix` | 已签名的 MSIX 安装包（约 54 MB，自包含运行时） |
| `Img2Pdf-CodeSigning.cer` | 签名证书公钥（从证书存储导出，与签名证书一致） |
| `install-cert.bat` / `install-cert.ps1` | 一键把证书装到 `LocalMachine\TrustedPeople`（自动请求 UAC） |
| `INSTALL.txt` | 给收件人的安装说明 |

---

## 签发证书

当前使用的自签名证书：

| 项 | 值 |
| --- | --- |
| 主题 | `CN=Img2Pdf Dev, O=Img2Pdf, C=CN` |
| 指纹 | `A75C44F156DAC34F478FB4EA4CFAA047EAB44905` |
| 算法 | RSA 3072 / SHA256，Code Signing |
| 有效期 | 2026-12-18 → 2029-12-18 |
| 私钥 | `Cert:\CurrentUser\My`（不可导出） |

**新机器上构建（证书不存在的报错）**

自签名证书的私钥只保存在生成它的那台电脑的当前用户证书存储 (`Cert:\CurrentUser\My`) 里，**不会随 git 仓库同步**；仓库里的 `signing\` 只有公钥 `.cer` 和指纹 `thumbprint.txt`。换电脑后直接运行 `build-msix.ps1` 会报「当前用户证书存储中找不到指纹的证书」。任选其一解决：

```powershell
# 方案 1：本机生成同主题新证书并更新 signing\（最简单）
pwsh -File new-signing-cert.ps1 -Force
#   然后在原电脑上生成带私钥的 PFX 留档，以后换电脑可复用同一证书：
#   pwsh -File new-signing-cert.ps1 -Force -ExportPfx D:\keys\Img2Pdf.pfx -PfxPassword "你的密码"
#   （*.pfx 已被 .gitignore 忽略，切勿提交）

# 方案 2：在其他电脑导入同一证书的 PFX（保持覆盖升级连续性）
pwsh -File new-signing-cert.ps1 -ImportPfx D:\keys\Img2Pdf.pfx -PfxPassword "你的密码" -Force

# 或者直接一步构建（证书缺失时自动新生成）：
pwsh -File build-msix.ps1 -NewCert
```

注意：更换证书后（方案 1 / `-NewCert`），已经安装过旧版的用户需要重新运行一次新的 `install-cert.bat` 才能装新包；用同一 PFX 导入（方案 2）则无需。

**检查当前产物签名**：

```powershell
signtool verify /pa dist-msix\Img2Pdf_1.2.0.0_x64.msix
Get-AuthenticodeSignature .\bin\Release\net10.0-windows\win-x64\publish\Img2Pdf.exe
```

安全提示：把自签名根证书（这里是叶证书装入 TrustedPeople 信任）装进受信任库意味着信任该证书签名的任何程序；私钥保存在本机证书存储中。

---

## 分发与安装（给对方）

1. 把 `Img2Pdf_msix_package.zip` 发给对方并解压
2. 双击 `install-cert.bat`（仅第一次；弹 UAC 点「是」）
3. 双击 `Img2Pdf_<版本>_x64.msix` → 应用安装程序点「安装」
4. 开始菜单搜索「**图片转PDF小工具**」启动
5. **升级**：以后拿到新版 `.msix` 直接双击覆盖安装（无需重装证书，条件是版本号更高）
6. **卸载**：设置 → 应用 → 已安装的应用 → 图片转PDF小工具 → 卸载

> 覆盖升级要求：`Identity Name`（`Img2Pdf`）、`Publisher`（证书主题）、签名证书三者不变，且新版本号更高。改 `Img2Pdf.csproj` 的 `<Version>` 或打包时传 `-Version` 即可。

---

## 内置自测 / 调试 CLI

```powershell
Img2Pdf.exe --selftest <输出目录> <图1> <图2>
# 覆盖：默认导出、旋转 90°、裁剪、A4+留白、PNG→Flate、旋转+裁剪坐标映射；
# 校验 PDF 文件头、%%EOF、页数、/Rotate、MediaBox、xref 偏移

Img2Pdf.exe --probe                      # 创建窗口后立即退出（PROBE_OK），验证 UI 初始化
Img2Pdf.exe --shot out.png [图片...]     # 离屏渲染主界面为 PNG（--edit 可模拟编辑状态）
Img2Pdf.exe --shot out.png --crop 图.jpg # 离屏渲染裁剪窗口
```

---

## 常见问题

- **换电脑后 `build-msix.ps1` 报「当前用户证书存储中找不到指纹 X 的证书」**：这是自签名证书的正常行为——私钥只在生成它的电脑上，不随仓库同步。运行 `pwsh -File new-signing-cert.ps1 -Force` 生成新证书（或 `-ImportPfx` 导入原证书 PFX / `build-msix.ps1 -NewCert` 一步生成），详见「签发证书」一节。
- **安装 msix 报 `0x800B0109`（证书链不受信任）**：没有先运行 `install-cert.bat`，或证书装到了当前用户信任库。必须装到「本地计算机 → 受信任的人」（脚本会自动提权）。
- **直接双击 exe 出现蓝底 SmartScreen 警告**：通过 MSIX 从开始菜单启动不走 Explorer 的下载信誉检查；开发时若直接跑 `bin` 下的 exe 出现提示，点「更多信息 → 仍要运行」即可。
- **启动出现两个窗口**：检查 `App.xaml` 是否又写了 `StartupUri`（与 `App.OnStartup` 手动创建重复）。
- **`--probe` 失败退出码 `0x800080A0` / `0x8000809F`**：单文件自解压程序向 `%TEMP%` 解压原生 DLL 失败（临时目录不可写/被杀软拦截）。当前打包脚本已改用非单文件自包含发布，不再触发；若自行发布单文件版请检查 TEMP 权限或设 `DOTNET_BUNDLE_EXTRACT_BASE_DIR`。其他情况的 probe 失败可加 `-SkipProbe` 跳过。
- **包体积约 54 MB**：自包含 .NET 运行时的正常大小；换来目标机免装运行时。
- **HEIC**：未内置解码，需要系统安装「HEIF 图像扩展」（Microsoft Store 免费）。
- **非 JPEG 输出体积偏大**：PNG 等走 Flate 无损压缩，不做有损重编码。
- **失败排查**：`%LOCALAPPDATA%\Img2Pdf\crash.log`。

---

## 发版到 GitHub Releases

1. 递增版本号（改 `Img2Pdf.csproj` 的 `<Version>` 或 `build-msix.ps1 -Version`）
2. 运行 `pwsh -File build-msix.ps1` 生成 `dist-msix\Img2Pdf_msix_package.zip`
3. 在 GitHub 创建 Release（tag 如 `v1.3.0`），把 zip 作为附件上传（二进制不进 git）
4. Release 说明可参考 [.github/RELEASE_NOTES_v1.2.0.md](.github/RELEASE_NOTES_v1.2.0.md)；版本变更记录见 [CHANGELOG.md](CHANGELOG.md)

---

## License

MIT，见 [LICENSE](LICENSE)。