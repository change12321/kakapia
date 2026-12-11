# 构建与打包

项目以 Windows x64 和 .NET 11 Windows Desktop 为构建目标。所用 SDK 记录在 `global.json`。构建入口是 `kakapia.csproj`，打包还需要 Zig 0.17.1。开发构建生成的程序名为 `kakapia.exe`。便携包使用同名原生托盘入口，WPF 界面在 kakapia-worker.exe 中。如果 Zig 不在 PATH 中，打包时可传入 -Zig 指定路径。

```powershell
dotnet restore .\kakapia.csproj --locked-mode -r win-x64 -p:SelfContained=true
dotnet build .\kakapia.csproj -c Release --no-restore
.\scripts\Package.ps1 -Verify
```

脚本从项目文件读取版本，先生成源码 ZIP，再从解压出来的源码还原锁定依赖和构建自包含版。加 `-Verify` 会在当前 Windows 桌面会话运行自检。输出目录包含便携目录、便携 ZIP、源码 ZIP、SHA-256 清单和自检文本。

可使用 `-OutputRoot` 指定目录。同版本产物已存在时，脚本会停止，可指定新目录。第三方组件的说明见 [第三方组件](THIRD-PARTY.md)。
