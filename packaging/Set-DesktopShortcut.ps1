# Local release step. Run only after accepting the build on this PC.
[CmdletBinding()]
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\dist\L1Browser.exe'),
    [string]$Manifest = (Join-Path $PSScriptRoot '..\dist\packages\SHA256SUMS.txt'),
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Exe
if ($file -isnot [IO.FileInfo] -or $file.Name -ne 'L1Browser.exe' -or
    $file.VersionInfo.ProductName -ne 'L1Browser' -or
    $file.VersionInfo.ProductVersion -notmatch '^\d+\.\d+\.\d+(?:\+[\w.-]+)?$' -or
    $file.DirectoryName -match '\\(?:candidate|preview|bin|obj)(?:\\|$)') {
    throw 'Expected the accepted stable L1Browser.exe in its permanent folder.'
}
$entries = @(Get-Content -LiteralPath $Manifest | Where-Object { $_ -match '^[0-9a-f]{64}\s+\*?L1Browser\.exe$' })
if ($entries.Count -ne 1 -or $entries[0].Substring(0, 64) -ne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {
    throw 'The EXE does not match the release manifest.'
}

$desktop = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
if (!$desktop -or !(Test-Path -LiteralPath $desktop -PathType Container)) { throw 'Windows Desktop is unavailable.' }
$path = Join-Path $desktop 'L1 Browser.lnk'
$shell = New-Object -ComObject WScript.Shell
$exists = Test-Path -LiteralPath $path
if ($exists) {
    $item = Get-Item -LiteralPath $path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected object at the shortcut path.'
    }
} elseif ($VerifyOnly) { throw 'L1 Browser shortcut is missing.' }

function Test-L1DesktopLink($Link) {
    return ($Link.TargetPath -eq $file.FullName -and $Link.WorkingDirectory -eq $file.DirectoryName -and
        [string]::IsNullOrEmpty($Link.Arguments))
}

$link = $shell.CreateShortcut($path)
if (!$VerifyOnly -and !($exists -and (Test-L1DesktopLink $link))) {
    if ($exists -and ($link.Description -ne 'L1 Browser' -or
        [IO.Path]::GetFileName($link.TargetPath) -ne 'L1Browser.exe' -or $link.Arguments)) {
        throw 'This desktop shortcut is not managed by L1 Browser.'
    }
    $link.TargetPath = $file.FullName
    $link.WorkingDirectory = $file.DirectoryName
    $link.Arguments = ''
    $link.IconLocation = $file.FullName + ',0'
    $link.Description = 'L1 Browser'
    $link.Save()
}

# Read the saved file back through Windows Shell without starting the browser.
$saved = $shell.CreateShortcut($path)
if (!(Test-Path -LiteralPath $path -PathType Leaf) -or !(Test-L1DesktopLink $saved) -or
    !(Test-Path -LiteralPath $saved.TargetPath -PathType Leaf) -or
    !(Test-Path -LiteralPath $saved.WorkingDirectory -PathType Container)) {
    throw 'Invalid desktop shortcut target, working directory or arguments.'
}
[pscustomobject]@{
    Shortcut = $path
    TargetPath = $saved.TargetPath
    WorkingDirectory = $saved.WorkingDirectory
    Version = $file.VersionInfo.ProductVersion
}
