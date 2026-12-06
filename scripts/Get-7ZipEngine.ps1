param(
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture = 'x64',
    [Parameter(Mandatory)]
    [string] $Destination
)

$ErrorActionPreference = 'Stop'
$engineVersion = '26.06'
$releaseUrl = "https://github.com/ip7z/7zip/releases/download/$engineVersion"
$installerHashes = @{
    'x64' = '9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec'
    'arm64' = '036a00d478ef81f4b4b85fb37b0f934d558341f3f51aa7d36d2a26454740e625'
}

function Save-VerifiedAsset([string] $Name, [string] $Path, [string] $ExpectedHash) {
    Invoke-WebRequest -Uri "$releaseUrl/$Name" -OutFile $Path -TimeoutSec 60 -MaximumRetryCount 2
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $ExpectedHash) {
        throw "SHA-256 verification failed for $Name"
    }
}

$workspace = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Zipvelto-engine-$([guid]::NewGuid().ToString('N'))")
try {
    $installer = Join-Path $workspace.FullName '7zip-installer.exe'
    Save-VerifiedAsset "7z2606-$Architecture.exe" $installer $installerHashes[$Architecture]
    $unpacker = Join-Path $env:ProgramFiles '7-Zip/7z.exe'
    if (-not (Test-Path -LiteralPath $unpacker)) {
        $unpacker = Join-Path $workspace.FullName '7zr.exe'
        Save-VerifiedAsset '7zr.exe' $unpacker 'e80db2dad715a6c5adabe292d31ed54e11f4e9b99ca349827b50573b17589187'
    }
    $output = New-Item -ItemType Directory -Path $Destination -Force
    & $unpacker e -y -bso0 "-o$($output.FullName)" $installer '7z.exe' '7z.dll' 'License.txt'
    if ($LASTEXITCODE -ne 0) { throw "Unable to unpack 7-Zip ($LASTEXITCODE)." }
    foreach ($file in '7z.exe', '7z.dll', 'License.txt') {
        if (-not (Test-Path -LiteralPath (Join-Path $output.FullName $file) -PathType Leaf)) {
            throw "Upstream installer did not include $file."
        }
    }
} finally {
    $tempPath = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    $workspacePath = (Resolve-Path -LiteralPath $workspace.FullName).ProviderPath
    $separator = [IO.Path]::DirectorySeparatorChar
    if ($workspacePath.StartsWith($tempPath.TrimEnd($separator) + $separator, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $workspacePath -Recurse -Force
    }
}
