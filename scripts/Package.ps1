[CmdletBinding()]
param(
    [string]$OutputRoot,
    [switch]$Verify,
    [switch]$VerifyMicrophone,
    [switch]$Lite,
    [switch]$FrameworkDependent,
    [string]$Zig = "zig",
    [string]$WeChatData,
    # Ship only the portable build. The source archive is for publishing the repo,
    # not for every iteration, so it is opt-out now.
    [switch]$SkipSource
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (-not $OutputRoot) {
    $OutputRoot = Join-Path $root 'release'
}
$output = [IO.Path]::GetFullPath($OutputRoot)
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'kakapia.csproj') -Raw
$version = [string]$project.Project.PropertyGroup.Version
if ($Lite -and $WeChatData) {
    throw '-Lite and -WeChatData cannot be combined.'
}
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'The project version must be a three-part release version.'
}

$name = "kakapia-$version"
if ($Lite) { $name += '-lite' }
if ($FrameworkDependent) { $name += '-desktop11' }
$selfContained = (!$FrameworkDependent).ToString().ToLowerInvariant()
$sourceName = "$name-source"
$portableName = "$name-win-x64"
$files = @("$portableName", "$portableName.zip", "$name-SHA256.txt")
if (-not $SkipSource) {
    $files = @("$sourceName.zip") + $files
}
if ($Verify) {
    $files += "$name-verification.txt"
}
foreach ($file in $files) {
    if (Test-Path -LiteralPath (Join-Path $output $file)) {
        throw "Output already exists: $file. Choose a fresh -OutputRoot."
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$temp = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd([IO.Path]::DirectorySeparatorChar)
$scratchName = 'kakapia-package-' + [Guid]::NewGuid().ToString('N')
$scratch = Join-Path ([IO.Path]::GetTempPath()) $scratchName
New-Item -ItemType Directory -Path $scratch | Out-Null

try {
    $source = Join-Path $scratch $sourceName
    $artifacts = Join-Path $scratch 'artifacts'
    $unpacked = Join-Path $scratch 'unpacked'
    New-Item -ItemType Directory -Path $source, $artifacts, $unpacked | Out-Null

    $topLevel = @(
        '.gitignore', 'app.manifest', 'LICENSE', 'README.md', 'SOURCE-NOTES.md', 'global.json', 'packages.lock.json',
        'kakapia.csproj', 'App.xaml', 'App.xaml.cs', 'AssemblyInfo.cs', 'CaptureTheme.xaml', 'Theme.xaml',
        'Dashboard.xaml', 'Dashboard.xaml.cs',
        'src', 'scripts', 'Assets', 'Dependencies', 'Models', '.github'
    )

    # Root XAML resources are part of the WPF assembly, including new dictionaries.
    $topLevel += Get-ChildItem -LiteralPath $root -File -Filter '*.xaml' | Select-Object -ExpandProperty Name
    $topLevel = $topLevel | Select-Object -Unique

    $sourceZip = $null
    if ($SkipSource) {
        # Build straight from the working tree; nothing to archive.
        $checkedSource = $root
    }
    else {
        # wco_data holds Tencent binaries and may be kept out of the source package; skip it when absent.
        foreach ($item in $topLevel) {
            $path = Join-Path $root $item
            if (Test-Path -LiteralPath $path) {
                Copy-Item -LiteralPath $path -Destination $source -Recurse
            }
        }
        $sourceZip = Join-Path $artifacts "$sourceName.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($source, $sourceZip, 'Optimal', $true)
        [IO.Compression.ZipFile]::ExtractToDirectory($sourceZip, $unpacked)
        # Reproduce the build from the archived source, so the archive is proven to be buildable.
        $checkedSource = Join-Path $unpacked $sourceName
    }

    if ($WeChatData) {
        if ($SkipSource) { throw '-WeChatData requires a staged source build.' }
        $wechat = (Resolve-Path -LiteralPath $WeChatData).Path
        if (-not (Test-Path -LiteralPath (Join-Path $wechat 'WeChatOCR.exe'))) {
            throw 'The supplied WeChat directory does not contain WeChatOCR.exe.'
        }
        Copy-Item -LiteralPath $wechat -Destination (Join-Path $checkedSource 'wco_data') -Recurse
    }
    $portable = Join-Path $artifacts $portableName
    $toZip = Join-Path $artifacts "$portableName.zip"
    Push-Location -LiteralPath $checkedSource
    try {
        dotnet restore kakapia.csproj --locked-mode -r win-x64 -p:SelfContained=$selfContained
        if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed.' }
        dotnet publish kakapia.csproj -c Release -r win-x64 --self-contained $selfContained --no-restore --disable-build-servers -p:UseSharedCompilation=false -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=none -p:DebugSymbols=false -o $portable
        if ($LASTEXITCODE -ne 0) { throw 'Portable build failed.' }
        & (Join-Path $checkedSource 'scripts/Build-Tray.ps1') -Portable $portable -Zig $Zig
        # Ship without debug symbols or dev artifacts: the pdb carries a line-mapped source index
        # and the build machine path, and the .lib files are useless at runtime.
        # Note: -Include with -LiteralPath does not filter reliably; select explicitly.
        Get-ChildItem -LiteralPath $portable -Recurse -File |
            Where-Object { $_.Extension -in '.pdb', '.lib' -or $_.Name -eq 'createdump.exe' } |
            Remove-Item -Force
        $stray = Get-ChildItem -LiteralPath $portable -File -Recurse |
            Where-Object { $_.Name -match '\.(pdb|lib)$' -or $_.Name -eq 'createdump.exe' }
        if ($stray) { throw "Portable build still contains dev artifacts: $($stray.Name -join ', ')" }
        # RapidOcrNet 4.2.0 copies its own models\v5 into the output; the csproj drops it again.
        # Keep a hard check so a future package update cannot silently add 13 MB back.
        if (Test-Path -LiteralPath (Join-Path $portable 'Models\v5')) {
            throw 'Models\v5 reappeared: check the DropBundledModelsFromPublish target in kakapia.csproj.'
        }
    }
    finally {
        Pop-Location
    }

    foreach ($language in @('zh-Hans', 'zh-Hant')) {
        if (!$FrameworkDependent -and -not (Test-Path -LiteralPath (Join-Path $portable "$language/PresentationFramework.resources.dll"))) {
            throw "Missing desktop runtime resources for $language."
        }
    }
    if ($Lite -and (Test-Path -LiteralPath (Join-Path $portable 'wco_data'))) {
        throw 'The lite build contains WeChat OCR data.'
    }
    Copy-Item -LiteralPath (Join-Path $checkedSource 'LICENSE') -Destination $portable

    & (Join-Path $checkedSource 'scripts/Package-Notices.ps1') -Portable $portable
    if ($WeChatData) {
        foreach ($required in 'WeChatOCR.exe', 'mmmojo_64.dll') {
            if (!(Test-Path -LiteralPath (Join-Path $portable "wco_data/$required"))) { throw "Missing $required" }
        }
    }
    $exe = Join-Path $portable 'kakapia.exe'
    $worker = Join-Path $portable 'kakapia-worker.exe'
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne $version -or
        (Get-Item -LiteralPath $worker).VersionInfo.ProductVersion -ne $version) {
        throw 'Executable product version differs from the package version.'
    }

    if ($Verify) {
        $checkDir = Join-Path $scratch 'check'
        New-Item -ItemType Directory -Path $checkDir | Out-Null
        $combined = foreach ($theme in @('dark', 'light')) {
            $report = Join-Path $checkDir "$theme.txt"
            $arguments = @('--verify', ('"{0}"' -f $report), '--theme', $theme)
            if ($VerifyMicrophone) { $arguments += '--verify-microphone' }
            $check = Start-Process -FilePath $exe -WorkingDirectory $portable -WindowStyle Hidden -PassThru -Wait `
                -ArgumentList $arguments
            if ($check.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $report -PathType Leaf)) {
                if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report | Write-Host }
                throw "Self-check for $theme failed with exit code $($check.ExitCode)."
            }
            if (($WeChatData -or (Test-Path -LiteralPath (Join-Path $portable 'wco_data'))) -and
                !(Select-String -LiteralPath $report -Pattern '^微信 OCR：\d+ ms.*CAPTURE' -Quiet -Encoding utf8)) {
                throw "WeChat OCR did not pass verification ($theme)."
            }
            "=== $theme ==="
            Get-Content -LiteralPath $report
            ''
        }
        $combined | Set-Content -LiteralPath (Join-Path $artifacts "$name-verification.txt") -Encoding utf8
    }

    [IO.Compression.ZipFile]::CreateFromDirectory($portable, $toZip, 'SmallestSize', $true)
    $archives = @($toZip)
    if ($sourceZip) { $archives += $sourceZip }
    $lines = foreach ($archive in $archives) {
        $hash = Get-FileHash -LiteralPath $archive -Algorithm SHA256
        "$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($archive))"
    }
    $lines | Set-Content -LiteralPath (Join-Path $artifacts "$name-SHA256.txt") -Encoding ascii

    New-Item -ItemType Directory -Path $output -Force | Out-Null
    foreach ($file in $files) {
        Move-Item -LiteralPath (Join-Path $artifacts $file) -Destination $output
    }
    Write-Output "Release created in $output"
}
finally {
    $resolved = (Resolve-Path -LiteralPath $scratch).Path
    if ((Split-Path -Parent $resolved).TrimEnd([IO.Path]::DirectorySeparatorChar) -eq $temp -and
        (Split-Path -Leaf $resolved) -eq $scratchName) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}


