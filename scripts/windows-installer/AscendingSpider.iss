#define MyAppName "Ascending Spider"

#ifndef MyAppVersion
  #define MyAppVersion "0.3.3"
#endif

#ifndef PublishDir
  #define PublishDir AddBackslash(SourcePath) + "..\..\artifacts\release\0.3.3\.publish-win-x64"
#endif

[Setup]
AppId={{31A5706E-9B9B-4A99-80CA-35B3EAC12344}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=game by fork
AppPublisherURL=https://github.com/gamebyfork/AscendingSpider
AppSupportURL=https://github.com/gamebyfork/AscendingSpider
AppUpdatesURL=https://github.com/gamebyfork/AscendingSpider
DefaultDirName={localappdata}\Programs\Ascending Spider
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0
OutputDir=.
OutputBaseFilename=AscendingSpider-{#MyAppVersion}-win-x64-setup
SetupIconFile=..\..\src\AscendingSpider\Icon.ico
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\AscendingSpider.exe
VersionInfoDescription=Ascending Spider Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.CreateDesktopShortcut=Create a desktop shortcut
english.AdditionalShortcuts=Additional shortcuts:
english.LaunchGame=Launch Ascending Spider
russian.CreateDesktopShortcut=Создать ярлык на рабочем столе
russian.AdditionalShortcuts=Дополнительные ярлыки:
russian.LaunchGame=Запустить Ascending Spider

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopShortcut}"; GroupDescription: "{cm:AdditionalShortcuts}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\AscendingSpider.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\AscendingSpider.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\AscendingSpider.exe"; Description: "{cm:LaunchGame}"; Flags: nowait postinstall skipifsilent
