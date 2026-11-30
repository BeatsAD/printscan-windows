# 打印与扫描 · PrintScan for Windows

在 Windows 电脑上批量打印 PDF 和图片，从平板或自动进稿器扫描纸质文件，也可以让手机通过扫码在浏览器里发起扫描、预览和下载。当前适配 **Brother DCP-7180DN**。

## 连接设备

1. 在 Windows 10/11 x64 电脑安装 Brother 官方网络打印和 WIA 扫描驱动。 [Brother 官方驱动下载](https://support.brother.com/g/b/downloadtop.aspx?c=cn&lang=zh&prod=dcp7180dn_cn)
2. 首次启动进入「设置」。输入打印机的局域网 IPv4 地址，点击「检测连接」，再绑定该设备对应的 Windows 打印队列和扫描仪。
3. 「扫描」支持 PDF 和逐页 JPEG。需要在打印机旁操作时，可启用「面板扫描」并按提示选择电脑。手机远程扫描使用内置 Tailscale 通道，首次配对需电脑批准，设备旁需事先放好原稿。

其他型号需要验证系统打印队列、WIA 扫描和机身触发。当前版本以 DCP-7180DN 的型号校验和面板协议为基础。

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
```

每次运行核心测试请使用新的测试输出目录。默认测试使用模拟设备。安装体验、真实出纸、WIA 扫描及手机公网连接需要在实际环境验收。

- `DCP7180Windows/` 保存 Windows 桌面应用、安装器、Go 桥接服务、构建脚本和测试。
- `shared/phone-web/` 保存手机网页源码。修改后运行同步脚本更新 Go 嵌入目录。
- 依赖版本、来源及哈希见 [Windows 组件清单](DCP7180Windows/assets/dependency-lock.json) 和 [网页组件清单](shared/phone-web/dependency-lock.json)。随安装包或便携包再分发时，保留第三方声明与许可，并按相应许可提供完整对应源码。

## 许可证

PrintScan 自有代码采用 [MIT 许可证](LICENSE)。仓库内随附及构建时获取的第三方组件和资源保留各自的许可证与版权声明。
