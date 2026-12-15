#requires -Version 7.3
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputPath)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\src\SkinManager.Harness'
$archive = [IO.Path]::GetFullPath($OutputPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($archive)) | Out-Null
$gzip = [IO.Compression.GZipStream]::new([IO.File]::Create($archive), [IO.Compression.CompressionLevel]::Optimal)
$tar = [System.Formats.Tar.TarWriter]::new($gzip)
try {
    foreach ($name in 'package.json', 'cordis.patch.yml', 'host.js', 'client.js') {
        $file = [IO.File]::OpenRead((Join-Path $source $name))
        try {
            $entry = [System.Formats.Tar.UstarTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, "package/$name")
            $entry.ModificationTime = [DateTimeOffset]::UnixEpoch
            $entry.DataStream = $file
            $tar.WriteEntry($entry)
        } finally {
            $file.Dispose()
        }
    }
} finally {
    $tar.Dispose()
}
