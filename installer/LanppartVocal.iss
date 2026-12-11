; Installateur Lanppart Vocal (Inno Setup 6). Compilé par build.ps1, qui passe /DAppVersion=x.y.z.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName "Lanppart Vocal"
#define AppExe "LanppartVocal.exe"
#define Repo "https://github.com/xams0/lanppart-vocal"

[Setup]
AppId={{8E4C2B71-5A3D-4F6E-9C1B-7D2A0F3E6B58}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Lanppart
AppPublisherURL={#Repo}
AppSupportURL={#Repo}/issues
AppUpdatesURL={#Repo}/releases
VersionInfoVersion={#AppVersion}
; Appli 64 bits : va dans « Program Files » (Program Files (x86) est réservé aux applis 32 bits).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={autopf}\Lanppart\{#AppName}
DefaultGroupName=Lanppart
DisableProgramGroupPage=yes
; Admin requis : Program Files + règle du pare-feu Windows.
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardSmallImageFile=..\wwwroot\img\lp3.png
OutputDir=..\dist
OutputBaseFilename=LanppartVocal-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"

[Dirs]
; L'appli peut se mettre à jour elle-même sans demander les droits admin (mises à jour automatiques).
Name: "{app}"; Permissions: users-modify

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\wwwroot\*"; DestDir: "{app}\wwwroot"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\publish\LISEZ-MOI.txt"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Fichiers d'interface d'une ancienne version qui n'existeraient plus.
Type: filesandordirs; Name: "{app}\wwwroot"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
; Raccourci du Bureau : jamais recréé s'il existe déjà (il garderait sinon sa place par défaut au lieu de celle choisie par l'utilisateur).
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon; Check: DesktopIconMissing

[Run]
; Autorise l'appli sur les réseaux privés (remplace autoriser-pare-feu.cmd).
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden waituntilterminated; StatusMsg: "Configuration du pare-feu…"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow program=""{app}\{#AppExe}"" enable=yes profile=private,domain"; Flags: runhidden waituntilterminated; StatusMsg: "Configuration du pare-feu…"
; Pas de skipifsilent : après une mise à jour automatique (/SILENT), l'appli se relance.
Filename: "{app}\{#AppExe}"; Description: "Lancer {#AppName}"; Flags: postinstall nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden; RunOnceId: "DelFirewall"

[Code]
function DesktopIconMissing: Boolean;
begin
  Result := not FileExists(ExpandConstant('{autodesktop}\{#AppName}.lnk'));
end;

function WebView2Installed: Boolean;
var
  V: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and not WebView2Installed and not WizardSilent then
    MsgBox('Le composant Microsoft Edge WebView2 (affichage de l''interface) n''a pas été détecté.' + #13#10 +
           'Il est présent d''office sur Windows 11. Sinon, installe « WebView2 Runtime » depuis le site de Microsoft.',
           mbInformation, MB_OK);
end;
