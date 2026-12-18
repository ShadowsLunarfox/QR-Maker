# QR Studio

C# + WPF 编写的 Windows 二维码设计器。双击 `dist\win-x64\QRStudio.exe` 即可使用，无需安装 Python 或 .NET。程序在本机生成图片，不上传二维码内容。

## 功能

- 网址、文本、Wi-Fi、联系人（vCard）、电话、邮件，支持中文和 Emoji。
- 实时预览、六套配色、渐变、方形 / 圆角 / 圆点 / 菱形码点、定位点样式、透明背景和旋转。
- 拖入或选择 Logo，支持完整适应、居中裁切、圆形裁切、内边距、透明度和底板。
- PNG、真正的矢量 SVG、无损 WebP、白底 JPG，尺寸 256–4096 像素。
- 导出前解码最终文件并比较完整内容；检查失败时可调整设计或选择继续保存。建议另用手机实际扫码测试。
- 复制图片：剪贴板同时提供保留透明度的 PNG 和白底位图，兼容不同应用。
- 最多 100 步撤销 / 重做、自定义模板、浅色 / 深色 / 跟随系统外观。

快捷键：`Ctrl+S` 导出、`Ctrl+Shift+C` 复制图片、`Ctrl+Z` 撤销、`Ctrl+Y` 重做。

设置保存在 `%LOCALAPPDATA%\QRStudio\settings.json`，Wi-Fi 密码仅保留在当前会话，不写入设置或模板。Logo 文件仍保留在原位置，请勿移走。首次启动时，如果 EXE 所在目录或当前工作目录有旧版 `qr-maker-settings.json`，会读取其中的设计、模板和外观；原文件不会被修改。

WPF 窗口使用不透明绘制，避免旧版原生全窗口模糊在部分设备上的兼容性问题。

## 编译和发布

开发需要 Windows 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。首次还原依赖需要联网。

```powershell
dotnet build QRStudio.sln -c Release
dotnet run --project QRStudio\QRStudio.csproj
```

生成包含 .NET 运行时的单文件 EXE：

```powershell
powershell -ExecutionPolicy Bypass -File .\publish.ps1
# ARM64 版本：
powershell -ExecutionPolicy Bypass -File .\publish.ps1 -Runtime win-arm64
```

默认输出为 `dist\win-x64\QRStudio.exe`。分发这个 EXE 和仓库中的 `THIRD-PARTY-NOTICES.md`。首次启动时 .NET 会在临时目录展开所需的原生库。

运行自动验证（包括导出后扫码、Unicode 内容、Logo、设置、历史、命令行和窗口初始化）：

```powershell
dotnet run --project QRStudio.Tests\QRStudio.Tests.csproj -c Release
```

项目文件中的依赖版本已固定，`packages.lock.json` 记录解析结果。核心库为 [QRCoder](https://www.nuget.org/packages/QRCoder/1.9.0)、[SkiaSharp](https://www.nuget.org/packages/SkiaSharp/4.159.0)、[Svg.Skia](https://www.nuget.org/packages/Svg.Skia/5.2.5) 和 [ZXing.Net](https://www.nuget.org/packages/ZXing.Net/0.16.11)。

## 命令行导出

```powershell
.\dist\win-x64\QRStudio.exe "https://example.com" -o my-qr.png --size 1024 --verify
.\dist\win-x64\QRStudio.exe "example.com" -o my-qr.svg --gradient Diagonal --shape Rounded
.\dist\win-x64\QRStudio.exe --help
```

这是 Windows GUI 程序。PowerShell 脚本如需等待完成并读取退出码，请使用：

```powershell
$process = Start-Process .\dist\win-x64\QRStudio.exe -ArgumentList 'https://example.com', '-o', 'my-qr.png', '--verify' -Wait -PassThru
$process.ExitCode
```

## 保留的 Python 版本

`QR.PY`、`qr_maker/`、`tests/` 和 `requirements*.txt` 保留用于兼容和参考，不参与 C# EXE 的构建或运行。仍可使用 Python 3.10+ 执行 `py QR.PY`；其首次启动会自动准备 Python 依赖。新开发入口为 `QRStudio.sln`。
