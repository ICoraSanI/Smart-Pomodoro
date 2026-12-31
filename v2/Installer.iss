#ifndef Payload
#define Payload "..\target\publish"
#endif
#ifndef TestBuild
#define Product "Smart Pomodoro"
#define Id "SmartPomodoro2"
#define OutputName "SmartPomodoro-2.1.0-Setup"
#else
#define Product "Smart Pomodoro Test"
#define Id "SmartPomodoro2Test"
#define OutputName "SmartPomodoro-Test-Setup"
#endif
[Setup]
AppId={#Id}
AppName={#Product}
AppVersion=2.1.0
DefaultDirName={localappdata}\Programs\{#Product}
DefaultGroupName=Smart Pomodoro
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename={#OutputName}
SetupIconFile=..\app_icon.ico
UninstallDisplayIcon={app}\SmartPomodoro.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
AppMutex=Local\{#Id}
DisableProgramGroupPage=yes

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Icons]
Name: "{userprograms}\{#Product}"; Filename: "{app}\SmartPomodoro.exe"
Name: "{userdesktop}\{#Product}"; Filename: "{app}\SmartPomodoro.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#Id}"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\SmartPomodoro.exe"; Description: "Launch Smart Pomodoro"; Flags: postinstall nowait skipifsilent
