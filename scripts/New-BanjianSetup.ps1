#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Candidate')]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$')]
    [string] $Version,

    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$')]
    [string] $WindowsVersion,

    [Parameter(Mandatory)]
    [string] $OutputDirectory,

    [Parameter(Mandatory)]
    [string] $IsccPath,

    [string] $SourceDirectory = (Split-Path -Parent $PSScriptRoot),

    [switch] $IncludePortable,

    [Parameter(ParameterSetName = 'Candidate', Mandatory)]
    [switch] $UnsignedCandidate,

    [Parameter(ParameterSetName = 'Candidate')]
    [switch] $AllowWorkingTree,

    [Parameter(ParameterSetName = 'Signed', Mandatory)]
    [string] $SignToolPath,

    [Parameter(ParameterSetName = 'Signed', Mandatory)]
    [ValidatePattern('^[a-fA-F0-9]{40}$')]
    [string] $SigningThumbprint,

    [Parameter(ParameterSetName = 'Signed', Mandatory)]
    [ValidatePattern('^https://[A-Za-z0-9.:/-]+$')]
    [string] $TimestampUri
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Use Windows to build a Banjian setup.' }
if ($PSCmdlet.ParameterSetName -eq 'Candidate' -and !$UnsignedCandidate) { throw 'Choose -UnsignedCandidate explicitly for an unsigned test package.' }
$signed = $PSCmdlet.ParameterSetName -eq 'Signed'
$numeric = [version]$WindowsVersion
$versionCore = $Version.Split('-')[0]
if ($numeric.ToString(4) -cne $WindowsVersion -or $numeric.ToString(3) -cne $versionCore -or
    @($numeric.Major, $numeric.Minor, $numeric.Build, $numeric.Revision).Where({ $_ -gt 65535 }).Count -ne 0) {
    throw 'WindowsVersion must use the same first three canonical segments as Version with a fourth Windows revision, each 0–65535.'
}

function Get-Compiler([string] $Path, [string] $Name) {
    $tool = Get-Item -LiteralPath $Path
    if ($tool -isnot [IO.FileInfo] -or $tool.Name -ine $Name -or
        ($tool.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Choose a regular $Name executable."
    }
    return $tool
}

function Get-SourceStatus([string] $Root) {
    $status = @(git -C $Root status --porcelain=v1 --untracked-files=all)
    if ($LASTEXITCODE -ne 0) { throw 'Could not read Git working-tree status.' }
    return $status
}

function Get-Sha256([string] $Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-PackageArtifact([string] $Path) {
    $file = Get-Item -LiteralPath $Path
    return [ordered]@{ fileName = $file.Name; sizeBytes = $file.Length; sha256 = Get-Sha256 $file.FullName }
}

function Assert-Signature([string] $Path, [string] $Thumbprint) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ine $Thumbprint -or !$signature.TimeStamperCertificate) {
        throw "The signature or trusted timestamp on $([IO.Path]::GetFileName($Path)) did not validate."
    }
}

$compiler = Get-Compiler $IsccPath 'ISCC.exe'
$signer = if ($signed) { Get-Compiler $SignToolPath 'signtool.exe' }
$sourceRoot = (Get-Item -LiteralPath $SourceDirectory).FullName
$gitTop = git -C $sourceRoot rev-parse --show-toplevel
if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath($gitTop).TrimEnd('\', '/') -ine $sourceRoot.TrimEnd('\', '/')) {
    throw 'SourceDirectory must be the root of a Banjian Git checkout.'
}
$sourceCommit = git -C $sourceRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $sourceCommit -cnotmatch '^[a-f0-9]{40}$') { throw 'Could not identify the source commit.' }
$sourceStatus = @(Get-SourceStatus $sourceRoot)
if ($sourceStatus.Count -gt 0 -and !$AllowWorkingTree) {
    throw 'Use a clean source checkout. Unsigned local experiments may opt in with -AllowWorkingTree.'
}

$repository = Split-Path -Parent $PSScriptRoot
$definition = Join-Path $repository 'installer/Banjian.iss'
$project = Join-Path $sourceRoot 'src/Banjian.App/Banjian.App.csproj'
$license = Join-Path $sourceRoot 'LICENSE'
if (!(Test-Path -LiteralPath $project -PathType Leaf)) { throw 'Banjian.App project not found in SourceDirectory.' }
if (!(Test-Path -LiteralPath $license -PathType Leaf)) { throw 'The source checkout is missing LICENSE.' }
$definitionHash = Get-Sha256 $definition
$recipeHash = Get-Sha256 $PSCommandPath
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) { throw 'Choose a new output directory to preserve existing packages and hashes.' }

$parentPath = [IO.Path]::GetDirectoryName($destination)
$parent = [IO.Directory]::CreateDirectory($parentPath)
$stage = [IO.Directory]::CreateDirectory((Join-Path $parent.FullName ('.banjian-setup-' + [Guid]::NewGuid().ToString('N'))))
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
try {
    $env:TEMP = [IO.Directory]::CreateDirectory((Join-Path $stage.FullName 'tmp')).FullName
    $env:TMP = $env:TEMP
    $release = [IO.Directory]::CreateDirectory((Join-Path $stage.FullName 'release')).FullName
    $published = Join-Path $stage.FullName 'publish'
    $build = Join-Path $stage.FullName 'build'
    $informationalVersion = "$Version+$sourceCommit"
    Push-Location -LiteralPath $sourceRoot
    try {
        $sdk = dotnet --version
        if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') { throw 'The source checkout must resolve a .NET 10 SDK.' }
        & dotnet publish $project -c Release -r win-x64 --self-contained true --artifacts-path $build --output $published `
            "-p:Version=$Version" "-p:AssemblyVersion=$WindowsVersion" "-p:FileVersion=$WindowsVersion" `
            "-p:InformationalVersion=$informationalVersion" -p:IncludeSourceRevisionInInformationalVersion=false `
            '-p:Product=Banjian' '-p:Company=Novark Power' -p:PublishSingleFile=false -p:PublishTrimmed=false `
            -p:DebugSymbols=false -p:DebugType=None -p:ContinuousIntegrationBuild=true | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
    }
    finally {
        Pop-Location
    }
    $endCommit = git -C $sourceRoot rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $endCommit -cne $sourceCommit) {
        throw 'The source commit changed while publishing.'
    }
    $endStatus = @(Get-SourceStatus $sourceRoot)
    if (($endStatus -join "`n") -cne ($sourceStatus -join "`n")) {
        throw 'The source checkout changed while publishing.'
    }

    foreach ($required in @('Banjian.App.exe', 'Banjian.App.dll', 'Banjian.App.deps.json', 'Banjian.App.runtimeconfig.json',
            'Assets/Fonts/MiSans/LICENSE.pdf', 'Assets/Fonts/MiSans/SOURCE.md',
            'Banjian.Core.dll', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) {
        $path = Join-Path $published $required
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "The self-contained package is missing $required." }
    }
    $appExe = Join-Path $published 'Banjian.App.exe'
    $appDll = Join-Path $published 'Banjian.App.dll'
    Copy-Item -LiteralPath $license -Destination (Join-Path $published 'LICENSE')
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($appExe)
    if ($info.FileVersion -cne $WindowsVersion -or $info.ProductVersion -cne $informationalVersion -or
        $info.ProductName -cne 'Banjian' -or [Reflection.AssemblyName]::GetAssemblyName($appDll).Version.ToString() -cne $WindowsVersion) {
        throw 'The published executable or adjacent assembly does not carry the intended product, version, and source stamp.'
    }

    $defines = @("/DAppDisplayVersion=$Version", "/DAppFileVersion=$WindowsVersion",
        "/DPackageRoot=$published", "/DOutputRoot=$release")
    $icon = Join-Path $sourceRoot 'src/Banjian.App/Assets/banjian.ico'
    if (Test-Path -LiteralPath $icon -PathType Leaf) { $defines += "/DAppIcon=$icon" }
    if ($signed) {
        & $signer.FullName sign /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampUri /td SHA256 $appExe | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Application signing failed.' }
        Assert-Signature $appExe $SigningThumbprint
        $uninstallerCache = [IO.Directory]::CreateDirectory((Join-Path $stage.FullName 'signed-uninstaller')).FullName
        $defines += @('/DSignedSetup', "/DSignedUninstallerCache=$uninstallerCache")
        $signCommand = '$q' + $signer.FullName.Replace('$', '$$') + '$q sign /sha1 ' + $SigningThumbprint +
            ' /fd SHA256 /tr ' + $TimestampUri + ' /td SHA256 $f'
        $defines += "/SBanjianPublisher=$signCommand"
    }
    if ((Get-Sha256 $definition) -cne $definitionHash -or (Get-Sha256 $PSCommandPath) -cne $recipeHash) {
        throw 'The installer definition or packaging script changed while publishing.'
    }
    & $compiler.FullName '/Qp' '/ni' @defines $definition | Out-Host
    $setup = Join-Path $release "Banjian-$Version-win-x64-setup.exe"
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $setup -PathType Leaf)) {
        throw "Inno Setup failed with exit code $LASTEXITCODE."
    }
    $setupInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($setup)
    $setupVersion = @($setupInfo.FileMajorPart, $setupInfo.FileMinorPart, $setupInfo.FileBuildPart, $setupInfo.FilePrivatePart) -join '.'
    if ($setupVersion -cne $WindowsVersion -or $setupInfo.ProductVersion.TrimEnd() -cne $Version -or
        $setupInfo.ProductName.TrimEnd() -cne 'Banjian' -or $setupInfo.CompanyName.TrimEnd() -cne 'Novark Power') {
        throw "The setup PE identity or version ($setupVersion) does not match Banjian $Version ($WindowsVersion)."
    }
    if ($signed) { Assert-Signature $setup $SigningThumbprint }

    $artifacts = @(Get-PackageArtifact $setup)
    if ($IncludePortable) {
        $zip = Join-Path $release "Banjian-$Version-win-x64.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($published, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
        $artifacts += Get-PackageArtifact $zip
    }
    $metadata = [ordered]@{
        schemaVersion = 1
        product = 'Banjian'
        platform = 'win-x64'
        version = $Version
        windowsVersion = $WindowsVersion
        sourceCommit = $sourceCommit
        sourceDirty = $sourceStatus.Count -gt 0
        dotnetSdk = $sdk
        signing = if ($signed) { 'authenticode' } else { 'unsigned-candidate' }
        installerScriptSha256 = $definitionHash
        packagingRecipeSha256 = $recipeHash
        appExeSha256 = Get-Sha256 $appExe
        appDllSha256 = Get-Sha256 $appDll
        licenseSha256 = Get-Sha256 (Join-Path $published 'LICENSE')
        artifacts = $artifacts
    }
    $json = $metadata | ConvertTo-Json -Depth 5
    $manifestPath = Join-Path $release 'banjian-release.json'
    [IO.File]::WriteAllText($manifestPath, "$json`n", [Text.UTF8Encoding]::new($false))
    $checksums = @($artifacts + @(Get-PackageArtifact $manifestPath) | ForEach-Object { "$($_.sha256)  $($_.fileName)" })
    [IO.File]::WriteAllText((Join-Path $release 'SHA256SUMS.txt'), (($checksums -join "`n") + "`n"), [Text.Encoding]::ASCII)

    [IO.Directory]::Move($release, $destination)
    Write-Output $json
}
finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    $actual = Get-Item -LiteralPath $stage.FullName -ErrorAction SilentlyContinue
    if ($actual -is [IO.DirectoryInfo] -and $actual.Parent.FullName -eq $parent.FullName -and
        $actual.FullName -eq $stage.FullName -and $actual.Name -cmatch '^\.banjian-setup-[0-9a-f]{32}$' -and
        !($actual.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $actual.FullName -Recurse -Force
    }
}
