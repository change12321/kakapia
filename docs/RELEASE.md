# 发布与签名

## 本机打包

```powershell
dotnet restore .\kakapia.csproj --locked-mode -r win-x64 -p:SelfContained=true
dotnet build .\kakapia.csproj -c Release --no-restore
.\scripts\Package.ps1 -Verify
```

脚本从 `kakapia.csproj` 读版本号，先打源码 ZIP，再从解压出来的源码还原锁定依赖并 publish 自包含版，
使用 Zig 0.17.1 构建原生托盘，最后跑 `--verify`、生成 SHA-256 清单。输出目录默认 `release/`，同一版本已存在时会拒绝覆盖，
换 `-OutputRoot` 即可。

> `scripts/*.ps1` 必须保持纯 ASCII。Windows PowerShell 5.1 按 ANSI 读无 BOM 的 UTF-8，
> 中文注释会把换行吃掉，脚本直接变成语法错误。要写中文就存成 UTF-8 with BOM。

## 签名

便携版的 kakapia.exe 和 kakapia-worker.exe 都应签名。

`scripts/Sign.ps1` 三种用法：

```powershell
# 1. 有正式代码签名证书
.\scripts\Sign.ps1 -Path .\kakapia.exe -Pfx .\cert.pfx -Password '密码'

# 2. CI 里从 secret 取（PFX 转 base64 存 secret）
.\scripts\Sign.ps1 -Path .\kakapia.exe -PfxBase64 $env:SIGN_PFX_BASE64 -Password $env:SIGN_PFX_PASSWORD

# 3. 本机自测：当场生成一年期自签名证书再签（只能验证流水线，别的机器上仍是不受信任发布者）
.\scripts\Sign.ps1 -Path .\kakapia.exe -SelfSigned
```

脚本自动找 Windows SDK 里的 `signtool.exe`（`Windows Kits\10\bin\*\x64\signtool.exe`），
默认用 DigiCert 时间戳，签完用 `Get-AuthenticodeSignature` 复核并打印状态。

## GitHub Actions

`.github/workflows/build.yml` 在每次 push / PR 上跑：

1. `dotnet restore --locked-mode`
2. `dotnet build -warnaserror`
3. `dotnet publish`（带 `DebugType=none`）+ 清掉 `*.pdb` / `*.lib` / `createdump.exe`，有残留就失败
4. `kakapia.exe --verify`，退出码非 0 就失败
5. 有 `SIGN_PFX_BASE64` secret 时自动签名
6. 检查 `kakapia.dll` 里没有 `C:\Users` / `AppData` 这类构建机路径
7. 上传便携 ZIP + SHA-256 + 自检报告。正式对外的附件上传到 GitHub Releases

需要配的两个 secret（可选）：

| Secret | 内容 |
| --- | --- |
| `SIGN_PFX_BASE64` | 代码签名证书 PFX 的 base64（`[Convert]::ToBase64String([IO.File]::ReadAllBytes('cert.pfx'))`） |
| `SIGN_PFX_PASSWORD` | PFX 密码 |

注意：`--verify` 会真建窗口、真录一段 MP4。GitHub 的 Windows runner 能跑，
但如果哪天 runner 环境变了导致它失败，先看上传的 `verify.txt` 里是哪一项挂的，别直接把它删掉。

## 版本号

只改 `kakapia.csproj` 里的 `<Version>`。界面上的版本徽章和「关于」页从程序集读取，不用手改 XAML。
