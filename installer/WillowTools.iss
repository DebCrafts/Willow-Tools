; Willow Tools installer script for Inno Setup 6.
; Build the application first with tools\publish.ps1, then compile this file.

#ifndef MyAppVersion
#define MyAppVersion "1.0.0-preview"
#endif

#ifndef MySourceDir
#define MySourceDir "..\artifacts\WillowTools-1.0.0-preview"
#endif

#define MyAppName "Willow Tools"
#define MyAppPublisher "DebCrafts"
#define MyAppExeName "WillowTools.UI.WinUI.exe"
#define MyAppUrl "https://github.com/DebCrafts/Willow-Tools"

[Setup]
AppId={{6F4C67E1-4A31-4E54-BE2F-2F3EF8D5A573}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
AppUpdatesURL={#MyAppUrl}
DefaultDirName={autopf}\Willow Tools
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=WillowTools-{#MyAppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#MyAppExeName}
MinVersion=10.0.19041

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "startup"; Description: "Start Willow when I sign in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WillowTools"; ValueData: """{app}\WillowTools.Core.exe"" --background"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Willow Tools"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im WillowTools.Core.exe"; Flags: runhidden; RunOnceId: "StopCore"
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im WillowTools.UI.WinUI.exe"; Flags: runhidden; RunOnceId: "StopDashboard"
