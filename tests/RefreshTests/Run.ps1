param(
    [string]$Dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source,
    [string]$Work = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Work)
$profile = Join-Path $root ('L1Refresh-' + [guid]::NewGuid().ToString('N'))
$previous = @($env:DOTNET_ROOT, $env:L1BROWSER_DATA, $env:TEMP, $env:TMP)
try {
    $env:DOTNET_ROOT = Split-Path -Parent $Dotnet
    $env:TEMP = $env:TMP = $root
    $env:L1BROWSER_DATA = $profile
    New-Item -ItemType Directory -Path $profile -Force | Out-Null
    Write-Output "Test profile $profile"
    $project = Join-Path $PSScriptRoot 'RefreshTests.csproj'
    & $Dotnet build $project -t:Rebuild -c Release -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Build failed' }
    $test = Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\win-x64\RefreshTests.dll'
    foreach ($phase in 'start','restart') {
        & $Dotnet $test $phase
        if ($LASTEXITCODE) { throw "Failed phase $phase" }
    }
} finally {
    $env:DOTNET_ROOT, $env:L1BROWSER_DATA, $env:TEMP, $env:TMP = $previous
}
