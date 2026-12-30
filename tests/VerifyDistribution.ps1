# Only run the MSI transaction in an ephemeral GitHub-hosted Windows VM.
[CmdletBinding()]
param([string]$Output = (Join-Path $PSScriptRoot '..\dist'))
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$exe = Get-Item -LiteralPath (Join-Path $Output 'L1Browser.exe')
$version = [version]$exe.VersionInfo.FileVersion
$expected = $version.ToString(3)
$hash = (Get-FileHash -LiteralPath $exe.FullName).Hash
$archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Output 'L1Browser-portable-x64.zip'))
try {
    if (($archive.Entries.FullName | Sort-Object) -join ',' -cne 'L1Browser.exe,portable.flag') { throw 'Unexpected portable content' }
    $stream = $archive.GetEntry('L1Browser.exe').Open()
    try { if ((Get-FileHash -InputStream $stream).Hash -ne $hash) { throw 'Portable EXE mismatch' } }
    finally { $stream.Dispose() }
    $reader = [IO.StreamReader]::new($archive.GetEntry('portable.flag').Open())
    try { if ($reader.ReadToEnd().Trim() -ne $expected) { throw 'Portable version mismatch' } }
    finally { $reader.Dispose() }
}
finally { $archive.Dispose() }
Write-Output "Verified portable $expected ($hash)"
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$IsWindows) {
    Write-Output 'MSI installation skipped outside GitHub-hosted Windows'
    return
}
$installed = Join-Path $env:LOCALAPPDATA 'Programs\L1Browser'
$data = Join-Path $env:LOCALAPPDATA 'L1Browser'
if ((Test-Path -LiteralPath $installed) -or (Test-Path -LiteralPath $data) -or (Test-Path 'HKCU:\Software\L1Browser')) {
    throw 'MSI check requires an empty user profile'
}
function Install-TestPackage([string]$source, [string]$number) {
    $log = Join-Path $env:RUNNER_TEMP "upgrade-$number.log"
    $run = Start-Process -FilePath "$env:WINDIR\System32\msiexec.exe" -WindowStyle Hidden -Wait -PassThru -ArgumentList (
        '/i "{0}" /qn /norestart /l*v "{1}"' -f (Resolve-Path -LiteralPath $source).Path, $log)
    if ($run.ExitCode -ne 0) {
        Select-String -LiteralPath $log -Pattern 'Return value 3' -Context 6,1 | Select-Object -First 1
        throw "MSI $number failed ($($run.ExitCode))"
    }
    $installedExe = Get-Item -LiteralPath (Join-Path $installed 'L1Browser.exe')
    if ($installedExe.VersionInfo.FileVersion -ne "$number.0" -or
        (Get-Content -LiteralPath (Join-Path $installed 'installed.flag') -Raw).Trim() -ne $number) {
        throw "MSI installation content mismatch for $number"
    }
    Write-Output "Installed $number"
}
$old = Join-Path $env:RUNNER_TEMP 'L1Browser-1.3.1.msi'
Invoke-WebRequest -Uri 'https://github.com/RareMxxx/Browser/releases/download/v1.3.1/L1Browser-x64.msi' -OutFile $old -MaximumRetryCount 3
if ((Get-FileHash -LiteralPath $old).Hash -ne '654c53f0d91560aaa301a49169ae6930169c21ef9ccb6475a248965a04874835') {
    throw 'Unexpected baseline MSI'
}
Install-TestPackage $old '1.3.1'
$previous = Join-Path $installed 'L1Browser.exe'
if ((Get-FileHash -LiteralPath $previous).Hash -ne 'e23153c535ea5babccb60b2eae373886817eba78c5c70c3e7d8959604311ef3f') {
    throw 'Baseline EXE mismatch'
}
$previousMsi = Join-Path $env:RUNNER_TEMP 'L1Browser-1.4.0.msi'
Invoke-WebRequest -Uri 'https://github.com/RareMxxx/Browser/releases/download/v1.4.0/L1Browser-x64.msi' -OutFile $previousMsi -MaximumRetryCount 3
if ((Get-FileHash -LiteralPath $previousMsi).Hash -ne 'B6691F647E883B5C7040CB5E806913D47AD0B428D305B8D7F411F2B0059AE7B9') {
    throw 'Unexpected 1.4.0 MSI'
}
Install-TestPackage $previousMsi '1.4.0'
if ((Get-FileHash -LiteralPath $previous).Hash -ne 'BDA6941748166D1EB232925722BAC2A87EAC712EEE960D19A5E650CC8A2494B7') {
    throw 'Unexpected 1.4.0 EXE'
}
# The updater exercises copies in its own temporary directory, including replacement during use.
dotnet run --project (Join-Path $PSScriptRoot 'UpdateTests') -c Release --no-build -- --transition-running $previous $Output
if ($LASTEXITCODE) { throw 'EXE or portable transition failed' }
New-Item -ItemType Directory -Path $data | Out-Null
$session = Join-Path $data 'session.json'
Set-Content -LiteralPath $session -Value '{"Tabs":[{"Name":"Before upgrade"}],"HideAddresses":true}'
$sessionHash = (Get-FileHash -LiteralPath $session).Hash
$notebook = Join-Path $data 'notebook.json'
Set-Content -LiteralPath $notebook -Value '{"Entries":[{"Text":"Draft before upgrade"}]}'
$notebookHash = (Get-FileHash -LiteralPath $notebook).Hash
Install-TestPackage (Join-Path $Output 'L1Browser-x64.msi') $expected
if ((Get-FileHash -LiteralPath $session).Hash -ne $sessionHash) { throw 'User data changed during upgrade' }
if ((Get-FileHash -LiteralPath $notebook).Hash -ne $notebookHash) { throw 'Notebook changed during upgrade' }
if ((Get-FileHash -LiteralPath (Join-Path $installed 'L1Browser.exe')).Hash -ne $hash) { throw 'MSI EXE mismatch' }
Write-Output "Verified 1.3.1 -> 1.4.0 -> $expected MSI upgrade and session preservation"
