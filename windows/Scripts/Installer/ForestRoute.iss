; Compile through ..\make-installer.ps1: the version and payload are validated there.
#ifndef AppVersion
  #error AppVersion must be supplied by make-installer.ps1
#endif
#ifndef PublishDir
  #error PublishDir must be supplied by make-installer.ps1
#endif
#if TargetArchitecture == "arm64"
  #define AllowedArchitecture "arm64"
#elif TargetArchitecture == "x64"
  #define AllowedArchitecture "x64compatible"
#else
  #error Unsupported target architecture
#endif

[Setup]
AppId={{D937597F-586B-49B8-BE53-A0A487615C14}
AppName=ForestRoute
AppVersion={#AppVersion}
AppVerName=ForestRoute {#AppVersion}
AppPublisher=ForestRoute
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\ForestRoute
DisableDirPage=no
DefaultGroupName=ForestRoute
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed={#AllowedArchitecture}
ArchitecturesInstallIn64BitMode={#AllowedArchitecture}
MinVersion=10.0.19044
OutputDir={#PackageDir}
OutputBaseFilename={#OutputName}
SetupIconFile={#AppIcon}
UninstallDisplayIcon={app}\brand\ForestRoute.ico
UninstallDisplayName=ForestRoute {#AppVersion}
Uninstallable=yes
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
InfoBeforeFile={#PublishDir}\Read Me First.txt
CloseApplications=yes
CloseApplicationsFilter=ForestRoute.exe
RestartApplications=no
SetupLogging=yes
; Intentionally no SignTool directive: installer and uninstaller are unsigned.
SignedUninstaller=no

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\ForestRoute\ForestRoute"; Filename: "{app}\ForestRoute.exe"; WorkingDir: "{app}"; IconFilename: "{app}\brand\ForestRoute.ico"
Name: "{autodesktop}\ForestRoute"; Filename: "{app}\ForestRoute.exe"; WorkingDir: "{app}"; IconFilename: "{app}\brand\ForestRoute.ico"
Name: "{autoprograms}\ForestRoute\Uninstall ForestRoute"; Filename: "{uninstallexe}"; IconFilename: "{app}\brand\ForestRoute.ico"

[Run]
Filename: "{app}\ForestRoute.exe"; Description: "Open ForestRoute"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent unchecked
