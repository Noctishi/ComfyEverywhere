; ComfyEverywhere Windows Installer Script (Inno Setup 6)
#ifndef AppVersion
  #define AppVersion "1.3.0"
#endif

[Setup]
AppId={{7D9F3C4E-8B5A-4E21-9A1F-6B2C8E4D1F3A}
AppName=ComfyEverywhere
AppVersion={#AppVersion}
AppVerName=ComfyEverywhere {#AppVersion}
AppPublisher=Noctishi / ComfyEverywhere
AppPublisherURL=https://github.com/Noctishi/ComfyEverywhere
AppSupportURL=https://github.com/Noctishi/ComfyEverywhere/issues
AppUpdatesURL=https://github.com/Noctishi/ComfyEverywhere/releases
DefaultDirName={autopf}\ComfyEverywhere
DefaultGroupName=ComfyEverywhere
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\release-installer
OutputBaseFilename=ComfyEverywhere-Setup-v{#AppVersion}-x64
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\ComfyEverywhere.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
CloseApplicationsFilter=ComfyEverywhere.exe
RestartApplications=no
UsePreviousAppDir=yes

[Languages]
Name: "default"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut (创建桌面快捷方式)"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce

[Files]
Source: "..\release-win-x64\ComfyEverywhere.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\ComfyEverywhere"; Filename: "{app}\ComfyEverywhere.exe"
Name: "{group}\Uninstall ComfyEverywhere"; Filename: "{uninstallexe}"
Name: "{autodesktop}\ComfyEverywhere"; Filename: "{app}\ComfyEverywhere.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ComfyEverywhere.exe"; Description: "Launch ComfyEverywhere (立即启动 ComfyEverywhere)"; Flags: nowait postinstall
