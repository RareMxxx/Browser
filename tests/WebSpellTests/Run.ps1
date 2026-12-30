param(
    [string]$Dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source,
    [string]$Work = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Work)
$profile = Join-Path $root ('L1WebSpell-' + [guid]::NewGuid().ToString('N'))
$previous = @($env:DOTNET_ROOT, $env:L1BROWSER_DATA, $env:TEMP, $env:TMP, $env:WEBVIEW2_USER_DATA_FOLDER, $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS)
try {
    $env:DOTNET_ROOT = Split-Path -Parent $Dotnet
    $env:TEMP = $env:TMP = $root
    $env:L1BROWSER_DATA = $profile
    $env:WEBVIEW2_USER_DATA_FOLDER = Join-Path $profile 'WebView2'
    $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = '--disable-background-networking --disable-component-update --host-resolver-rules="MAP * ~NOTFOUND, EXCLUDE localhost"'
    New-Item -ItemType Directory -Path $profile -Force | Out-Null
    Write-Output "Test profile $profile"
    $project = Join-Path $PSScriptRoot 'WebSpellTests.csproj'
    $source = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
    & $Dotnet build $project -c Release --source $source -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Build failed' }
    $test = Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\win-x64\WebSpellTests.dll'
    & $Dotnet $test | Tee-Object -FilePath (Join-Path $profile 'results.log')
    if ($LASTEXITCODE) { throw 'Failed WebSpellTests' }
} finally {
    $env:DOTNET_ROOT, $env:L1BROWSER_DATA, $env:TEMP, $env:TMP, $env:WEBVIEW2_USER_DATA_FOLDER, $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = $previous
}
