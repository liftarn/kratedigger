; Inno Setup script for Kratedigger Desktop (Windows x64)
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist-desktop"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "KrateDigger-win-x64-setup"
#endif

[Setup]
AppId={{8F6C2B4D-7A1E-4D39-9E55-12C8B6C9A301}
AppName=Kratedigger
AppVersion={#AppVersion}
AppPublisher=Kratedigger
DefaultDirName={autopf}\Kratedigger
DefaultGroupName=Kratedigger
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\..\Assets\kratedigger.ico
UninstallDisplayIcon={app}\KrateDigger.exe
CloseApplications=yes
RestartApplications=no
#ifdef UseSignTool
SignTool=krate
SignedUninstaller=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Kratedigger"; Filename: "{app}\KrateDigger.exe"
Name: "{group}\{cm:UninstallProgram,Kratedigger}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Kratedigger"; Filename: "{app}\KrateDigger.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\KrateDigger.exe"; Description: "{cm:LaunchProgram,Kratedigger}"; Flags: nowait postinstall skipifsilent
