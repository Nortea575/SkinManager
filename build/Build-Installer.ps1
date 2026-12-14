[CmdletBinding()]
param(
    [string]$DesktopPublishDirectory,
    [string]$AgentPublishDirectory,
    [string]$CompilerPath,
    [string]$StageDirectory,
    [string]$OutputDirectory,
    [string]$MediaToolsDirectory
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$artifactsRoot = Join-Path $projectRoot 'artifacts'
$DesktopPublishDirectory = if ($DesktopPublishDirectory) { $DesktopPublishDirectory } else { Join-Path $artifactsRoot 'publish\desktop' }
$AgentPublishDirectory = if ($AgentPublishDirectory) { $AgentPublishDirectory } else { Join-Path $artifactsRoot 'publish\agent' }
$stageDirectory = if ($StageDirectory) { [IO.Path]::GetFullPath($StageDirectory) } else { Join-Path $artifactsRoot 'publish\installer-stage' }
$setupScript = Join-Path $PSScriptRoot 'installer\SkinManager.iss'
$languageFile = Join-Path $PSScriptRoot 'installer\ChineseSimplified.isl'
$outputDirectory = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $artifactsRoot 'release' }
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $projectRoot 'Directory.Build.props'))).Project.PropertyGroup.Version

foreach ($requiredFile in @(
    (Join-Path $DesktopPublishDirectory 'SkinManager.exe'),
    (Join-Path $DesktopPublishDirectory 'ThirdPartyNotices.txt'),
    (Join-Path $AgentPublishDirectory 'SkinManager.Agent.exe')
)) {
    if (-not (Test-Path -LiteralPath $requiredFile)) {
        throw "Missing publish input: $requiredFile"
    }
}

if (-not $CompilerPath) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) {
        $CompilerPath = $command.Source
    } else {
        throw 'Inno Setup compiler not found. Supply -CompilerPath.'
    }
}

if (-not (Test-Path -LiteralPath $CompilerPath)) {
    throw "Inno Setup compiler not found: $CompilerPath"
}
if (-not (Test-Path -LiteralPath $languageFile)) {
    throw "Simplified Chinese language file not found: $languageFile"
}

New-Item -ItemType Directory -Path $stageDirectory,$outputDirectory -Force | Out-Null
$files = @('SkinManager.exe', 'SkinManager.Agent.exe', 'ThirdPartyNotices.txt')
foreach ($name in $files) {
    $source = if ($name -eq 'SkinManager.Agent.exe') { $AgentPublishDirectory } else { $DesktopPublishDirectory }
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $stageDirectory $name) -Force
}
foreach ($name in $files[0..1]) {
    $actual = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stageDirectory $name)).ProductVersion
    if ($actual -ne $version) { throw "$name has product version $actual, expected $version" }
}

$defines = @("/DProductVersion=$version", "/DPublishRoot=$stageDirectory", "/O$outputDirectory")
if (Test-Path -LiteralPath (Join-Path $DesktopPublishDirectory 'SkinManager.Capture.exe')) {
    Copy-Item -LiteralPath (Join-Path $DesktopPublishDirectory 'SkinManager.Capture.exe') -Destination $stageDirectory -Force
    $files += 'SkinManager.Capture.exe'
    $defines += '/DIncludeWallpaperCapture'
}
$webRuntime = Join-Path $DesktopPublishDirectory 'WebWallGL'
$webFiles = @()
if (Test-Path -LiteralPath $webRuntime -PathType Container) {
    $webRuntime = (Resolve-Path -LiteralPath $webRuntime).ProviderPath
    foreach ($required in 'render.mjs', 'sandbox.mjs', 'node_modules\webwallgl\webwallgl.mjs',
            'node_modules\@webwallgl\editor\webwallgl-editor.mjs', 'node_modules\mediabunny\dist\bundles\mediabunny.min.mjs',
            'node_modules\playwright-core\lib\coreBundle.js', 'node_modules\pngjs\lib\png.js') {
        if (-not (Test-Path -LiteralPath (Join-Path $webRuntime $required) -PathType Leaf)) {
            throw "Missing WebWallGL runtime file: $required"
        }
    }
    $webFiles = Get-ChildItem -LiteralPath $webRuntime -Recurse -File
    $defines += "/DWebWallGLRoot=$webRuntime"
}
if ($MediaToolsDirectory) {
    $mediaFiles = @('ffmpeg.exe', 'ffprobe.exe')
    foreach ($name in $mediaFiles) {
        Copy-Item -LiteralPath (Join-Path $MediaToolsDirectory $name) -Destination (Join-Path $stageDirectory $name) -Force
    }
    $license = Get-Content -LiteralPath (Join-Path $MediaToolsDirectory 'LICENSE') -Raw -Encoding utf8
    $notice = @"

FFmpeg and FFprobe
Copyright (c) the FFmpeg developers
Windows essentials builds: https://www.gyan.dev/ffmpeg/builds/
Source code: https://ffmpeg.org/download.html
Build configuration: ffmpeg.exe -buildconf
$license
"@
    Add-Content -LiteralPath (Join-Path $stageDirectory 'ThirdPartyNotices.txt') -Value $notice -Encoding utf8
    $files += $mediaFiles
    $defines += '/DIncludeVideoTools'
}
& $CompilerPath @defines $setupScript
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = Join-Path $outputDirectory "SkinManager-Portable-$version-win-x64.zip"
$tempZip = "$zipPath.partial"
$outStream = [IO.File]::Create($tempZip)
try {
    $zip = [IO.Compression.ZipArchive]::new($outStream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($name in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $stageDirectory $name), $name) | Out-Null
        }
        foreach ($file in $webFiles) {
            $entry = 'WebWallGL/' + $file.FullName.Substring($webRuntime.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry) | Out-Null
        }
        $zip.CreateEntry('SkinManager.portable') | Out-Null
    } finally { $zip.Dispose() }
} finally { $outStream.Dispose() }
Move-Item -LiteralPath $tempZip -Destination $zipPath -Force
