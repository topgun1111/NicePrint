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
    $desktopLink = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)) 'NicePrint.lnk'
    $desktopIcon = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'NicePrint\NicePrint.ico'
    function Test-DesktopShortcut($package) {
        if (-not (Test-Path -LiteralPath $desktopLink)) { throw 'Setup did not create a desktop shortcut.' }
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($desktopLink)
        if ($shortcut.Arguments -ne ('shell:AppsFolder\' + $package.PackageFamilyName + '!App') -or
            $shortcut.TargetPath -ne (Join-Path $env:windir 'explorer.exe')) {
            throw 'Shortcut does not target the stable NicePrint app identity.'
        }
        if (-not (Test-Path -LiteralPath $desktopIcon) -or $shortcut.IconLocation -notlike "$desktopIcon,*") {
            throw 'Shortcut does not have the NicePrint icon.'
        }
        Write-Host 'Desktop shortcut targets the installed package and has its own icon.'
    }
    try {
        $process = Start-Process -FilePath $setup -ArgumentList '--quiet' -Wait -PassThru
        Get-Content (Join-Path $env:TEMP 'NicePrint-Setup.log') -ErrorAction SilentlyContinue
        if ($process.ExitCode) { throw "Setup returned $($process.ExitCode)." }
        $app = Get-AppxPackage -Name 'topgun1111.NicePrint'
        if (-not $app -or $app.Version -ne [version]$number) { throw 'Setup did not register the correct app.' }
        if (-not (Test-Path -LiteralPath $storePath)) { throw 'Setup did not install the matching certificate.' }
        Test-DesktopShortcut $app
        $queue = $null
        for ($attempt = 0; $attempt -lt 15 -and -not $queue; $attempt++) {
            $queue = Get-Printer -Name 'NicePrint' -ErrorAction SilentlyContinue
            if (-not $queue) { Start-Sleep -Seconds 2 }
        }
        if (-not $queue) { throw 'Setup installed the app, but Windows did not expose the NicePrint queue.' }
        Write-Host "Setup installed $($app.PackageFullName) and registered $($queue.Name)."
        $startupScript = Join-Path $PSScriptRoot 'Test-NicePrintStartup.ps1'
        & $startupScript -PackageFamilyName $app.PackageFamilyName
        & $startupScript -PackageFamilyName $app.PackageFamilyName -FeatureTest

        # Exercise a real version upgrade with an older NicePrint preview still open.
        Remove-AppxPackage -Package $app.PackageFullName
        $fixture = Join-Path $env:RUNNER_TEMP 'NicePrint-upgrade-fixture.msix'
        if (-not (Test-Path -LiteralPath $fixture)) { throw 'The signed upgrade fixture is missing.' }
        Add-AppxPackage -Path $fixture
        $old = Get-AppxPackage -Name 'topgun1111.NicePrint'
        if (-not $old -or $old.Version -ge [version]$number) { throw 'The upgrade fixture must be an older version.' }
        # Reuse the activation type already loaded by the first smoke test.
        $oldProcessId = & $startupScript -PackageFamilyName $old.PackageFamilyName -LeaveRunning
        try {
            if (-not (Get-Process -Id $oldProcessId -ErrorAction SilentlyContinue)) { throw 'The older preview must be running during upgrade.' }
            $upgrade = Start-Process -FilePath $setup -ArgumentList '--quiet','--close-running' -Wait -PassThru
            Get-Content (Join-Path $env:TEMP 'NicePrint-Setup.log') -ErrorAction SilentlyContinue
            if ($upgrade.ExitCode) { throw "Running-app upgrade returned $($upgrade.ExitCode)." }
            $app = Get-AppxPackage -Name 'topgun1111.NicePrint'
            if (-not $app -or $app.Version -ne [version]$number) { throw 'Upgrade did not register the expected version.' }
            if (Get-Process -Id $oldProcessId -ErrorAction SilentlyContinue) { throw 'The old preview survived the upgrade.' }
            Test-DesktopShortcut $app
            Write-Host "Setup upgraded the running NicePrint package to $($app.Version)."
            & $startupScript -PackageFamilyName $app.PackageFamilyName
        } finally {
            Stop-Process -Id $oldProcessId -ErrorAction SilentlyContinue
        }
    }
    finally {
        Get-AppxPackage -Name 'topgun1111.NicePrint' | Remove-AppxPackage
        Remove-Item -LiteralPath $desktopLink, $desktopIcon -ErrorAction SilentlyContinue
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
