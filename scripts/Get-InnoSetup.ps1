param(
    [Parameter(Mandatory)]
    [string] $CacheDirectory
)

$ErrorActionPreference = 'Stop'
$version = '7.1.1'
$compilerDirectory = Join-Path $CacheDirectory "InnoSetup-$version"
$compiler = Join-Path $compilerDirectory 'ISCC.exe'
if (Test-Path -LiteralPath $compiler -PathType Leaf) {
    return $compiler
}

New-Item -ItemType Directory -Path $CacheDirectory -Force | Out-Null
$installer = Join-Path $CacheDirectory "innosetup-$version-x64.exe"
$expected = '8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0'
if (-not (Test-Path -LiteralPath $installer) -or (Get-FileHash -LiteralPath $installer).Hash -ne $expected) {
    $url = "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-$version-x64.exe"
    Invoke-WebRequest -Uri $url -OutFile $installer -TimeoutSec 60 -MaximumRetryCount 2
}
if ((Get-FileHash -LiteralPath $installer).Hash -ne $expected) {
    throw 'Inno Setup compiler installer SHA-256 verification failed.'
}

$options = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /PORTABLE=1 /DIR="' + $compilerDirectory + '"'
$process = Start-Process -FilePath $installer -WindowStyle Hidden -ArgumentList $options -Wait -PassThru
if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw "Inno Setup compiler installation failed ($($process.ExitCode))."
}
return $compiler
