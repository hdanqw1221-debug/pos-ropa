#ifndef AppVersion
  #define AppVersion "0.5.0"
#endif
#ifndef AppId
  #define AppId "PosRopa.Desktop"
#endif
#ifndef AppSource
  #define AppSource "..\artifacts\release\app-" + AppVersion
#endif
#ifndef OutputRoot
  #define OutputRoot "..\artifacts\release"
#endif
#ifndef OutputName
  #define OutputName "PosRopa-" + AppVersion + "-win-x64-Setup"
#endif

[Setup]
AppId={#AppId}
AppName=POS Ropa
AppVersion={#AppVersion}
AppPublisher=POS Ropa
AppComments=Punto de venta local para tienda de ropa
DefaultDirName={localappdata}\Programs\PosRopa
DefaultGroupName=POS Ropa
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableProgramGroupPage=yes
WizardStyle=modern
OutputDir={#OutputRoot}
OutputBaseFilename={#OutputName}
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\PosRopa.exe
UninstallDisplayName=POS Ropa {#AppVersion}
SetupLogging=yes
VersionInfoVersion={#AppVersion}
VersionInfoCompany=POS Ropa
VersionInfoDescription=Instalador de POS Ropa para Windows x64

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear acceso directo en el escritorio"; GroupDescription: "Accesos directos:"; Flags: unchecked

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\samples\*"; DestDir: "{app}\samples"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\POS Ropa"; Filename: "{app}\PosRopa.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\POS Ropa"; Filename: "{app}\PosRopa.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\PosRopa.exe"; Description: "Abrir POS Ropa"; Flags: nowait postinstall skipifsilent unchecked

; La base, imágenes, logs y respaldos están fuera de {app}. No se agregan entradas
; UninstallDelete: la desinstalación conserva los datos de la tienda.
