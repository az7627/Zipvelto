param(
    [Parameter(Mandatory)]
    [string] $Installer
)

$ErrorActionPreference = 'Stop'
$installerPath = (Resolve-Path -LiteralPath $Installer).ProviderPath
$classes = 'HKCU:\Software\Classes'
$preferences = 'HKCU:\Software\Zipvelto'
$archiveRoot = "$classes\SystemFileAssociations\.zip\shell\Zipvelto.Archive"
$archiveCommands = "$classes\Zipvelto.Explorer.Archive\shell"
$compressionCommands = "$classes\Zipvelto.Explorer.Compress\shell"
$fileRoot = "$classes\*\shell\Zipvelto.Compress"
$folderRoot = "$classes\Directory\shell\Zipvelto.Compress"
$legacyRoot = "$classes\SystemFileAssociations\.zip\shell\Zipvelto.SmartExtract"
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{80E38577-99F0-46A2-91F0-F445BC473BF3}_is1'

if (Test-Path -LiteralPath $uninstallKey) {
    throw 'Run the installer test in a Windows user profile without an existing Zipvelto installation.'
}

$workspace = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Zipvelto Setup Test $([guid]::NewGuid().ToString('N'))")
$installDirectory = Join-Path $workspace.FullName 'Installed Zipvelto'
$executable = Join-Path $installDirectory 'Zipvelto.exe'
$uninstaller = Join-Path $installDirectory 'unins000.exe'
$installerOptions = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR="' + $installDirectory + '"'
$previousSelection = Get-ItemPropertyValue -LiteralPath $preferences -Name ExplorerCommands -ErrorAction SilentlyContinue

function Assert-Test([bool] $Condition, [string] $Description) {
    if (-not $Condition) { throw $Description }
}

function Install-Zipvelto([string] $Step) {
    $log = Join-Path $workspace.FullName "$Step.log"
    $arguments = $installerOptions + ' /LOG="' + $log + '"'
    $process = Start-Process -FilePath $installerPath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 60 }
        throw "Installation failed ($($process.ExitCode))."
    }
}

function Test-ExplorerAction([string] $VerbKey, [string] $Switch, [string] $Source, [string] $Expected) {
    $command = (Get-Item -LiteralPath "$VerbKey\command").GetValue('')
    Assert-Test ($command -eq ('"' + $executable + '" ' + $Switch + ' "%1"')) "Unexpected Explorer invocation: $command"
    $process = Start-Process -FilePath $executable -ArgumentList ($Switch + ' "' + $Source + '"') -WindowStyle Hidden -PassThru
    try {
        for ($attempt = 0; $attempt -lt 80; $attempt++) {
            if (Test-Path -LiteralPath $Expected -PathType Leaf) { break }
            if ($process.HasExited) { throw "$Switch exited with code $($process.ExitCode)." }
            Start-Sleep -Milliseconds 250
        }
        Assert-Test (Test-Path -LiteralPath $Expected -PathType Leaf) "$Switch did not create $Expected."
    } finally {
        if (-not $process.HasExited) {
            $process.Kill()
            $process.WaitForExit()
        }
        $process.Dispose()
    }
}

try {
    if ($null -ne $previousSelection) {
        Remove-ItemProperty -LiteralPath $preferences -Name ExplorerCommands
    }
    New-Item -Path $legacyRoot -Force | Out-Null
    Install-Zipvelto 'install'
    Assert-Test (Test-Path -LiteralPath $executable -PathType Leaf) 'Setup did not install Zipvelto.'
    Assert-Test (Test-Path -LiteralPath $uninstallKey) 'The per-user uninstaller is not registered.'
    Assert-Test (-not (Test-Path -LiteralPath $legacyRoot)) 'The legacy smart-only menu was not migrated.'
    Assert-Test (Test-Path -LiteralPath $fileRoot) 'The file compression menu is missing.'
    Assert-Test (Test-Path -LiteralPath $folderRoot) 'The folder compression menu is missing.'
    Assert-Test ((Get-ItemPropertyValue -LiteralPath $archiveRoot -Name ExtendedSubCommandsKey) -eq 'Zipvelto.Explorer.Archive') 'The archive menu did not register.'
    Assert-Test (@(Get-ChildItem -LiteralPath $archiveCommands).Count -eq 6) 'Expected six default archive commands.'
    Assert-Test (@(Get-ChildItem -LiteralPath $compressionCommands).Count -eq 3) 'Expected three default compression commands.'

    foreach ($mode in @(
        @{ Verb = '01SmartExtract'; Switch = '--smart-extract'; Entry = '项目/文档.txt'; Result = '项目/文档.txt' },
        @{ Verb = '02ExtractHere'; Switch = '--extract-here'; Entry = '文档.txt'; Result = '文档.txt' },
        @{ Verb = '03ExtractFolder'; Switch = '--extract-folder'; Entry = '文档.txt'; Result = '示例/文档.txt' }
    )) {
        $exampleDirectory = New-Item -ItemType Directory -Path (Join-Path $workspace.FullName $mode.Verb)
        $zip = Join-Path $exampleDirectory.FullName '示例.zip'
        $container = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $stream = $container.CreateEntry($mode.Entry).Open()
            try { $stream.WriteByte(42) } finally { $stream.Dispose() }
        } finally {
            $container.Dispose()
        }
        $expected = Join-Path $exampleDirectory.FullName $mode.Result
        Test-ExplorerAction "$archiveCommands\$($mode.Verb)" $mode.Switch $zip $expected
        Assert-Test (([IO.File]::ReadAllBytes($expected))[0] -eq 42) "$($mode.Switch) corrupted extracted data."
    }

    $source = Join-Path $workspace.FullName '示例内容.txt'
    Set-Content -LiteralPath $source -Value 'Zipvelto installer smoke test'
    Test-ExplorerAction "$compressionCommands\07QuickZip" '--compress-zip' $source ([IO.Path]::ChangeExtension($source, '.zip'))
    Test-ExplorerAction "$compressionCommands\08Quick7z" '--compress-7z' $source ([IO.Path]::ChangeExtension($source, '.7z'))

    New-Item -Path $preferences -Force | Out-Null
    New-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -PropertyType DWord -Value 132 -Force | Out-Null
    Install-Zipvelto 'upgrade'
    $archiveVerbs = @(Get-ChildItem -LiteralPath $archiveCommands)
    $compressionVerbs = @(Get-ChildItem -LiteralPath $compressionCommands)
    Assert-Test ($archiveVerbs.Count -eq 1 -and $archiveVerbs[0].PSChildName -eq '02ExtractHere') 'Upgrade did not preserve the selected archive command.'
    Assert-Test ($compressionVerbs.Count -eq 1 -and $compressionVerbs[0].PSChildName -eq '07QuickZip') 'Upgrade did not preserve the selected compression command.'

    Set-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -Value 0
    $configure = Start-Process -FilePath $executable -ArgumentList '--register-explorer' -WindowStyle Hidden -Wait -PassThru
    Assert-Test ($configure.ExitCode -eq 0) 'Applying the empty menu selection failed.'
    foreach ($key in $archiveRoot, $fileRoot, $folderRoot) {
        Assert-Test (-not (Test-Path -LiteralPath $key)) "An empty group still exists: $key"
    }
    Set-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -Value 132
    $configure = Start-Process -FilePath $executable -ArgumentList '--register-explorer' -WindowStyle Hidden -Wait -PassThru
    Assert-Test ($configure.ExitCode -eq 0) 'Restore menu selection failed.'

    $remove = Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -Wait -PassThru
    Assert-Test ($remove.ExitCode -eq 0) 'Uninstall failed.'
    Assert-Test (-not (Test-Path -LiteralPath $executable)) 'The uninstaller left the application executable behind.'
    foreach ($key in $archiveRoot, $archiveCommands, $compressionCommands, $fileRoot, $folderRoot) {
        Assert-Test (-not (Test-Path -LiteralPath $key)) "The uninstaller left a menu registration: $key"
    }
    Write-Host 'PASS: installer, default Explorer commands, registered actions, upgrade, empty menu and uninstall.'
} finally {
    if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
        Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -Wait
    }
    if ($null -eq $previousSelection) {
        Remove-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -ErrorAction SilentlyContinue
    } else {
        Set-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -Value $previousSelection
    }
}
