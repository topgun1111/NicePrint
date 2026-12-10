[CmdletBinding()]
param([Parameter(Mandatory)][string] $OutputDirectory)

$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot) 'src\NicePrint.Thumbnail\ThumbnailProvider.cpp'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $visualStudio) { throw 'Install the Visual Studio C++ x64 build tools and Windows SDK to build NicePrint thumbnails.' }
$environment = Join-Path $visualStudio 'VC\Auxiliary\Build\vcvars64.bat'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
Push-Location -LiteralPath $OutputDirectory
try {
    $command = 'call "{0}" && cl.exe /nologo /std:c++17 /EHsc /O2 /MT /LD /DNOMINMAX "{1}" /link /OUT:NicePrint.Thumbnail.dll /EXPORT:DllGetClassObject,PRIVATE /EXPORT:DllCanUnloadNow,PRIVATE gdi32.lib ole32.lib runtimeobject.lib' -f $environment, $source
    & cmd.exe /d /c $command
    if ($LASTEXITCODE) { throw "NicePrint thumbnail provider build failed ($LASTEXITCODE)." }
}
finally {
    Pop-Location
}
