#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\..\dist\DropShift-1.0.0-win-x64-self-contained"
#endif

[Setup]
AppId={{8E5F2A3C-9B41-4D7E-A6C2-1D3E5F7A9B01}
AppName=DropShift
AppVersion={#MyAppVersion}
AppPublisher=DropShift
AppPublisherURL=https://github.com/moaz565/DropShift
AppSupportURL=https://github.com/moaz565/DropShift/issues
DefaultDirName={localappdata}\DropShift
DisableDirPage=auto
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\..\dist
OutputBaseFilename=DropShift-Setup-{#MyAppVersion}
SetupIconFile=..\src\DropShift.Core\Assets\dropshift.ico
UninstallDisplayIcon={app}\DropShift.App.exe
UninstallDisplayName=DropShift
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut for DropShift Drop Window"; Flags: unchecked
Name: "classicmenu"; Description: "Windows 11: show the full classic right-click menu directly (restarts Explorer)"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\DropShift\DropShift Settings"; Filename: "{app}\DropShift.App.exe"
Name: "{userprograms}\DropShift\DropShift Drop Window"; Filename: "{app}\DropShift.App.exe"; Parameters: "--drop"
Name: "{userdesktop}\DropShift Drop Window"; Filename: "{app}\DropShift.App.exe"; Parameters: "--drop"; Tasks: desktopicon

[Run]
Filename: "{app}\DropShift.Cli.exe"; Parameters: "--install-menu --quiet"; Flags: runhidden waituntilterminated
Filename: "{app}\DropShift.Cli.exe"; Parameters: "--classic-menu on --quiet"; Flags: runhidden waituntilterminated; Tasks: classicmenu
Filename: "taskkill.exe"; Parameters: "/f /im explorer.exe"; Flags: runhidden waituntilterminated; Tasks: classicmenu
Filename: "{app}\DropShift.App.exe"; Description: "Open DropShift Settings"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\DropShift.Cli.exe"; Parameters: "--uninstall-menu --quiet"; Flags: runhidden waituntilterminated; RunOnceId: "UninstallDropShiftMenu"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\logs"
Type: filesandordirs; Name: "{userappdata}\DropShift"
