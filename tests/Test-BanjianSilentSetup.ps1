#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OlderSetup,
    [Parameter(Mandatory)][string] $NewerSetup,
    [Parameter(Mandatory)][string] $EvidenceDirectory,
    [string] $OlderManifest,
    [string] $NewerManifest
)

$ErrorActionPreference = 'Stop'
$evidence = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw 'Use a new evidence directory.' }

$install = Join-Path $env:ProgramW6432 'Banjian'
if ($evidence.TrimEnd('\') -ieq $install -or $evidence.StartsWith("$install\", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Keep evidence outside the fixed Banjian installation directory.'
}
$null = [IO.Directory]::CreateDirectory($evidence)
$keyPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\NovarkPower.Banjian.Machine_is1'
$setupFlags = @('/VERYSILENT', '/SP-', '/LANG=chinesesimplified', '/SUPPRESSMSGBOXES',
    '/NORESTART', '/NOCLOSEAPPLICATIONS', '/NORESTARTAPPLICATIONS')
$uninstallFlags = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$report = [ordered]@{
    status = 'FAILED'
    stage = 'guest-preflight'
    windowsBuild = $null
    setupFlags = $setupFlags
    packages = @()
    operations = [Collections.Generic.List[object]]::new()
    error = $null
    cleanup = 'not-needed'
}
$hive = $null
$beganInstall = $false
$timedOut = $false

function Confirm([bool] $Condition, [string] $Message) {
    if (!$Condition) {
        if (!$report.error) { $report.error = $Message }
        throw $Message
    }
}

function RegularFile([string] $Path) {
    if (!$Path) { return $false }
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    $item -is [IO.FileInfo] -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)
}

function Sha256([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Read-Package([string] $Setup, [string] $Manifest) {
    $path = (Resolve-Path -LiteralPath $Setup).ProviderPath
    Confirm ((RegularFile $path) -and [IO.Path]::GetExtension($path) -ieq '.exe') 'Setup must be a regular EXE file.'
    if (!$Manifest) { $Manifest = Join-Path ([IO.Path]::GetDirectoryName($path)) 'banjian-release.json' }
    $release = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
    $artifact = @($release.artifacts | Where-Object { $_.fileName -ceq [IO.Path]::GetFileName($path) })
    $validManifest = $release.schemaVersion -eq 1 -and $release.product -ceq 'Banjian' -and $release.platform -ceq 'win-x64' -and
        $release.version -cmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$' -and
        $release.windowsVersion -match '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$' -and
        $release.sourceCommit -match '^[0-9a-f]{40}$' -and $release.appExeSha256 -match '^[0-9a-f]{64}$' -and
        $release.appDllSha256 -match '^[0-9a-f]{64}$' -and $artifact.Count -eq 1 -and $artifact[0].sha256 -match '^[0-9a-f]{64}$'
    Confirm $validManifest 'Banjian package manifest is incomplete or does not identify this setup.'
    Confirm (((Get-Item -LiteralPath $path).Length -eq $artifact[0].sizeBytes) -and
        (Sha256 $path) -ieq $artifact[0].sha256) 'Setup size or SHA-256 does not match the supplied manifest.'
    [pscustomobject]@{ Path = $path; Sha256 = $artifact[0].sha256; Release = $release }
}

function Read-Registration {
    $key = $hive.OpenSubKey($keyPath)
    if (!$key) { return }
    try {
        [pscustomobject]@{
            Name = $key.GetValue('DisplayName')
            Version = $key.GetValue('DisplayVersion')
            Path = $key.GetValue('Inno Setup: App Path')
            Uninstall = $key.GetValue('UninstallString')
        }
    } finally { $key.Dispose() }
}

function Owned-Uninstaller($Package) {
    $entry = Read-Registration
    $exe = Join-Path $install 'Banjian.App.exe'
    $dll = Join-Path $install 'Banjian.App.dll'
    $directory = Get-Item -LiteralPath $install -ErrorAction SilentlyContinue
    $validInstall = $null -ne $entry -and $entry.Name -ceq 'Banjian' -and $entry.Version -ceq $Package.Release.version -and
        ([string]$entry.Path).TrimEnd('\') -ieq $install -and $directory -is [IO.DirectoryInfo] -and
        !($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -and (RegularFile $exe) -and (RegularFile $dll)
    Confirm $validInstall 'The fixed HKLM64 registration or installed payload is missing or unexpected.'
    $matchesPackage = (Sha256 $exe) -ieq $Package.Release.appExeSha256 -and (Sha256 $dll) -ieq $Package.Release.appDllSha256 -and
        [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ceq $Package.Release.windowsVersion
    Confirm $matchesPackage 'Installed version or payload hashes do not match the manifest.'
    $path = ([string]$entry.Uninstall).Trim('"')
    $validUninstall = $path -match '[\\/]unins[0-9]{3}\.exe$' -and
        $path -ieq (Join-Path $install ([IO.Path]::GetFileName($path))) -and (RegularFile $path)
    Confirm $validUninstall 'The registered uninstaller is not inside the verified Banjian installation.'
    $path
}

function Run-Installer([string] $Stage, [string] $File, [string[]] $Flags, [int] $Expected, [string] $Hash) {
    $report.stage = $Stage
    Confirm ((RegularFile $File) -and (Sha256 $File) -ieq $Hash) 'Executable content changed before the test step.'
    $logName = "$Stage.log"
    $arguments = $Flags + ('/LOG="{0}"' -f (Join-Path $evidence $logName))
    $process = Start-Process -FilePath $File -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit(180000)) {
            $script:timedOut = $true
            Confirm $false 'Installer timed out. Automatic cleanup is disabled while it may be running.'
        }
        $report.operations.Add([ordered]@{ stage = $Stage; expectedExit = $Expected; exitCode = $process.ExitCode; log = $logName })
        Confirm ($process.ExitCode -eq $Expected) 'Unexpected Inno exit code.'
    } finally { $process.Dispose() }
}

function Wait-Uninstalled {
    # Inno's original uninstaller can return before its temporary copy exits.
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if (!(Read-Registration) -and !(Test-Path -LiteralPath $install)) { return }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Confirm $false 'Uninstall left the fixed installation directory or registration.'
}

function Check-LockedFile([string] $Name, [string] $Stage, [string] $Setup, [string[]] $Flags,
    [int] $ExitCode, [string] $SetupHash, $Installed) {
    $path = Join-Path $install $Name
    $before = Sha256 $path
    $lock = [IO.File]::Open($path, 'Open', 'Read', 'Read')
    try { Run-Installer $Stage $Setup $Flags $ExitCode $SetupHash }
    finally { $lock.Dispose() }
    $null = Owned-Uninstaller $Installed
    Confirm ((Sha256 $path) -eq $before) 'A refused operation must preserve the occupied file.'
}

try {
    $computer = Get-CimInstance Win32_ComputerSystem
    $windows = Get-CimInstance Win32_OperatingSystem
    $report.windowsBuild = [int]$windows.BuildNumber
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    $isolatedGuest = $computer.Manufacturer -match '(?i)^VMware\b' -and $report.windowsBuild -eq 19045 -and
        $windows.ProductType -eq 1 -and [Environment]::Is64BitOperatingSystem -and
        $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Confirm $isolatedGuest 'Run elevated in the isolated Windows 10 22H2 VMware guest.'
    $hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    $parent = Get-Item -LiteralPath $env:ProgramW6432
    Confirm (!($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        !(Read-Registration) -and !(Test-Path -LiteralPath $install)) 'The fixed Banjian installation location must be unused in this guest.'

    $report.stage = 'verify-packages'
    $older = Read-Package $OlderSetup $OlderManifest
    $newer = Read-Package $NewerSetup $NewerManifest
    Confirm ([version]$older.Release.windowsVersion -lt [version]$newer.Release.windowsVersion -and
        $older.Release.version -cne $newer.Release.version) 'Provide two distinct releases with increasing Windows file versions.'
    $packages = @($older, $newer)
    $report.packages = @($packages | ForEach-Object {
        [ordered]@{ version = $_.Release.version; windowsVersion = $_.Release.windowsVersion;
            sourceCommit = $_.Release.sourceCommit; setupSha256 = $_.Sha256 }
    })

    $beganInstall = $true
    Run-Installer 'fresh-install' $older.Path $setupFlags 0 $older.Sha256
    $null = Owned-Uninstaller $older
    $upgradeFlags = $setupFlags + ('/DIR="{0}"' -f $install)
    Check-LockedFile 'Banjian.App.dll' 'busy-upgrade' $newer.Path $upgradeFlags 7 $newer.Sha256 $older
    Check-LockedFile 'Banjian.Core.dll' 'busy-core-upgrade' $newer.Path $upgradeFlags 7 $newer.Sha256 $older
    Check-LockedFile 'coreclr.dll' 'busy-runtime-upgrade' $newer.Path $upgradeFlags 7 $newer.Sha256 $older

    Run-Installer 'upgrade' $newer.Path $upgradeFlags 0 $newer.Sha256
    $null = Owned-Uninstaller $newer
    Run-Installer 'downgrade-blocked' $older.Path $upgradeFlags 7 $older.Sha256
    $uninstaller = Owned-Uninstaller $newer

    $uninstallHash = Sha256 $uninstaller
    Check-LockedFile 'Banjian.Core.dll' 'busy-core-uninstall' $uninstaller $uninstallFlags 1 $uninstallHash $newer
    Check-LockedFile 'coreclr.dll' 'busy-runtime-uninstall' $uninstaller $uninstallFlags 1 $uninstallHash $newer

    Run-Installer 'uninstall' $uninstaller $uninstallFlags 0 $uninstallHash
    Wait-Uninstalled
    $report.cleanup = 'removed-by-verified-uninstaller'
    $report.stage = 'complete'
    $report.status = 'PASSED'
} catch {
    if (!$report.error) { $report.error = $_.Exception.GetType().Name }
} finally {
    if ($beganInstall -and $report.status -ne 'PASSED') {
        $failedStage = $report.stage
        $report.cleanup = 'requires-inspection'
        try {
            if (!$timedOut) {
                $entry = Read-Registration
                $owned = @($packages | Where-Object { $entry -and $_.Release.version -ceq $entry.Version })
                if ($owned.Count -eq 1) {
                    $uninstaller = Owned-Uninstaller $owned[0]
                    Run-Installer 'cleanup' $uninstaller $uninstallFlags 0 (Sha256 $uninstaller)
                    Wait-Uninstalled
                    $report.cleanup = 'removed-by-verified-uninstaller'
                } elseif (!$entry -and !(Test-Path -LiteralPath $install)) { $report.cleanup = 'not-needed' }
            }
        } catch {
            $report.cleanup = 'requires-inspection'
        } finally { $report.stage = $failedStage }
    }
    if ($hive) { $hive.Dispose() }
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $evidence 'summary.json') -Encoding UTF8
}

if ($report.status -ne 'PASSED') { throw "Banjian silent setup failed at $($report.stage). See summary.json." }
