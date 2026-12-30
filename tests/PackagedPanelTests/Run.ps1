# Runs copies of a trusted local L1 Browser bundle. Artifacts stay under TEMP.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Exe,
    [switch] $Baseline,
    [switch] $Enter,
    [switch] $Video
)
$ErrorActionPreference = 'Stop'
$options = @((Resolve-Path -LiteralPath $Exe).Path)
if ($Baseline) { $options += '--baseline' }
if ($Enter) { $options += '--enter' }
if ($Video) { $options += '--frames' }
$report = @()
dotnet run --project $PSScriptRoot -p:NuGetAudit=false -- @options | Tee-Object -Variable report
$code = $LASTEXITCODE
$folder = $report | Where-Object { $_ -like 'Artifacts: *' } | Select-Object -First 1
if ($folder) {
    $folder = $folder.Substring('Artifacts: '.Length)
    $report | Set-Content -LiteralPath (Join-Path $folder 'result.txt') -Encoding utf8
}
if ($code -ne 0 -or !$folder) { throw "PackagedPanelTests failed ($code)" }
if ($Video) {
    $output = Join-Path $folder 'panel.mp4'
    ffmpeg -nostdin -hide_banner -loglevel error -framerate 8 -i (Join-Path $folder 'frames\frame%04d.png') `
        -an -vf 'pad=ceil(iw/2)*2:ceil(ih/2)*2' -c:v libx264 -preset fast -crf 16 -pix_fmt yuv420p -movflags +faststart $output
    if ($LASTEXITCODE) { throw 'Failed to encode PNG sequence' }
    Write-Output $output
}
