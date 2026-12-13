[CmdletBinding()]
param([Parameter(Mandatory)][string]$Portable)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $Portable 'Notices'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$lock = Get-Content -LiteralPath (Join-Path $root 'packages.lock.json') -Raw | ConvertFrom-Json
$seen = @{}
$lines = @('kakapia - component inventory', '', 'NuGet dependencies (Windows)')
foreach ($framework in $lock.dependencies.PSObject.Properties) {
    foreach ($entry in $framework.Value.PSObject.Properties) {
        $name = $entry.Name
        if ($seen[$name] -or $name -match 'NativeAssets\.(Linux|macOS)') { continue }
        $seen[$name] = $true
        $version = $entry.Value.resolved
        $dir = Join-Path $nuget "$name/$version"
        $lines += "$name $version https://www.nuget.org/packages/$name/$version"
        if (Test-Path -LiteralPath $dir) {
            Get-ChildItem -LiteralPath $dir -File |
                Where-Object { $_.Name -match '^(LICENSE|NOTICE|ThirdPartyNotices)(\..*)?$' } |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $folder "$name-$($_.Name)") }
        }
    }
}
$lines += '', 'Bundled libraries'
foreach ($dll in (Get-ChildItem -LiteralPath (Join-Path $root 'Dependencies') -Filter '*.dll')) {
    $lines += "$($dll.Name) $($dll.VersionInfo.FileVersion)"
}
$lines += 'Tabler Icons https://github.com/tabler/tabler-icons', 'PaddleOCR https://github.com/PaddlePaddle/PaddleOCR',
    'WeChatOcr wrapper https://github.com/ZGGSONG/WeChatOcr', '.NET https://github.com/dotnet/runtime'
if (Test-Path -LiteralPath (Join-Path $Portable 'wco_data')) {
    $lines += 'WeChat OCR engine and models are owned by Tencent and respective rights holders. Not covered by the kakapia MIT license.'
}
$lines | Set-Content -LiteralPath (Join-Path $folder 'COMPONENTS.txt') -Encoding utf8
$private = Get-ChildItem -LiteralPath $Portable -File -Recurse | Where-Object {
    $_.Name -in 'desktop.json','toolbar.json','tray-hotkeys.txt','actions.log','search-v1.bin','restore.pending' -or $_.Extension -eq '.kapbackup'
}
if ($private) { throw 'Unexpected user data in portable package.' }
