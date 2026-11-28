#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$KsaDirectory = 'E:\Software\Kitten Space Agency'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$KsaDirectory = (Resolve-Path -LiteralPath $KsaDirectory).ProviderPath
$project = Join-Path $PSScriptRoot 'src\KsaDlss\KsaDlss.csproj'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$managed = Join-Path $artifacts 'managed'
$native = Join-Path $artifacts 'native'
$package = Join-Path $artifacts 'package\KsaDlss'

$cmake = (Get-Command cmake -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$cmake) {
    $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $cmake = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
    }
}
if (!$cmake) {
    throw 'CMake was not found. Install CMake or the C++ CMake tools in Visual Studio.'
}

$nativeSource = Join-Path $PSScriptRoot 'native'
dotnet build $project --configuration Release --output $managed "-p:KsaDirectory=$KsaDirectory"
& $cmake -S $nativeSource -B $native -A x64
& $cmake --build $native --config Release

$packageFiles = @(
    (Join-Path $PSScriptRoot 'mod.toml')
    (Join-Path $PSScriptRoot 'src\KsaDlss\CameraMotion.comp')
    (Join-Path $PSScriptRoot 'src\KsaDlss\VesselMotion.comp')
    (Join-Path $PSScriptRoot '.deps/DLSS-310.9.16/lib/Windows_x86_64/rel/nvngx_dlss.dll')
    (Join-Path $managed 'KsaDlss.dll')
    (Join-Path $managed 'KsaDlss.deps.json')
    (Join-Path $native 'Release\KsaDlssNative.dll')
)
New-Item -ItemType Directory -Force -Path $package | Out-Null
Copy-Item -LiteralPath $packageFiles -Destination $package

Copy-Item -LiteralPath (Join-Path $native 'Release/KsaFrameGen.dll') -Destination $package
$fgPackage = New-Item -ItemType Directory -Force -Path (Join-Path $package 'framegen')
$slSdk = Join-Path $PSScriptRoot '.deps/Streamline-2.14.16'
foreach ($name in 'sl.interposer.dll','sl.common.dll','nvngx_dlss.dll','sl.dlss_g.dll','sl.reflex.dll','sl.pcl.dll','nvngx_dlssg.dll','NvLowLatencyVk.dll','reflex.license.txt','nvngx_dlss.license.txt') {
    $file = Join-Path $slSdk "bin/x64/$name"
    if ($name -eq 'sl.interposer.dll' -and (Get-AuthenticodeSignature -LiteralPath $file).Status -ne 'Valid') {
        throw 'Invalid Streamline interposer signature.'
    }
    Copy-Item -LiteralPath $file -Destination $fgPackage
}
Copy-Item -LiteralPath (Join-Path $slSdk 'license.txt') -Destination $fgPackage
$zipPath = Join-Path $artifacts 'KsaDlss.zip'
Compress-Archive -LiteralPath $package -DestinationPath $zipPath -Force
Write-Host "Mod package: $zipPath"
