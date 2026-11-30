# 打印与扫描 · PrintScan for Windows

简体中文 · [English](README.en.md)

![PrintScan for Windows，展示电脑 WIA 扫描和手机扫描界面](docs/images/cover.png)

在 Windows 电脑上选择已安装的打印队列，批量打印 PDF 和图片。电脑扫描和手机扫码远程扫描可共用 Windows 识别的 WIA 扫描仪。Brother DCP-7180DN 还支持机身面板扫描。

## 安装与使用

从 [GitHub Releases](https://github.com/BeatsAD/printscan-windows/releases/latest) 下载 Windows x64 安装程序，运行后可从开始菜单启动。也可按[构建步骤](#从源码构建)生成安装程序或便携 ZIP。使用便携版时请解压整个 ZIP，再运行 `PrintScan.exe`。两种构建产物均自带 .NET 运行时。

首次启动后，按下方步骤选择系统打印队列或 WIA 扫描仪。需要手机远程扫描时，先在电脑端完成 Tailscale 登录和配对。详细操作、保存位置和覆盖安装步骤见[使用说明](DCP7180Windows/assets/使用说明.txt)。

## 兼容性

| 功能 | 系统或设备要求 |
| --- | --- |
| Windows 应用 | 构建目标为 Windows x64。建议使用 Windows 11 x64。安装程序的最低门槛是 Windows 10 1809（内部版本 17763）。 |
| 批量打印 | Windows 已安装并能使用的 USB、网络或共享打印队列。纸张使用队列默认值，双面取决于设备和驱动。 |
| 电脑扫描 | Windows 通过 WIA 驱动识别的扫描仪。扫描来源、色彩和分辨率取决于驱动报告的能力。 |
| 手机扫码远程扫描 | 电脑先选定 WIA 扫描仪，并保持联网和应用运行。电脑端配置 Tailscale Funnel，手机用相机扫码，经电脑批准后在浏览器操作。 |
| Brother 机身面板扫描 | Brother DCP-7180DN 是首个适配型号。机身按键通过局域网和该型号的独立绑定使用。 |

Windows 版本和设备组合的兼容性以实际验证结果为准。桌面截图来自 Windows 构建在 Wine 中的预览，使用示例设备和文件。 [Tailscale Funnel 文档](https://tailscale.com/docs/features/tailscale-funnel)

## 批量打印

1. 在 Windows「打印机和扫描仪」中添加打印机，确认系统能打印测试页。
2. 在应用的「批量打印」页点击「选择打印队列…」，选择需要使用的 Windows 队列。也可在「设置 → 打印」更换。
3. 添加文件并设置页码、份数和单双面。打印使用队列的默认纸张，双面取决于驱动与设备能力。任务进入系统队列后，可以从「任务记录」查看对应队列。

批量打印可使用已安装的 USB、网络或共享打印队列。打印和 Brother 扫描各自配置。

![Windows 批量打印页，显示当前打印队列、文件列表和打印选项](docs/images/windows-batch-print.png)

## 电脑扫描（WIA）

1. 连接 USB 或网络扫描仪，安装设备的 WIA 驱动，并确认 Windows 能识别。 [Microsoft WIA](https://learn.microsoft.com/en-us/windows-hardware/drivers/image/windows-image-acquisition-drivers)
2. 在「扫描 → 选择扫描仪…」点击「查找」，选择设备。也可以在「设置 → 电脑扫描」更换。
3. 选择设备支持的平板或自动进稿器、颜色和分辨率，再发起扫描。可保存为 PDF 或逐页 JPEG。新选设备使用驱动默认的扫描区域。

![Windows 扫描页，显示已选中的 WIA 扫描仪、扫描参数和保存选项](docs/images/windows-wia-scan.png)

## 手机扫码远程扫描

先在电脑「扫描」页选择 WIA 扫描仪，再开启「手机扫描」并按提示登录 Tailscale、启用固定网址。把原稿放入扫描仪后，用手机相机扫描电脑展示的二维码。电脑批准配对后，手机可在浏览器中发起扫描并预览或下载结果。手机可设置设备支持的来源、颜色、分辨率和格式，扫描区域与电脑使用的设备设置一致。切换电脑上的扫描仪后，已配对的手机可继续使用同一入口。

![Windows 手机扫描页，显示配对二维码和已配对手机列表](docs/images/windows-phone-pairing.png)

截图中的二维码用于演示。实际配对请扫电脑端生成的二维码。手机网页截图使用示例设备与样张。

| 手机扫描 | PDF 预览与下载 |
| --- | --- |
| <img src="docs/images/phone-scan.png" width="240" alt="手机网页的扫描设置、最近任务和开始扫描按钮"> | <img src="docs/images/phone-preview.png" width="240" alt="在手机网页预览扫描样张 PDF 并下载文件"> |

## Brother DCP-7180DN 机身面板扫描

在「设置 → Brother 扫描连接」填写局域网 IPv4 地址，检测后绑定对应的 DCP-7180DN，再开启「面板扫描」。机身按键使用这项独立绑定。已有有效 Brother 绑定会继续用于电脑和手机扫描，直到用户在电脑上另选 WIA 扫描仪。 [Brother 官方驱动下载](https://support.brother.com/g/b/downloadtop.aspx?c=cn&lang=zh&prod=dcp7180dn_cn)

![Brother DCP-7180DN 面板扫描页，显示电脑登记状态、扫描参数与保存位置](docs/images/windows-panel-scan.png)

## 设备和入口

```mermaid
flowchart LR
    Print["电脑批量打印"] --> Queue["Windows 打印队列"]
    Desktop["电脑扫描"] --> WIA["电脑所选的 WIA 扫描仪"]
    Phone["手机扫码扫描"] --> WIA
    Panel["Brother 机身按键"] --> Brother["单独绑定的 DCP-7180DN"]
```

## 从源码构建

需要 Git、Python 3.9+、.NET 10 SDK、Go 1.27.4+ 和 NSIS 3.13。请将 `dotnet`、`go` 和 `makensis` 加入 PATH。可用 `PRINTSCAN_DOTNET`、`PRINTSCAN_MAKENSIS` 或 `NSISDIR` 指定工具位置。 [Microsoft .NET SDK](https://learn.microsoft.com/en-us/dotnet/core/install/) · [NSIS](https://nsis.sourceforge.io/)

在仓库根目录运行：

```powershell
py -3 DCP7180Windows/scripts/build.py
py -3 DCP7180Windows/scripts/verify-native-package.py
```

构建生成 Windows x64 的自包含便携 ZIP 和 NSIS 安装程序，输出在 `DCP7180Windows/output/`。首次构建联网获取 NuGet、Go 和锁定的打印与预览组件。通过构建脚本可下载并校验 SumatraPDF 归档及可执行文件，并将 PDF.js 的预览程序、字体和资源下载至本地，再嵌入 Go 服务。

可选的 Word 支持使用独立 LibreOffice 运行环境。[支持包锁定记录](DCP7180Windows/docs/word-support-lock.json)提供官方 MSI 来源与哈希。在 Windows 用 `msiexec /a` 生成管理安装镜像，然后运行 `DCP7180Windows/scripts/build-word-support.py --help` 查看包装参数。生成 ZIP 后在打印页选择「安装 Word 支持」。PDF 和图片可直接打印。

## 测试与源码

```powershell
py -3 scripts/sync-phone-web.py
py -3 scripts/sync-phone-web.py --check
go -C DCP7180Windows/remote-server test ./...
dotnet run --project DCP7180Windows/tests/PrintScan.Tests -- DCP7180Windows/output/core-test-run
dotnet run --project DCP7180Windows/tests/PrintScan.ScanSource.Tests -- DCP7180Windows/output/wia-test-run
```

每次运行核心测试请使用新的测试输出目录。默认测试使用模拟设备。安装体验、真实出纸、WIA 扫描及手机公网连接需要在实际环境验收。

- `DCP7180Windows/` 保存 Windows 桌面应用、安装器、Go 桥接服务、构建脚本和测试。
- `shared/phone-web/` 保存手机网页源码。修改后运行同步脚本更新 Go 嵌入目录。
- 依赖版本、来源及哈希见 [Windows 组件清单](DCP7180Windows/assets/dependency-lock.json) 和 [网页组件清单](shared/phone-web/dependency-lock.json)。随安装包或便携包再分发时，保留第三方声明与许可，并按相应许可提供完整对应源码。

## 安全

发现安全漏洞时，请通过[安全政策](SECURITY.md)中的私密渠道报告。

## 许可证

PrintScan 自有代码采用 [MIT 许可证](LICENSE)。仓库内随附及构建时获取的第三方组件和资源保留各自的许可证与版权声明。
