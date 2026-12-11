<#
.SYNOPSIS
    Code-sign the kakapia executables.

.DESCRIPTION
    Three ways to use it:

    1) Release build with a real code-signing certificate:
       .\Sign.ps1 -Path .\kakapia.exe -Pfx .\cert.pfx -Password '***'

    2) CI: keep the certificate in a secret and pass it as base64:
       .\Sign.ps1 -Path .\kakapia.exe -PfxBase64 $env:SIGN_PFX_BASE64 -Password $env:SIGN_PFX_PASSWORD

    3) Local smoke test without a certificate:
       .\Sign.ps1 -Path .\kakapia.exe -SelfSigned
       A self-signed certificate only proves the pipeline works; other machines
       still see an untrusted publisher.

.NOTES
    Needs signtool.exe from the Windows 10/11 SDK.
    Keep this file pure ASCII: Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI
    and can swallow line breaks inside non-ASCII text, which breaks parsing.
#>
[CmdletBinding(DefaultParameterSetName = 'Pfx')]
param(
    [Parameter(Mandatory = $true)][string[]]$Path,
    [Parameter(ParameterSetName = 'Pfx')][string]$Pfx,
    [Parameter(ParameterSetName = 'Pfx')][string]$PfxBase64,
    [string]$Password,
    [Parameter(ParameterSetName = 'SelfSigned')][switch]$SelfSigned,
    [string]$Subject = 'CN=kakapia dev',
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [switch]$NoTimestamp
)

$ErrorActionPreference = 'Stop'

function Find-SignTool {
    $roots = @("${env:ProgramFiles(x86)}\Windows Kits\10\bin", "$env:ProgramFiles\Windows Kits\10\bin")
    $found = foreach ($root in $roots) {
        if (Test-Path -LiteralPath $root) {
            Get-ChildItem -LiteralPath $root -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match '\\x64\\' } |
                Sort-Object { [version]($_.Directory.Parent.Name) } -Descending
        }
    }
    $exe = $found | Select-Object -First 1
    if (-not $exe) { throw 'signtool.exe not found. Install the Windows 10/11 SDK.' }
    return $exe.FullName
}

$targets = foreach ($item in $Path) {
    $resolved = (Resolve-Path -LiteralPath $item).Path
    if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) { throw "not a file: $resolved" }
    $resolved
}

$pfxPath = $null
$created = $null
$tempRoot = [IO.Path]::GetTempPath()
try {
    if ($SelfSigned) {
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
            -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(1)
        $created = $cert
        if (-not $Password) { $Password = [Guid]::NewGuid().ToString('N') }
        $pfxPath = Join-Path $tempRoot ("kakapia-dev-" + [Guid]::NewGuid().ToString('N') + '.pfx')
        $secure = ConvertTo-SecureString -String $Password -AsPlainText -Force
        Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $secure | Out-Null
        Write-Host "self-signed cert: $($cert.Thumbprint) (1 year, local testing only)"
    }
    elseif ($PfxBase64) {
        $pfxPath = Join-Path $tempRoot ("kakapia-" + [Guid]::NewGuid().ToString('N') + '.pfx')
        [IO.File]::WriteAllBytes($pfxPath, [Convert]::FromBase64String($PfxBase64))
    }
    elseif ($Pfx) {
        $pfxPath = (Resolve-Path -LiteralPath $Pfx).Path
    }
    else {
        throw 'One of -Pfx, -PfxBase64 or -SelfSigned is required.'
    }

    $signTool = Find-SignTool
    foreach ($target in $targets) {
        $arguments = @('sign', '/fd', 'sha256', '/f', $pfxPath)
        if ($Password) { $arguments += @('/p', $Password) }
        if (-not $NoTimestamp) { $arguments += @('/tr', $TimestampUrl, '/td', 'sha256') }
        $arguments += $target
        & $signTool @arguments
        if ($LASTEXITCODE -ne 0) { throw "signtool failed on $target (exit $LASTEXITCODE)" }

        $signature = Get-AuthenticodeSignature -LiteralPath $target
        Write-Host ("{0}: {1} {2}" -f (Split-Path -Leaf $target), $signature.Status, $signature.SignerCertificate.Subject)
        if ($signature.Status -notin @('Valid', 'UnknownError')) {
            throw "signature not applied: $($signature.Status) $($signature.StatusMessage)"
        }
    }
}
finally {
    if ($pfxPath -and (Split-Path -Parent $pfxPath) -eq $tempRoot.TrimEnd('\')) {
        Remove-Item -LiteralPath $pfxPath -Force -ErrorAction SilentlyContinue
    }
    if ($created) {
        Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $created.Thumbprint) -Force -ErrorAction SilentlyContinue
    }
}
