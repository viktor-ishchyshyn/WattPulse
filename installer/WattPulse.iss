#ifndef AppVersion
  #define AppVersion "1.2.1"
#endif

#ifndef PublishDir
  #define PublishDir "..\dist\staging\installed"
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{9F7C2B41-3E6D-4B89-A9D5-6F3B12E8C4A1}
AppName=WattPulse
AppVersion={#AppVersion}
AppVerName=WattPulse {#AppVersion}
AppPublisher=Viktor Ishchyshyn
AppSupportURL=https://github.com/viktor-ishchyshyn/WattPulse
DefaultDirName={autopf}\WattPulse
DefaultGroupName=WattPulse
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\WattPulse\Assets\wattpulse.ico
UninstallDisplayIcon={app}\WattPulse.exe
UninstallDisplayName=WattPulse {#AppVersion}
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=WattPulse-v{#AppVersion}-win-x64-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\WattPulse_SingleInstance_Mutex
CloseApplications=force
RestartApplications=no
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=WattPulse
VersionInfoDescription=WattPulse Windows 11 Power & USB-C PD Monitor Installer

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[CustomMessages]
english.TaskDesktop=Create a &desktop shortcut
ukrainian.TaskDesktop=Створити ярлик на &робочому столі
english.TaskAutostart=Start WattPulse automatically with Windows (Task Scheduler, no UAC prompt)
ukrainian.TaskAutostart=Автозапуск WattPulse разом із Windows (Планувальник завдань, без UAC)
english.LaunchAfterInstall=Launch WattPulse now
ukrainian.LaunchAfterInstall=Запустити WattPulse зараз

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\WattPulse"; Filename: "{app}\WattPulse.exe"
Name: "{group}\{cm:UninstallProgram,WattPulse}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\WattPulse"; Filename: "{app}\WattPulse.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WattPulse.exe"; Parameters: "--enable-autostart"; Flags: runhidden waituntilterminated; Tasks: autostart
Filename: "{app}\WattPulse.exe"; Description: "{cm:LaunchAfterInstall}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
Filename: "{app}\WattPulse.exe"; Parameters: "--disable-autostart"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveWattPulseAutostart"

[Code]
procedure StopRunningWattPulse;
var
  TargetExe: String;
  EscapedExe: String;
  Command: String;
  ResultCode: Integer;
begin
  // Stop only an instance running from this installation directory so unrelated portable copies are left alone.
  TargetExe := ExpandConstant('{app}\WattPulse.exe');
  EscapedExe := TargetExe;
  StringChangeEx(EscapedExe, '''', '''''', True);
  Command := '-NoProfile -NonInteractive -WindowStyle Hidden -Command "' +
    '$target = ''' + EscapedExe + '''; ' +
    'Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Name -eq ''WattPulse.exe'' -and $_.ExecutablePath -and $_.ExecutablePath.Equals($target, [System.StringComparison]::OrdinalIgnoreCase) } | ' +
    'ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Command, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningWattPulse;
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningWattPulse;
  Result := True;
end;
