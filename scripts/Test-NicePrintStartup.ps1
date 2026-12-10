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

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        internal int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        internal int Type, Width, Height, WidthBytes;
        internal ushort Planes, BitsPerPixel;
        internal IntPtr Bits;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        IntPtr GetImage(Size size, uint flags);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern IShellItemImageFactory SHCreateItemFromParsingName(
        string path, IntPtr bindContext, ref Guid iid);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int length, out Bitmap bitmap);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    public static void VerifyThumbnail(string path)
    {
        Guid iid = typeof(IShellItemImageFactory).GUID;
        var factory = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid);
        try
        {
            // SIIGBF_THUMBNAILONLY prevents the Shell from substituting an icon.
            IntPtr image = factory.GetImage(new Size { Width = 173, Height = 173 }, 0x8);
            try
            {
                Bitmap bitmap;
                if (GetObject(image, Marshal.SizeOf(typeof(Bitmap)), out bitmap) == 0 ||
                    bitmap.Width <= 0 || bitmap.Height <= 0 || bitmap.Width > 173 ||
                    bitmap.Height > 173 || bitmap.Width == bitmap.Height)
                    throw new InvalidOperationException("Explorer did not return a fitted snapshot thumbnail.");
            }
            finally { if (image != IntPtr.Zero) DeleteObject(image); }
        }
        finally { Marshal.ReleaseComObject(factory); }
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
$shellFixture = Join-Path $localState 'NicePrint-shell-test.niceprint'
$featureDone = Join-Path $localState 'NicePrint-feature-test.done'
if ($FeatureTest) { Remove-Item -LiteralPath $featureReport, $featureDone, $shellFixture -Force -ErrorAction SilentlyContinue }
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
                $shellCopy = Join-Path $env:TEMP "NicePrint-$([guid]::NewGuid()).niceprint"
                try {
                    Copy-Item -LiteralPath $shellFixture -Destination $shellCopy
                    [NicePrintAppActivation]::VerifyThumbnail($shellCopy)
                    Write-Host 'Windows Shell rendered a thumbnail for the installed snapshot file association.'
                } finally {
                    Remove-Item -LiteralPath $shellCopy, $shellFixture -Force -ErrorAction SilentlyContinue
                }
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
