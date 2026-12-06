param(
    [Parameter(Mandatory)]
    [string] $Installer
)

$ErrorActionPreference = 'Stop'
$installerPath = (Resolve-Path -LiteralPath $Installer).ProviderPath
$classes = 'HKCU:\Software\Classes'
$preferences = 'HKCU:\Software\Zipvelto'
$archiveRoot = "$classes\SystemFileAssociations\.zip\shell\Zipvelto.Menu"
$archiveCommands = "$classes\Zipvelto.Explorer.Archive\shell"
$compressionCommands = "$classes\Zipvelto.Explorer.Files\shell"
$fileRoot = "$classes\*\shell\Zipvelto.Menu"
$folderRoot = "$classes\Directory\shell\Zipvelto.Menu"
$openWith = "$classes\Applications\Zipvelto.exe"
$zipChoices = "$classes\.zip\OpenWithProgids"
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
$previousSelection = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Zipvelto', 'ExplorerCommands', $null)

function Assert-Test([bool] $Condition, [string] $Description) {
    if (-not $Condition) { throw $Description }
}

function Invoke-TestProcess([string] $Path, [string] $Arguments, [string] $Description) {
    Write-Host $Description
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        if (-not $process.WaitForExit(60000)) {
            $process.Kill($true)
            throw "$Description timed out."
        }
        if ($process.ExitCode -ne 0) {
            throw "$Description failed ($($process.ExitCode))."
        }
    } finally {
        $process.Dispose()
    }
}

function Install-Zipvelto([string] $Step) {
    $log = Join-Path $workspace.FullName "$Step.log"
    $arguments = $installerOptions + ' /LOG="' + $log + '"'
    try {
        Invoke-TestProcess $installerPath $arguments "Running setup ($Step)"
    } catch {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 60 }
        throw
    }
}

function Test-ExplorerAction([string] $VerbKey, [string] $Switch, [string] $Source, [string] $Expected) {
    $command = (Get-Item -LiteralPath "$VerbKey\command").GetValue('')
    Assert-Test ($command -eq ('"' + $executable + '" ' + $Switch + ' "%1"')) "Unexpected Explorer invocation: $command"
    Write-Host "Running installed command $Switch"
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
            $process.Kill($true)
            if (-not $process.WaitForExit(5000)) { throw "$Switch did not stop." }
        }
        $process.Dispose()
    }
}

function Uninstall-Zipvelto {
    Invoke-TestProcess $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' 'Running the uninstaller'
    for ($attempt = 0; $attempt -lt 40 -and (Test-Path -LiteralPath $uninstallKey); $attempt++) {
        Start-Sleep -Milliseconds 250
    }
    Assert-Test (-not (Test-Path -LiteralPath $uninstallKey)) 'The uninstaller did not complete.'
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
    Assert-Test (@(Get-ChildItem -LiteralPath $archiveCommands).Count -eq 9) 'Expected all nine commands in the archive menu.'
    Assert-Test (@(Get-ChildItem -LiteralPath $compressionCommands).Count -eq 3) 'Expected three default compression commands.'
    Assert-Test ((Get-ItemPropertyValue -LiteralPath $fileRoot -Name AppliesTo) -like 'NOT (*') 'The generic menu must be hidden on archives.'
    $openCommand = (Get-Item -LiteralPath "$openWith\shell\open\command").GetValue('')
    Assert-Test ($openCommand -eq ('"' + $executable + '" --open "%1"')) 'Open with did not register the installed executable.'
    Assert-Test ((Get-Item -LiteralPath $zipChoices).GetValueNames().Contains('Zipvelto.Archive')) 'The ZIP Open with choice is missing.'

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
    Assert-Test ($archiveVerbs.Count -eq 2 -and $archiveVerbs.PSChildName -contains '02ExtractHere' -and
        $archiveVerbs.PSChildName -contains '07QuickZip') 'Upgrade did not preserve the combined menu selection.'
    Assert-Test ($compressionVerbs.Count -eq 1 -and $compressionVerbs[0].PSChildName -eq '07QuickZip') 'Upgrade did not preserve the selected compression command.'

    Set-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -Value 0
    Invoke-TestProcess $executable '--register-explorer' 'Applying an empty menu selection'
    foreach ($key in $archiveRoot, $fileRoot, $folderRoot) {
        Assert-Test (-not (Test-Path -LiteralPath $key)) "An empty group still exists: $key"
    }
    Assert-Test (Test-Path -LiteralPath $openWith) 'Hiding menu commands removed the separate Open with registration.'
    Set-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -Value 132
    Invoke-TestProcess $executable '--register-explorer' 'Restoring the selected commands'

    Uninstall-Zipvelto
    Assert-Test (-not (Test-Path -LiteralPath $executable)) 'The uninstaller left the application executable behind.'
    foreach ($key in $archiveRoot, $archiveCommands, $compressionCommands, $fileRoot, $folderRoot, $openWith) {
        Assert-Test (-not (Test-Path -LiteralPath $key)) "The uninstaller left a menu registration: $key"
    }
    Assert-Test (-not (Get-Item -LiteralPath $zipChoices).GetValueNames().Contains('Zipvelto.Archive')) 'The uninstaller left the ZIP Open with choice.'
    Write-Host 'PASS: installer, default Explorer commands, registered actions, upgrade, empty menu and uninstall.'
} finally {
    try {
        if ((Test-Path -LiteralPath $uninstallKey) -and (Test-Path -LiteralPath $uninstaller -PathType Leaf)) {
            Uninstall-Zipvelto
        }
    } finally {
        if ($null -eq $previousSelection) {
            $settings = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Zipvelto', $true)
            if ($null -ne $settings) {
                try { $settings.DeleteValue('ExplorerCommands', $false) } finally { $settings.Dispose() }
            }
        } else {
            Set-ItemProperty -LiteralPath $preferences -Name ExplorerCommands -Value $previousSelection
        }
    }
}
