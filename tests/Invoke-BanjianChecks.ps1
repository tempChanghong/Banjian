#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$EvidenceDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

if (!$IsWindows) {
    throw 'Run the Banjian checks on Windows.'
}

$root = Split-Path -Parent $PSScriptRoot
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) {
    throw 'Choose a new evidence directory so results cannot be reused from a previous run.'
}
$null = New-Item -ItemType Directory -Path $evidence
$results = [ordered]@{ status = 'failed'; checks = [ordered]@{} }
$oldCloak = [Environment]::GetEnvironmentVariable('BANJIAN_WINDOWS_CHECKS_CLOAK', 'Process')

$oldTemp = [Environment]::GetEnvironmentVariable('TEMP', 'Process')
$oldTmp = [Environment]::GetEnvironmentVariable('TMP', 'Process')

function Invoke-Check([string]$Name, [string[]]$Arguments) {
    Write-Host "Running $Name"
    & dotnet @Arguments 2>&1 | Tee-Object -FilePath (Join-Path $evidence "$Name.log") | Out-Host
    $code = $LASTEXITCODE
    $results.checks[$Name] = $code
    if ($code -ne 0) {
        throw "$Name exited with code $code."
    }
}

Push-Location $root
try {
    $env:TEMP = (New-Item -ItemType Directory -Path (Join-Path $evidence 'temp')).FullName
    $env:TMP = $env:TEMP
    $env:BANJIAN_WINDOWS_CHECKS_CLOAK = '1'
    Invoke-Check 'build' @('build', 'Banjian.sln', '-c', 'Release', '--nologo')
    Invoke-Check 'core' @('run', '--project', 'tests/Banjian.Checks', '-c', 'Release', '--no-build')

    if (![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0) {
        throw 'The Banjian window checks require an interactive Windows session.'
    }

    # These cases exercise behavior. Frame timing and the real system keyboard stay in Win10 acceptance.
    foreach ($check in @('entry-local', 'entry-destination-refresh', 'entry-receipt-scope', 'entry-deadlines',
            'notice-reading-interaction', 'notice-disconnect', 'startup-login', 'startup-preset',
            'startup-disconnect-and-recovery', 'entry-keyboard-geometry', 'touch-keyboard-trigger',
            'entry-scroll-perf', 'display-settings', 'crowded-reading', 'review-round2', 'review-round3', 'review-round4',
            'study-companion-reading', 'study-edit-window')) {
        Invoke-Check $check @('run', '--project', 'tests/Banjian.WindowsChecks', '-c', 'Release', '--no-build',
            '--', (Join-Path $evidence $check), "--$check")
    }
    $results.status = 'passed'
} finally {
    [Environment]::SetEnvironmentVariable('BANJIAN_WINDOWS_CHECKS_CLOAK', $oldCloak, 'Process')
    [Environment]::SetEnvironmentVariable('TEMP', $oldTemp, 'Process')
    [Environment]::SetEnvironmentVariable('TMP', $oldTmp, 'Process')
    Pop-Location
    $results | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $evidence 'check-results.json') -Encoding utf8
}
