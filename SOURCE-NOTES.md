# 源码说明 · kakapia 1.1.0

这份包是可编译的完整源码（不含构建产物 bin/obj，也不含 wco_data 二进制）。

## 编译

```powershell
dotnet restore kakapia.csproj
dotnet build   kakapia.csproj -c Release
```

需要 .NET 11 SDK（net11.0-windows 目标框架）与 Windows 10 及以上。

## 关于随包的二进制

| 目录 | 说明 |
| --- | --- |
| `Assets/` | 图标、自绘光标、Tabler 图标字体（MIT） |
| `Dependencies/` | 随包的本地依赖 |
| `Models/` | PaddleOCR 识别模型（RapidOcrNet 使用） |
| `wco_data/`（本包未含） | 微信 OCR 引擎与其模型，约 60 MB，仅运行期需要；缺失时程序自动回退内置 PaddleOCR |

本地构建如需微信 OCR，可用 `-WeChatData` 指向已有引擎目录。该目录不纳入 Git 跟踪。

## 打包 / 自检

```powershell
powershell -File scripts\Package.ps1 -Verify          # 出便携包并跑 39 项自检
.\bin\Release\net11.0-windows10.0.19041.0\win-x64\kakapia.exe --verify 报告.txt # 如需测试麦克风，追加 --verify-microphone
.\kakapia.exe --displays 显示器.txt                    # 多屏诊断
.\kakapia.exe --longtest 长截图.txt                    # 长截图链路体检
```

## 目录

| 路径 | 内容 |
| --- | --- |
| `src/Capture/` | 截图窗口、选区、标注、工具条、长截图、录屏 |
| `src/Translation/` | 翻译窗口、各家服务直连（含微软 Azure）、对照视图 |
| `src/Settings/` | 设置模型、DPAPI 加密、原子写盘 |
| `src/Diagnostics/` | 自检、链路体检 |
| `scripts/` | 打包与签名脚本（纯 ASCII，PS 5.1 兼容） |

