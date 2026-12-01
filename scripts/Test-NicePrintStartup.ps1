[CmdletBinding()]
param([Parameter(Mandatory)][string] $PackageFamilyName, [switch] $LeaveRunning, [switch] $FeatureTest)

$ErrorActionPreference = 'Stop'
if (-not ('NicePrintAppActivation' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class NicePrintAppActivation
{
    [ComImport]
    [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        uint ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string applicationId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments,
            uint options);
    }

    public static uint Start(string applicationId, string arguments)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"));
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
        try
        {
            return manager.ActivateApplication(applicationId, arguments, 0);
        }
        finally { Marshal.ReleaseComObject(manager); }
    }
}
'@
}

$localState = Join-Path $env:LOCALAPPDATA "Packages\$PackageFamilyName\LocalState"
$ready = Join-Path $localState 'NicePrint-startup.ready'
$log = Join-Path $localState 'NicePrint-startup.log'
Remove-Item -LiteralPath $ready, $log -Force -ErrorAction SilentlyContinue
$featureReport = Join-Path $localState 'NicePrint-feature-test.log'
$featureDone = Join-Path $localState 'NicePrint-feature-test.done'
if ($FeatureTest) { Remove-Item -LiteralPath $featureReport, $featureDone -Force -ErrorAction SilentlyContinue }
$arguments = if ($FeatureTest) { '--feature-smoke-test' } else { '--startup-smoke-test' }
$processId = [NicePrintAppActivation]::Start("$PackageFamilyName!App", $arguments)
$keepProcess = $false
try {
    if ($FeatureTest) {
        for ($attempt = 0; $attempt -lt 240; $attempt++) {
            if (Test-Path -LiteralPath $featureDone) {
                Get-Content -LiteralPath $featureReport | Write-Host
                if ((Get-Content -LiteralPath $featureDone -Raw) -ne 'PASS') { throw 'NicePrint feature test failed.' }
                if (-not (Get-Process -Id $processId -ErrorAction SilentlyContinue)) { throw 'NicePrint exited during feature testing.' }
                return
            }
            if (-not (Get-Process -Id $processId -ErrorAction SilentlyContinue)) { throw 'NicePrint closed during feature testing.' }
            Start-Sleep -Seconds 1
        }
        throw 'NicePrint feature test timed out.'
    }
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        if (-not (Get-Process -Id $processId -ErrorAction SilentlyContinue)) {
            throw 'NicePrint closed before its window finished loading.'
        }
        if ((Test-Path -LiteralPath $ready) -and (Get-Content -LiteralPath $ready -Raw) -eq "$processId") {
            Start-Sleep -Milliseconds 750
            if (Get-Process -Id $processId -ErrorAction SilentlyContinue) {
                Write-Host "NicePrint opened and kept its window running (PID $processId)."
                if ($LeaveRunning) { $keepProcess = $true; Write-Output $processId }
                return
            }
            throw 'NicePrint exited immediately after opening its window.'
        }
        Start-Sleep -Milliseconds 200
    }
    throw 'The NicePrint window did not finish loading before the startup test timed out.'
}
finally {
    if ($FeatureTest -and (Test-Path -LiteralPath $featureReport)) { Get-Content -LiteralPath $featureReport | Write-Host }
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | Write-Host }
    if (-not $keepProcess) {
        Stop-Process -Id $processId -ErrorAction SilentlyContinue -PassThru | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue
    }
}
