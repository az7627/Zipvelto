param(
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture = 'x64',
    [string] $Version = '',
    [string] $Dotnet = 'dotnet',
    [string] $InnoCompiler = '',
    [switch] $SmokeTest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$rid = "win-$Architecture"
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts $rid
$project = Join-Path $root 'src/Zipvelto/Zipvelto.csproj'
if (Test-Path -LiteralPath $publish) {
    $resolvedArtifacts = (Resolve-Path -LiteralPath $artifacts).ProviderPath
    $resolvedPublish = (Resolve-Path -LiteralPath $publish).ProviderPath
    if ($resolvedPublish -ne (Join-Path $resolvedArtifacts $rid) -or
        (Get-Item -LiteralPath $publish).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-Item -LiteralPath $artifacts).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "Publish directory could not be verified: $publish"
    }
    Remove-Item -LiteralPath $resolvedPublish -Recurse -Force
}

$buildArguments = @(
    'publish', $project, '-c', 'Release', '-r', $rid,
    '--self-contained', 'true', '-o', $publish,
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=None',
    '-p:ContinuousIntegrationBuild=true'
)
if ($Version) { $buildArguments += "-p:Version=$Version" }
& $Dotnet @buildArguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

$engine = Join-Path $publish 'engine'
& (Join-Path $PSScriptRoot 'Get-7ZipEngine.ps1') -Architecture $Architecture -Destination $engine

if ($SmokeTest) {
    & $Dotnet run -c Release --project (Join-Path $root 'tests/Zipvelto.Smoke/Zipvelto.Smoke.csproj') -- (Join-Path $engine '7z.exe')
    if ($LASTEXITCODE -ne 0) { throw "Archive smoke test failed ($LASTEXITCODE)." }
}

Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $publish
if (-not $Version) {
    $Version = & $Dotnet msbuild $project -nologo -getProperty:Version
    if ($LASTEXITCODE -ne 0) { throw 'Unable to determine the Zipvelto version.' }
}
if ($Version -cnotmatch '^([0-9]+\.[0-9]+\.[0-9]+)(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$') {
    throw "Invalid Zipvelto version: $Version"
}
$fileVersion = "$($Matches[1]).0"
if (-not $InnoCompiler) {
    $InnoCompiler = & (Join-Path $PSScriptRoot 'Get-InnoSetup.ps1') -CacheDirectory (Join-Path $artifacts 'tools')
}
$script = Join-Path $root 'installer/Zipvelto.iss'
& $InnoCompiler "/DInstallArchitecture=$Architecture" "/DPayloadDir=$publish" "/DReleaseVersion=$Version" "/DFileVersion=$fileVersion" "/O$artifacts" $script
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed ($LASTEXITCODE)." }

$installer = Join-Path $artifacts "Zipvelto-$rid-setup.exe"
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Encoding utf8NoBOM -LiteralPath "$installer.sha256" -Value "$hash  $(Split-Path $installer -Leaf)"
Write-Host "Installer: $installer"
