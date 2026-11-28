#Requires -Version 7.4
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$depsRoot = Join-Path $PSScriptRoot '.deps'
New-Item -ItemType Directory -Force -Path $depsRoot | Out-Null

function Get-VerifiedDownload([string]$Url, [string]$Path, [string]$Sha256) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Sha256) {
        curl.exe --fail --location --silent --show-error --retry 3 --max-time 420 --output $Path $Url
    }

    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Download did not match its published SHA-256: $Url"
    }
}

$version = '0.5.4'
$apiDirectory = Join-Path $depsRoot "StarMap-$version"
$archive = Join-Path $depsRoot "StarMap-$version.zip"
$starMapUrl = "https://github.com/StarMapLoader/StarMap/releases/download/$version/StarMap-$version.zip"

New-Item -ItemType Directory -Force -Path $apiDirectory | Out-Null
Get-VerifiedDownload $starMapUrl $archive 'bcf14ac68dfb6558152586fd98776fc5013006a0406c37792f5f6afcf0561366'

$apiPath = Join-Path $apiDirectory 'StarMap.API.dll'
$zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
try {
    $entry = $zip.GetEntry('StarMap.API.dll')
    if ($null -eq $entry) {
        throw "StarMap $version archive did not contain StarMap.API.dll."
    }

    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $apiPath, $true)
    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('0Harmony.dll'), (Join-Path $apiDirectory '0Harmony.dll'), $true)
}
finally {
    $zip.Dispose()
}

Write-Host "StarMap $version build reference: $apiPath"

$vulkan = Join-Path $depsRoot 'VulkanSDK-1.4.363.1'
$vulkanFiles = @(
    'Include\vulkan\vulkan.h'
    'Lib\vulkan-1.lib'
    'Bin\glslc.exe'
)
if ($vulkanFiles | Where-Object { !(Test-Path -LiteralPath (Join-Path $vulkan $_) -PathType Leaf) }) {
    $installerName = 'vulkansdk-windows-X64-1.4.363.1.exe'
    $installerPath = Join-Path $depsRoot $installerName
    $vulkanUrl = "https://sdk.lunarg.com/sdk/download/1.4.363.1/windows/$installerName"
    Get-VerifiedDownload $vulkanUrl $installerPath 'c02932bd9a968b22d404536108adaacac908c081cd6b0113f5bfefc523dd0a6a'

    $arguments = '--root "{0}" --accept-licenses --default-answer --confirm-command install copy_only=1' -f $vulkan
    $installer = Start-Process -FilePath $installerPath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($installer.ExitCode -ne 0) {
        throw "Vulkan SDK installer returned exit code $($installer.ExitCode)."
    }
}

$dlss = Join-Path $depsRoot 'DLSS-310.9.16'
$dlssCommit = '9981c6350dc58c0ce21f024fd65e31e851c31689'
$dlssFiles = @(
    'include\nvsdk_ngx_vk.h'
    'lib\Windows_x86_64\x64\nvsdk_ngx_s.lib'
    'lib\Windows_x86_64\dev\nvngx_dlss.dll'
    'lib\Windows_x86_64\rel\nvngx_dlss.dll'
)
if (!(Test-Path -LiteralPath (Join-Path $dlss '.git') -PathType Container)) {
    git clone --quiet --depth 1 --filter=blob:none --no-checkout --branch v310.9.16 'https://github.com/NVIDIA/DLSS.git' $dlss
}
if ((git -C $dlss rev-parse HEAD) -ne $dlssCommit) {
    throw "Unexpected DLSS SDK checkout at $dlss. Expected $dlssCommit."
}
if ($dlssFiles | Where-Object { !(Test-Path -LiteralPath (Join-Path $dlss $_) -PathType Leaf) }) {
    $dlssPaths = @(
        '/include/'
        '/LICENSE.txt'
        '/README.md'
        '/doc/DLSS_Programming_Guide_Release.pdf'
        '/lib/Windows_x86_64/x64/'
        '/lib/Windows_x86_64/dev/nvngx_dlss.dll'
        '/lib/Windows_x86_64/rel/nvngx_dlss.dll'
    )
    git -C $dlss sparse-checkout set --no-cone @dlssPaths
    git -C $dlss checkout --quiet --detach $dlssCommit
}

$streamline = Join-Path $depsRoot 'Streamline-2.14.16'
$streamlineFiles = @(
    'include\sl.h'
    'include\sl_dlss_g.h'
    'lib\x64\sl.interposer.lib'
    'bin\x64\sl.interposer.dll'
    'bin\x64\sl.dlss_g.dll'
    'bin\x64\nvngx_dlssg.dll'
)
if ($streamlineFiles | Where-Object { !(Test-Path -LiteralPath (Join-Path $streamline $_) -PathType Leaf) }) {
    $streamlineArchive = Join-Path $depsRoot 'streamline-sdk-v2.14.16.zip'
    $streamlineUrl = 'https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.16/streamline-sdk-v2.14.16.zip'
    Get-VerifiedDownload $streamlineUrl $streamlineArchive '32041e51db0cab709a271b72a352281b690c2abbd669a827809401a5dd23956b'
    Expand-Archive -LiteralPath $streamlineArchive -DestinationPath $streamline -Force
}

$requiredFiles = @(
    $vulkanFiles | ForEach-Object { Join-Path $vulkan $_ }
    $dlssFiles | ForEach-Object { Join-Path $dlss $_ }
    $streamlineFiles | ForEach-Object { Join-Path $streamline $_ }
)
foreach ($path in $requiredFiles) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Expected SDK file was not found: $path"
    }
}

Write-Host "Vulkan SDK: $vulkan"
Write-Host "DLSS Super Resolution SDK: $dlss"
Write-Host "Streamline SDK: $streamline"
