#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $KvPath,
    [Parameter(Mandatory)] [ValidatePattern('^[0-9a-fA-F]{40}$')] [string] $KvCommit,
    [Parameter(Mandatory)] [string] $EvidenceDirectory,
    [string] $PostgresBin = $env:PGBIN,
    [switch] $HomeworkHistory,
    [switch] $HomeworkEdit,
    [switch] $HomeworkTrash,
    [switch] $AllowWorkingTree,
    [switch] $LegacyKvSupportsEditReceipts,
    [string] $LegacyKvPath,
    [ValidatePattern('^[0-9a-fA-F]{40}$')] [string] $LegacyKvCommit
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (!$IsWindows -or [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
    throw 'Run the receipt checks from a Windows desktop session.'
}
if ([string]::IsNullOrWhiteSpace($PostgresBin)) {
    throw 'Set PGBIN or pass the directory containing the PostgreSQL executables.'
}
if (($HomeworkHistory -and $HomeworkEdit) -or ($HomeworkTrash -and ($HomeworkHistory -or $HomeworkEdit)) -or
    ($AllowWorkingTree -and !$HomeworkEdit)) {
    throw 'Choose a single test mode. AllowWorkingTree is explicit local opt-in for HomeworkEdit only.'
}
if (($LegacyKvPath -or $LegacyKvCommit -or $LegacyKvSupportsEditReceipts) -and (!$HomeworkEdit -or !$LegacyKvPath -or !$LegacyKvCommit -or $AllowWorkingTree)) {
    throw 'Pass both legacy checkout and commit with clean HomeworkEdit checkouts to test rollback.'
}
$kv = (Resolve-Path -LiteralPath $KvPath).ProviderPath
$pg = (Resolve-Path -LiteralPath $PostgresBin).ProviderPath
$evidence = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) {
    throw 'EvidenceDirectory must be a new directory.'
}

$head = git -C $kv rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $KvCommit.ToLowerInvariant()) {
    throw 'The KV checkout does not match the supplied full commit SHA.'
}
$changes = @(git -C $kv status --porcelain=v1 --untracked-files=normal)
if ($LASTEXITCODE -ne 0 -or ($changes.Count -gt 0 -and !$AllowWorkingTree)) {
    throw 'Use a clean KV checkout with its locked dependencies installed.'
}
if ($LegacyKvPath) {
    $legacy = (Resolve-Path -LiteralPath $LegacyKvPath).ProviderPath
    $legacyHead = git -C $legacy rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $legacyHead -cne $LegacyKvCommit.ToLowerInvariant() -or $legacyHead -ceq $head) {
        throw 'The legacy checkout must match the supplied commit and differ from the current KV checkout.'
    }
    $legacyChanges = @(git -C $legacy status --porcelain=v1 --untracked-files=normal)
    if ($LASTEXITCODE -ne 0 -or $legacyChanges.Count -gt 0 -or !(Test-Path (Join-Path $legacy 'node_modules/express/package.json'))) {
        throw 'Use a clean legacy KV checkout with its locked dependencies installed.'
    }
}

$prisma = Join-Path $kv 'node_modules/prisma/build/index.js'
if (!(Test-Path -LiteralPath $prisma -PathType Leaf)) {
    throw 'Install KV dependencies with pnpm install --frozen-lockfile first.'
}
$initdb = Join-Path $pg 'initdb.exe'
$pgCtl = Join-Path $pg 'pg_ctl.exe'
$psql = Join-Path $pg 'psql.exe'
foreach ($exe in @($initdb, $pgCtl, $psql)) {
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'PostgresBin is missing a required PostgreSQL executable.' }
}

$node = (Get-Command node -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$appRoot = Split-Path -Parent $PSScriptRoot
$privateParent = Split-Path -Parent $evidence
$private = Join-Path $privateParent ('banjian-kv-receipt-' + [Guid]::NewGuid().ToString('N'))
$data = Join-Path $private 'postgres'
$build = Join-Path $private 'build'
$fixturePath = Join-Path $private 'fixture'
$fixtureJson = Join-Path $fixturePath 'fixture.json'
$runPath = Join-Path $private 'run'
$reportPath = Join-Path $evidence 'report'
$report = [ordered]@{ status = 'FAILED'; kvCommit = $head; stage = 'setup'; checks = [ordered]@{} }
if ($HomeworkEdit) { $report.kvWorkingTree = $changes.Count -gt 0 }
if ($LegacyKvPath) { $report.legacyKvCommit = $legacyHead }
$fixture = $null
$failure = $null
$cleanupErrors = [Collections.Generic.List[string]]::new()
$dbUser = 'banjian'
$dbName = 'npclassworks_test_banjian_receipt'
$dbPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
$childEnv = @{
    NODE_ENV = 'test'
    BANJIAN_TEST_LEGACY_EDIT_RECEIPTS = if ($LegacyKvSupportsEditReceipts) { 'true' } else { 'false' }
    HOMEWORK_TRASH_ENABLED = if ($HomeworkTrash) { 'true' } else { 'false' }
    TEMP = (Join-Path $private 'temp')
    TMP = (Join-Path $private 'temp')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTENV_CONFIG_PATH = (Join-Path $private '.env')
    NO_PROXY = 'localhost,127.0.0.1'
    BANJIAN_FIXTURE_ADDRESS = '127.0.0.1'
    BANJIAN_WINDOWS_CHECKS_CLOAK = '1'
    JWT_ALG = 'HS256'
    JWT_SECRET = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    REFRESH_TOKEN_SECRET = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    PGCONNECT_TIMEOUT = '5'
    PGPASSWORD = $dbPassword
}

function Start-IsolatedProcess([string] $Executable, [string] $Directory, [string[]] $ArgumentList, [bool] $Capture) {
    $startInfo = [Diagnostics.ProcessStartInfo]::new($Executable)
    $startInfo.WorkingDirectory = $Directory
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $Capture
    $startInfo.RedirectStandardError = $Capture
    foreach ($key in @($startInfo.Environment.Keys)) {
        if ($key -match '^(BANJIAN_|NPEP_|PG|DATABASE_URL$|PRISMA_|NODE_OPTIONS$|DOTENV_|JWT_|REFRESH_TOKEN_|TRUST_PROXY$|OTEL_|AXIOM_)') {
            [void] $startInfo.Environment.Remove($key)
        }
    }
    foreach ($key in $childEnv.Keys) { $startInfo.Environment[$key] = $childEnv[$key] }
    foreach ($argument in $ArgumentList) { $startInfo.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($startInfo)
    if (!$process) { throw 'Failed to start a receipt-check process.' }
    [pscustomobject]@{
        Process = $process
        Output = if ($Capture) { $process.StandardOutput.ReadToEndAsync() }
        Errors = if ($Capture) { $process.StandardError.ReadToEndAsync() }
    }
}

function Stop-IsolatedProcess($Started) {
    if (!$Started) { return }
    try {
        if (!$Started.Process.HasExited) {
            try { $Started.Process.Kill($true) }
            catch { if (!$Started.Process.HasExited) { throw } }
            if (!$Started.Process.WaitForExit(10000)) { throw 'A receipt-check process did not exit.' }
        }
    } finally {
        $Started.Process.Dispose()
    }
}

function Invoke-Isolated([string] $Stage, [string] $Executable, [string] $Directory, [string[]] $ArgumentList,
                         [int] $TimeoutSeconds = 120, [switch] $NoCapture) {
    $report.stage = $Stage
    $started = Start-IsolatedProcess $Executable $Directory $ArgumentList (!$NoCapture)
    try {
        if (!$started.Process.WaitForExit($TimeoutSeconds * 1000)) {
            throw "$Stage timed out."
        }
        $exitCode = $started.Process.ExitCode
        $report.checks[$Stage] = @{ exitCode = $exitCode }
        if (!$NoCapture) {
            $output = $started.Output.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            [void] $started.Errors.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        }
        if ($exitCode -ne 0) { throw "$Stage exited with code $exitCode." }
        if (!$NoCapture) { return $output }
    } finally {
        Stop-IsolatedProcess $started
    }
}

try {
    [void] [IO.Directory]::CreateDirectory($reportPath)
    [void] [IO.Directory]::CreateDirectory($fixturePath)
    [void] [IO.Directory]::CreateDirectory($childEnv.TEMP)
    [IO.File]::WriteAllText($childEnv.DOTENV_CONFIG_PATH, '')

    $windowsProject = Join-Path $PSScriptRoot 'Banjian.WindowsChecks/Banjian.WindowsChecks.csproj'
    $windowsBuildOutput = if ($HomeworkHistory -or $HomeworkEdit -or $HomeworkTrash) { '--artifacts-path' } else { '--output' }
    [void] (Invoke-Isolated 'windows-build' $dotnet $appRoot @(
        'build', $windowsProject, '--configuration', 'Release', $windowsBuildOutput, $build, '--nologo',
        '--disable-build-servers', '-nr:false'
    ) -TimeoutSeconds 240)
    $checkExecutable = if ($HomeworkHistory -or $HomeworkEdit -or $HomeworkTrash) { 'bin/Banjian.WindowsChecks/release/Banjian.WindowsChecks.exe' } else { 'Banjian.WindowsChecks.exe' }
    $checkExe = Join-Path $build $checkExecutable

    $report.stage = 'postgres-prepare'
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { $port = $listener.LocalEndpoint.Port }
    finally { $listener.Stop() }
    $passwordFile = Join-Path $private 'postgres-password'
    [IO.File]::WriteAllText($passwordFile, $dbPassword + [Environment]::NewLine)
    [void] (Invoke-Isolated 'postgres-init' $initdb $private @(
        '-D', $data, '-U', $dbUser, '--auth=scram-sha-256', "--pwfile=$passwordFile", '--encoding=UTF8', '--locale=C'
    ))
    Remove-Item -LiteralPath $passwordFile

    # A Windows postgres child can keep pg_ctl's redirected pipes open after pg_ctl exits.
    Invoke-Isolated 'postgres-start' $pgCtl $private @(
        '-D', $data, '-l', (Join-Path $private 'postgres.log'),
        '-o', "-h 127.0.0.1 -p $port", '-w', '-t', '30', 'start'
    ) -TimeoutSeconds 40 -NoCapture
    $connection = @('-X', '-w', '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1', '-p', "$port", '-U', $dbUser, '-d', 'postgres')
    $identity = Invoke-Isolated 'postgres-identity' $psql $private ($connection + @('-A', '-t', '-c', 'show data_directory'))
    if ([IO.Path]::GetFullPath($identity.Trim().Replace('/', '\')) -ine $data) {
        throw 'The PostgreSQL listener is not the test-owned database.'
    }
    [void] (Invoke-Isolated 'postgres-create-database' $psql $private ($connection + @('-c', "CREATE DATABASE $dbName")))
    $childEnv.DATABASE_URL = "postgresql://$($dbUser):$($dbPassword)@127.0.0.1:$port/$dbName"
    [void] (Invoke-Isolated 'kv-migrations' $node $kv @($prisma, 'migrate', 'deploy') -TimeoutSeconds 180)

    $report.stage = 'fixture-certificate'
    $key = [Security.Cryptography.RSA]::Create(2048)
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=127.0.0.1', $key, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1
        )
        $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $san.AddIpAddress([Net.IPAddress]::Loopback)
        $request.CertificateExtensions.Add($san.Build())
        $now = [DateTimeOffset]::UtcNow
        $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddHours(1))
        try {
            [IO.File]::WriteAllText((Join-Path $fixturePath 'cert.pem'), $certificate.ExportCertificatePem())
            [IO.File]::WriteAllText((Join-Path $fixturePath 'key.pem'), $key.ExportPkcs8PrivateKeyPem())
        } finally { $certificate.Dispose() }
    } finally { $key.Dispose() }

    $report.stage = 'kv-fixture'
    $fixtureMode = if ($HomeworkHistory) { '--homework-history' } elseif ($HomeworkEdit -or $HomeworkTrash) { '--homework-edit' } else { '--expanded-board' }
    $fixtureArguments = @(
        (Join-Path $PSScriptRoot 'serve-kv-notices.mjs'), $kv, $fixturePath, '--entry', $fixtureMode
    )
    if ($LegacyKvPath) { $fixtureArguments += @('--legacy-kv', $legacy) }
    $fixture = Start-IsolatedProcess $node $kv $fixtureArguments $true
    $ready = $null
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($fixture.Process.HasExited) { throw "KV fixture exited before publishing readiness (code $($fixture.Process.ExitCode))." }
        if (Test-Path -LiteralPath $fixtureJson -PathType Leaf) {
            try { $ready = Get-Content -LiteralPath $fixtureJson -Raw | ConvertFrom-Json }
            catch { $ready = $null }  # The fixture creates this file before it has finished writing JSON.
            if ($ready) { break }
        }
        Start-Sleep -Milliseconds 200
    } while ($watch.Elapsed.TotalSeconds -lt 60)
    if (!$ready) { throw 'KV fixture readiness timed out.' }
    if ($ready.origin -notmatch '^https://127\.0\.0\.1:[0-9]+/?$') {
        throw 'KV fixture reported an unexpected origin.'
    }

    if ($LegacyKvPath) {
        try {
            [void] (Invoke-Isolated 'homework-edit-rollback' $checkExe $private @(
                $runPath, '--homework-edit-process', $fixtureJson, 'rollback'
            ))
        } finally {
            foreach ($artifact in @(Get-ChildItem -LiteralPath $runPath -File -ErrorAction SilentlyContinue | Where-Object {
                $_.Name -ceq 'edit-rollback-result.json' -or $_.Name -clike 'rollback-*.png'
            })) { Copy-Item -LiteralPath $artifact.FullName -Destination $reportPath }
        }
        $result = Get-Content -LiteralPath (Join-Path $reportPath 'edit-rollback-result.json') -Raw | ConvertFrom-Json
        if ($result.status -cne 'PASSED' -or $result.outcome.recoveryReads -ne 1 -or
            $result.outcome.recoveryWrites -ne 0 -or $result.outcome.receipts -ne 1) {
            throw 'Rollback did not recover the single original update without a new write.'
        }
        $report.rollback = $result.outcome
    } elseif ($HomeworkTrash) {
        try {
            [void] (Invoke-Isolated 'homework-trash' $checkExe $private @(
                $runPath, '--homework-edit-process', $fixtureJson, 'trash'
            ))
        } finally {
            $source = Join-Path $runPath 'edit-trash-result.json'
            if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $reportPath }
        }
        $result = Get-Content -LiteralPath (Join-Path $reportPath 'edit-trash-result.json') -Raw | ConvertFrom-Json
        if ($result.status -cne 'PASSED' -or !$result.outcome.restored) {
            throw 'Trash lookup, conflict review and restoration did not complete.'
        }
        $report.trash = $result.outcome
    } elseif ($HomeworkEdit) {
        try {
            foreach ($phase in @('seed', 'recover')) {
                [void] (Invoke-Isolated "homework-edit-$phase" $checkExe $private @($runPath, '--homework-edit-process', $fixtureJson, $phase))
            }
        } finally {
            foreach ($artifact in @('edit-seed-result.json', 'edit-recover-result.json', '01-edit-pending.png',
                    '02-edit-reopened-offline.png', '03-edit-original-receipt.png', '04-edit-version-conflict.png',
                    '05-edit-rebased-saved.png', '06-edit-pending-picker.png', '07-edit-unsent-offline.png',
                    '08-edit-unsent-withdrawn.png', '09-edit-discard-confirmation.png')) {
                $source = Join-Path $runPath $artifact
                if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $reportPath }
            }
        }
        $seed = Get-Content -LiteralPath (Join-Path $reportPath 'edit-seed-result.json') -Raw | ConvertFrom-Json
        $recovery = Get-Content -LiteralPath (Join-Path $reportPath 'edit-recover-result.json') -Raw | ConvertFrom-Json
        if ($seed.status -cne 'PASSED' -or $recovery.status -cne 'PASSED' -or $seed.processId -eq $recovery.processId -or
            $seed.outcome.requestId -cne $recovery.outcome.requestId -or $seed.outcome.resultId -cne $recovery.outcome.resultId -or
            $seed.outcome.otherRequestId -cne $recovery.outcome.otherRequestId -or
            $recovery.outcome.otherRequestId -ceq $recovery.outcome.requestId -or
            $recovery.outcome.recoveryWrites -ne 0 -or $recovery.outcome.recoveryReads -ne 2 -or
            $recovery.outcome.receipts -ne 2 -or !$recovery.outcome.otherTargetIntact -or
            !$recovery.outcome.unsentRecovered -or !$recovery.outcome.withdrawnDraftReadable -or !$recovery.outcome.unsentDiscarded) {
            throw 'The edit outcomes did not prove independent original lookups, an intact group split, and local recovery and discard of a withdrawn draft.'
        }
        $report.edit = $recovery.outcome
    } elseif ($HomeworkHistory) {
        try {
            [void] (Invoke-Isolated 'homework-history' $checkExe $private @($runPath, '--homework-history', $fixtureJson))
        } finally {
            foreach ($artifact in @('history-result.json', '01-history-card.png', '02-history-current.png', '03-history-older.png')) {
                $source = Join-Path $runPath $artifact
                if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $reportPath }
            }
        }
        $historyResult = Get-Content -LiteralPath (Join-Path $reportPath 'history-result.json') -Raw | ConvertFrom-Json
        if ($historyResult.status -cne 'PASSED' -or $historyResult.outcome.versions -ne 2 -or $historyResult.outcome.writes -ne 0) {
            throw 'Homework history did not preserve both original versions in the isolated database.'
        }
        $report.history = $historyResult.outcome
    } else {
        foreach ($phase in @('seed', 'recover')) {
            [void] (Invoke-Isolated "receipt-$phase" $checkExe $private @($runPath, '--receipt-process', $fixtureJson, $phase))
        }

        $report.stage = 'receipt-evidence'
        $seed = Get-Content -LiteralPath (Join-Path $runPath 'seed-result.json') -Raw | ConvertFrom-Json
        $recovery = Get-Content -LiteralPath (Join-Path $runPath 'result.json') -Raw | ConvertFrom-Json
        $seedOutcome = $seed.outcome
        $result = $recovery.outcome
        if ($seed.status -cne 'PASSED' -or $recovery.status -cne 'PASSED' -or
            [guid] $seedOutcome.requestId -eq [guid]::Empty -or $seedOutcome.requestId -cne $result.requestId -or
            $seed.processId -le 0 -or $recovery.processId -le 0 -or $seed.processId -eq $recovery.processId -or
            $seed.processId -ne $result.priorPid -or $recovery.processId -ne $result.recoveryPid -or
            $seedOutcome.workspaces -lt 21 -or $seedOutcome.assignments -le 2 -or
            $seedOutcome.posts -ne 1 -or $seedOutcome.reads -ne 0 -or
            $result.readDelta -ne 1 -or $result.postDelta -ne 0 -or $result.committedRows -ne 1 -or
            $result.oldTargetLinked -isnot [bool] -or $result.oldTargetLinked) {
            throw 'The receipt outcomes did not prove one read, zero new writes and one original row after restart.'
        }
        $report.receipt = [ordered]@{
            requestId = [guid] $result.requestId
            workspaces = [int] $seedOutcome.workspaces
            assignments = [int] $seedOutcome.assignments
            seedProcess = [int] $seed.processId
            recoveryProcess = [int] $recovery.processId
            originalPosts = [int] $seedOutcome.posts
            receiptReads = [int] $result.readDelta
            recoveryPosts = [int] $result.postDelta
            committedRows = [int] $result.committedRows
            oldTargetLinked = [bool] $result.oldTargetLinked
        }
    }
    $report.status = 'PASSED'
    $report.stage = 'complete'
} catch {
    # Avoid exporting errors and logs from subprocesses that can contain fixture or database credentials.
    $failure = $report.stage
} finally {
    try { Stop-IsolatedProcess $fixture }
    catch { $cleanupErrors.Add('kv-fixture') }

    if (Test-Path -LiteralPath (Join-Path $data 'postmaster.pid') -PathType Leaf) {
        $priorStage = $report.stage
        try { Invoke-Isolated 'postgres-stop' $pgCtl $private @('-D', $data, '-w', '-t', '30', '-m', 'fast', 'stop') -TimeoutSeconds 40 -NoCapture }
        catch { $cleanupErrors.Add('postgres-stop') }
        finally { $report.stage = $priorStage }
    }

    if ($cleanupErrors.Count -eq 0 -and (Test-Path -LiteralPath $private)) {
        try {
            if ([IO.Path]::GetFullPath($private) -cne $private -or (Split-Path -Parent $private) -cne $privateParent -or
                (Split-Path -Leaf $private) -cnotmatch '^banjian-kv-receipt-[0-9a-f]{32}$') {
                throw 'Unexpected private test directory.'
            }
            # Child processes share this run's TEMP. Give released files a bounded
            # grace period, but never report a pass if the directory remains.
            for ($attempt = 0; ; $attempt++) {
                try {
                    Remove-Item -LiteralPath $private -Recurse -Force -ErrorAction Stop
                    if (Test-Path -LiteralPath $private) { throw 'Private directory remains.' }
                    break
                } catch {
                    if (!(Test-Path -LiteralPath $private)) { break }
                    if ($attempt -ge 5) { throw }
                    Start-Sleep -Milliseconds (200 * [math]::Pow(2, $attempt))
                }
            }
        } catch {
            $cleanupErrors.Add('private-directory')
            $report.cleanupFailureType = $_.Exception.GetType().Name
            $report.cleanupFailureCategory = $_.CategoryInfo.Category.ToString()
        }
    }
    $report.cleanupErrors = $cleanupErrors.ToArray()
    if ($cleanupErrors.Count -gt 0) { $report.status = 'FAILED' }
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $reportPath 'summary.json') -Encoding utf8
}

if ($failure -or $cleanupErrors.Count -gt 0) {
    $stage = if ($failure) { $failure } else { 'cleanup' }
    throw "KV receipt gate failed at $stage. See $reportPath for the safe report."
}
Write-Output "KV receipt gate passed. Safe report: $reportPath"
