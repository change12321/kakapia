[CmdletBinding()]
param([Parameter(Mandatory)][string]$Portable, [string]$Zig = "zig")

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$portable = (Resolve-Path -LiteralPath $Portable).Path
$zigCompiler = (Get-Command $Zig -CommandType Application -ErrorAction Stop).Source
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'kakapia.csproj') -Raw
$version = [string]$project.Project.PropertyGroup.Version
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('kakapia-tray-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$native = Join-Path $scratch 'kakapia.exe'
$launcher = Join-Path $portable 'kakapia.exe'
$iconFile = (Join-Path $root 'Assets/kakapia.ico').Replace('\', '/')
$resourceSource = Join-Path $scratch 'tray.rc'
$resourceOutput = Join-Path $scratch 'tray.res'
$versionParts = $version.Replace('.', ',') + ',0'
@"
1 ICON "$iconFile"
1 VERSIONINFO
FILEVERSION $versionParts
PRODUCTVERSION $versionParts
BEGIN
    BLOCK "StringFileInfo"
    BEGIN
BLOCK "040904B0"
BEGIN
    VALUE "FileDescription", "kakapia"
    VALUE "FileVersion", "$version"
    VALUE "ProductName", "kakapia"
    VALUE "ProductVersion", "$version"
END
    END
    BLOCK "VarFileInfo"
    BEGIN
VALUE "Translation", 0x0409, 1200
    END
END
"@ | Set-Content -LiteralPath $resourceSource -Encoding utf8
& $zigCompiler rc /nologo "/fo$resourceOutput" $resourceSource
if ($LASTEXITCODE -ne 0) { throw 'Tray icon or version resource build failed.' }
& $zigCompiler cc -target x86_64-windows-gnu -municode '-Wl,--subsystem,windows' -O2 -s -Wall -Wextra -Werror `
    (Join-Path $root 'src/Tray/tray.c') $resourceOutput -luser32 -lshell32 -o $native
if ($LASTEXITCODE -ne 0) { throw 'Native tray build failed.' }
Move-Item -LiteralPath $launcher -Destination (Join-Path $portable 'kakapia-worker.exe')
Move-Item -LiteralPath $native -Destination $launcher
Remove-Item -LiteralPath $resourceSource, $resourceOutput
Remove-Item -LiteralPath $scratch
