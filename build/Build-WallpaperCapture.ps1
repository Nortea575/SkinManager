[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\native\win-x64'))

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\src\SkinManager.Capture\Capture.cpp'
$bin = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$work = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetDirectoryName($bin)) ("capture-" + [guid]::NewGuid().ToString('N')))).FullName
$beforeTemp, $beforeTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $work
    if ($env:VSCMD_ARG_TGT_ARCH -ne 'x64' -or !(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (!$vs) { throw 'Install Visual Studio C++ x64 tools and the Windows SDK.' }
        Import-Module (Join-Path $vs 'Common7\Tools\Microsoft.VisualStudio.DevShell.dll')
        Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64 -no_logo'
    }
    & cl.exe /nologo /std:c++20 /O2 /MT /EHsc /utf-8 /W4 /DNDEBUG "/Fo:$work\capture.obj" "/Fe:$work\SkinManager.Capture.exe" $source
    if ($LASTEXITCODE) { throw "Native capture build failed ($LASTEXITCODE)." }
    Copy-Item -LiteralPath "$work\SkinManager.Capture.exe" -Destination "$bin\SkinManager.Capture.exe" -Force
} finally {
    $env:TEMP, $env:TMP = $beforeTemp, $beforeTmp
    foreach ($file in 'capture.obj', 'SkinManager.Capture.exe') {
        $path = Join-Path $work $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    [IO.Directory]::Delete($work)
}
