# Runs on a disposable Windows runner. Creates a signed preview and checks package deployment.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Package,
    [Parameter(Mandatory)][string] $Version
)

$ErrorActionPreference = 'Stop'
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$output = Join-Path $PWD 'preview'
New-Item -ItemType Directory -Path $output | Out-Null
$signedPackage = Join-Path $output "NicePrint-$Version-x64.msix"
$publicCertificate = Join-Path $output "NicePrint-$Version-test-certificate.cer"
Copy-Item -LiteralPath $packagePath -Destination $signedPackage

$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$tool = Get-ChildItem $sdk -Filter signtool.exe -File -Recurse |
    Where-Object { $_.Directory.Name -eq 'x64' -and $_.Directory.Parent.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
    Select-Object -First 1
if (-not $tool) { throw 'The Windows SDK SignTool was not found.' }

# The private key stays in the disposable runner's certificate store.
$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=NicePrint' `
    -CertStoreLocation 'Cert:\CurrentUser\My' -KeyExportPolicy NonExportable `
    -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(1)
$thumbprint = $certificate.Thumbprint
$installed = $null
try {
    Export-Certificate -Cert $certificate -FilePath $publicCertificate | Out-Null
    Import-Certificate -FilePath $publicCertificate -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null

    & $tool.FullName sign /fd SHA256 /sha1 $thumbprint $signedPackage
    if ($LASTEXITCODE) { throw "MSIX signing failed ($LASTEXITCODE)." }
    & $tool.FullName verify /pa /v $signedPackage
    if ($LASTEXITCODE) { throw "MSIX signature verification failed ($LASTEXITCODE)." }

    if ((Get-Service Spooler).Status -ne 'Running') { Start-Service Spooler }
    Add-AppxPackage -Path $signedPackage -ErrorAction Stop
    $installed = Get-AppxPackage -Name 'topgun1111.NicePrint'
    if (-not $installed -or $installed.Status -ne 'Ok') {
        throw 'Windows did not report a healthy NicePrint installation.'
    }
    Write-Host "Windows installed $($installed.PackageFullName)."

    $queue = $null
    for ($attempt = 0; $attempt -lt 15 -and -not $queue; $attempt++) {
        $queue = Get-Printer -Name 'NicePrint' -ErrorAction SilentlyContinue
        if (-not $queue) { Start-Sleep -Seconds 2 }
    }
    if (-not $queue) {
        throw 'The signed MSIX installed, but Windows did not expose the NicePrint queue.'
    }
    Write-Host "Windows registered $($queue.Name)."
}
finally {
    try {
        if ($installed) {
            Remove-AppxPackage -Package $installed.PackageFullName
            if (Get-AppxPackage -Name 'topgun1111.NicePrint') {
                throw 'The NicePrint package remained installed after removal.'
            }
            Write-Host 'Windows removed the NicePrint package.'
        }
    }
    finally {
        Remove-Item -LiteralPath "Cert:\LocalMachine\TrustedPeople\$thumbprint" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint" -ErrorAction SilentlyContinue
    }
}

$checksums = Join-Path $output 'SHA256SUMS.txt'
Get-Item -LiteralPath $signedPackage, $publicCertificate |
    Get-FileHash -Algorithm SHA256 |
    ForEach-Object { '{0}  {1}' -f $_.Hash.ToLowerInvariant(), (Split-Path $_.Path -Leaf) } |
    Set-Content -LiteralPath $checksums -Encoding ascii
