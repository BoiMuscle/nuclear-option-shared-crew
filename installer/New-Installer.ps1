[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')][string]$Repository,
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$launcher = @'
@echo off
setlocal DisableDelayedExpansion
set "SHAREDCREW_INSTALLER_FILE=%~f0"
rem Use the inbox Windows PowerShell modules even when started by PowerShell 7.
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "try { $text=[IO.File]::ReadAllText($env:SHAREDCREW_INSTALLER_FILE); $mark='# BEGIN '+'SHAREDCREW POWERSHELL'; $start=$text.IndexOf($mark); if ($start -lt 0) { throw 'Incomplete installer.' }; & ([scriptblock]::Create($text.Substring($start))); exit 0 } catch { Write-Host ('Installation stopped. '+$_.Exception.Message) -ForegroundColor Red; exit 1 }"
set "SHAREDCREW_EXIT=%errorlevel%"
if not defined SHAREDCREW_NO_PAUSE pause
exit /b %SHAREDCREW_EXIT%
# BEGIN SHAREDCREW POWERSHELL
'@
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'SharedCrewInstaller.ps1'))
$script = $launcher + "`r`n" + $source + "`r`nInstall-SharedCrew -Repository '$Repository' -GameDir `$env:SHAREDCREW_GAME_DIR`r`n"
$output = [IO.Path]::GetFullPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
[IO.File]::WriteAllText($output, ($script -replace '\r?\n', "`r`n"), [Text.UTF8Encoding]::new($false))
