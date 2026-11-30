[CmdletBinding()]
param([Parameter(Mandatory)][string] $Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$output = Join-Path $root 'preview'
$msix = Join-Path $output "NicePrint-$Version-x64.msix"
$cer = Join-Path $output "NicePrint-$Version-test-certificate.cer"
$setup = Join-Path $output "NicePrint-Setup-$Version-x64.exe"
$work = Join-Path $env:TEMP "NicePrintSetup-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $ProgressPreference = 'SilentlyContinue'
    $metadata = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json'
    $runtime = @($metadata.releases | Where-Object { $_.runtime.version -eq $metadata.'latest-runtime' })[0].runtime
    $download = $runtime.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'dotnet-runtime-win-x64.exe' } |
        Select-Object -First 1
    if (-not $download -or $download.hash -notmatch '^[a-fA-F0-9]{128}$') {
        throw 'Microsoft release metadata did not provide the expected x64 .NET runtime.'
    }
    $runtimePath = Join-Path $work 'dotnet-runtime.exe'
    Invoke-WebRequest -Uri $download.url -OutFile $runtimePath -UseBasicParsing
    if ((Get-FileHash -LiteralPath $runtimePath -Algorithm SHA512).Hash -ne $download.hash) {
        throw 'The downloaded .NET runtime did not match Microsoft release metadata.'
    }
    $auth = Get-AuthenticodeSignature -LiteralPath $runtimePath
    $publisher = $auth.SignerCertificate.Subject
    if ($auth.Status -ne 'Valid' -or $publisher -notmatch '(?:^|,\s*)O=Microsoft Corporation(?:,|$)') {
        throw "The bundled runtime failed Microsoft signature verification ($($auth.Status), $publisher)."
    }

    $packageHash = (Get-FileHash -LiteralPath $msix).Hash
    $certificateHash = (Get-FileHash -LiteralPath $cer).Hash
    $runtimeHash = (Get-FileHash -LiteralPath $runtimePath).Hash
    $number = ($Version -split '-')[0] + '.0'
    $hashes = Join-Path $work 'PayloadHashes.cs'
    @"
internal static class PayloadHashes
{
    internal const string Package = "$packageHash";
    internal const string Certificate = "$certificateHash";
    internal const string Runtime = "$runtimeHash";
    internal const string Version = "$number";
}
"@ | Set-Content -LiteralPath $hashes -Encoding ascii

    $compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $source = Join-Path $root 'installer\Setup.cs'
    $manifest = Join-Path $root 'installer\Setup.manifest'
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /warnaserror+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
        "/win32manifest:$manifest" "/out:$setup" "/resource:$msix,NicePrint.msix" `
        "/resource:$cer,certificate.cer" "/resource:$runtimePath,runtime.exe" $source $hashes
    if ($LASTEXITCODE) { throw "Setup compiler failed ($LASTEXITCODE)." }

    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cer)
    $storePath = "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)"
    if (Test-Path -LiteralPath $storePath) { throw 'Setup test must start without the preview certificate trusted.' }
    if (Get-AppxPackage -Name 'topgun1111.NicePrint') { throw 'Setup test must start without the app installed.' }
    try {
        $process = Start-Process -FilePath $setup -ArgumentList '--quiet' -Wait -PassThru
        Get-Content (Join-Path $env:TEMP 'NicePrint-Setup.log') -ErrorAction SilentlyContinue
        if ($process.ExitCode) { throw "Setup returned $($process.ExitCode)." }
        $app = Get-AppxPackage -Name 'topgun1111.NicePrint'
        if (-not $app -or $app.Version -ne [version]$number) { throw 'Setup did not register the correct app.' }
        if (-not (Test-Path -LiteralPath $storePath)) { throw 'Setup did not install the matching certificate.' }
        $queue = $null
        for ($attempt = 0; $attempt -lt 15 -and -not $queue; $attempt++) {
            $queue = Get-Printer -Name 'NicePrint' -ErrorAction SilentlyContinue
            if (-not $queue) { Start-Sleep -Seconds 2 }
        }
        if (-not $queue) { throw 'Setup installed the app, but Windows did not expose the NicePrint queue.' }
        Write-Host "Setup installed $($app.PackageFullName) and registered $($queue.Name)."
        & (Join-Path $PSScriptRoot 'Test-NicePrintStartup.ps1') -PackageFamilyName $app.PackageFamilyName
    }
    finally {
        Get-AppxPackage -Name 'topgun1111.NicePrint' | Remove-AppxPackage
        Remove-Item -LiteralPath $storePath -ErrorAction SilentlyContinue
        $certificate.Dispose()
    }

    $checksum = Get-FileHash -LiteralPath $setup -Algorithm SHA256
    '{0}  {1}' -f $checksum.Hash.ToLowerInvariant(), (Split-Path $setup -Leaf) |
        Add-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
