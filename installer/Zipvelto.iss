#ifndef InstallArchitecture
  #error Specify InstallArchitecture when building the installer.
#endif
#ifndef PayloadDir
  #error Specify PayloadDir when building the installer.
#endif

[Setup]
AppId={{80E38577-99F0-46A2-91F0-F445BC473BF3}
AppName=Zipvelto
AppVersion={#ReleaseVersion}
AppPublisher=Zipvelto
AppPublisherURL=https://github.com/az7627/Zipvelto
AppSupportURL=https://github.com/az7627/Zipvelto/issues
AppUpdatesURL=https://github.com/az7627/Zipvelto/releases
VersionInfoVersion={#FileVersion}
VersionInfoTextVersion={#ReleaseVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Zipvelto
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\Zipvelto.exe
SetupIconFile=..\src\Zipvelto\Assets\Zipvelto.ico
OutputBaseFilename=Zipvelto-win-{#InstallArchitecture}-setup
MinVersion=10.0.22000
SetupArchitecture=x64
#if InstallArchitecture == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#endif
WizardStyle=modern dynamic
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter=Zipvelto.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
english.ExplorerRegistrationFailed=Zipvelto could not register its File Explorer menu (code %1).
chinesesimplified.ExplorerRegistrationFailed=Zipvelto 无法注册资源管理器右键菜单（错误代码 %1）。

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Zipvelto"; Filename: "{app}\Zipvelto.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\Zipvelto.exe"; Description: "{cm:LaunchProgram,Zipvelto}"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{app}\Zipvelto.exe"; Parameters: "--unregister-explorer"; RunOnceId: "ZipveltoExplorer"; Flags: runhidden skipifdoesntexist

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then begin
    Log('Registering the current user''s Zipvelto Explorer commands.');
    if not Exec(ExpandConstant('{app}\Zipvelto.exe'), '--register-explorer', ExpandConstant('{app}'),
      SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      RaiseException(FmtMessage(CustomMessage('ExplorerRegistrationFailed'), [IntToStr(ResultCode)]));
    Log('Zipvelto Explorer commands were registered.');
  end;
end;
