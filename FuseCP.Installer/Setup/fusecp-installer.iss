#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef MyAppNumericVersion
  #define MyAppNumericVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\Sources\FuseCP.UniversalInstaller\bin\Debug\net10.0-windows"
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

[Setup]
AppId={{6F9619FF-8B86-4D37-BC92-88665CC1F40F}
AppName=FuseCP Installer
AppVersion={#MyAppVersion}
AppVerName=FuseCP Installer {#MyAppVersion}
VersionInfoVersion={#MyAppNumericVersion}
VersionInfoTextVersion={#MyAppVersion}
VersionInfoCompany=FuseCP
VersionInfoCopyright=Copyright (C) 2026 FuseCP
VersionInfoDescription=FuseCP universal installer bootstrap
VersionInfoProductName=FuseCP Installer
DefaultDirName={autopf}\FuseCP\Installer
DisableProgramGroupPage=yes
DefaultGroupName=FuseCP Installer
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName=FuseCP Installer
UninstallDisplayIcon={app}\FuseCP.Installer.exe
SetupIconFile=..\Sources\FuseCP.UniversalInstaller.UI.WinForms\Resources\FuseCP.ico
OutputDir={#OutputDir}
OutputBaseFilename=FuseCP-Installer-Setup-Windows-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=no

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\FuseCP Installer"; Filename: "{app}\FuseCP.Installer.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\FuseCP.Installer.exe"; WorkingDir: "{app}"; Description: "Start FuseCP Installer"; Flags: postinstall nowait skipifsilent shellexec

[Code]
function SharedRuntimeVersionPresent(folderName: string): Boolean;
var
  MarkerPath: string;
  ResultCode: Integer;
begin
  MarkerPath := ExpandConstant('{tmp}\fusecp-runtime-check-') + IntToStr(Random(900000) + 100000) + '.txt';
  DeleteFile(MarkerPath);
  Exec(ExpandConstant('{cmd}'),
    '/c if exist "' + ExpandConstant('{commonpf64}\dotnet\shared\') + folderName + '\10.*" echo 1 > "' + MarkerPath + '"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := FileExists(MarkerPath);
  DeleteFile(MarkerPath);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  missingDesktop: string;
  missingAspNet: string;
begin
  Result := '';
  NeedsRestart := False;
  if not SharedRuntimeVersionPresent('Microsoft.WindowsDesktop.App') then
    missingDesktop := 'The .NET 10 Windows Desktop Runtime (x64) was not found under Program Files\dotnet.';
  if not SharedRuntimeVersionPresent('Microsoft.AspNetCore.App') then
    missingAspNet := 'The ASP.NET Core 10 Runtime (x64) was not found under Program Files\dotnet.';
  if missingDesktop <> '' then
  begin
    if not MsgBox(missingDesktop + #13#10 + #13#10 +
      'Install it from the FuseCP documentation prerequisites, then rerun the FuseCP Installer setup.',
      mbError, MB_OKCANCEL) = IDCANCEL then
      Result := 'Installation cancelled: missing .NET 10 Windows Desktop Runtime.';
  end;
  if (Result = '') and (missingAspNet <> '') then
  begin
    if MsgBox(missingAspNet + #13#10 + #13#10 +
      'FuseCP services require the ASP.NET Core 10 Runtime. Installation can continue, but the runtime must be installed before deploying server components.',
      mbConfirmation, MB_YESNO) = IDNO then
      Result := 'Installation cancelled: missing ASP.NET Core 10 Runtime.';
  end;
end;