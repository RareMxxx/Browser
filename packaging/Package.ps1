[CmdletBinding()]
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\dist\L1Browser.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '..\dist\packages'),
    [string]$Wix = (Join-Path $PSScriptRoot '..\.tools\wix\wix.exe')
)

$ErrorActionPreference = 'Stop'
$executable = Get-Item -LiteralPath $Exe
$compiler = (Get-Item -LiteralPath $Wix).FullName
$versionInfo = $executable.VersionInfo
$version = '{0}.{1}.{2}' -f $versionInfo.FileMajorPart, $versionInfo.FileMinorPart, $versionInfo.FileBuildPart
if ($version -eq '0.0.0') { throw 'The input executable must have a Windows file version.' }

$folder = (New-Item -Path $Output -ItemType Directory -Force).FullName
$msi = Join-Path $folder 'L1Browser-x64.msi'
$zip = Join-Path $folder 'L1Browser-portable-x64.zip'
$source = Join-Path $PSScriptRoot 'L1Browser.wxs'
$icon = Join-Path $PSScriptRoot '..\Assets\L1.ico'
$marker = [IO.Path]::GetTempFileName()
$archive = Join-Path $folder ([IO.Path]::GetRandomFileName())
try {
    Set-Content -LiteralPath $marker -Value $version -Encoding ascii
    & $compiler build $source -arch x64 -pdbtype none -o $msi -d "Exe=$($executable.FullName)" -d "Marker=$marker" -d "Version=$version" -d "Icon=$icon"
    if ($LASTEXITCODE -ne 0) { throw "WiX build failed ($LASTEXITCODE)." }

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $stream = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($stream, $executable.FullName, 'L1Browser.exe', [IO.Compression.CompressionLevel]::NoCompression)
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($stream, $marker, 'portable.flag')
    }
    finally { $stream.Dispose() }
    Move-Item -LiteralPath $archive -Destination $zip -Force
    Get-Item -LiteralPath $msi, $zip
}
finally {
    [IO.File]::Delete($marker)
    [IO.File]::Delete($archive)
}
