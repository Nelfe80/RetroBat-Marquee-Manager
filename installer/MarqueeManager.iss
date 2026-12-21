; ─────────────────────────────────────────────────────────────────────────────
; RetroBat Marquee Manager - installeur de BORNE (Inno Setup)
; Installe le plugin dans <RetroBat>\plugins\MarqueeManager, branche son hook
; EmulationStation, et détecte APIExpose dans le dossier frère sans le modifier.
; Build préalable : release des exes (MarqueeManager.exe + MarqueeManagerSetup.exe
; à la racine du plugin) ; APIExpose buildé (plugins\APIExpose\RetroBat.Api.exe).
; Compilation : ISCC.exe installer\MarqueeManager.iss
; ─────────────────────────────────────────────────────────────────────────────

#define AppName "RetroBat Marquee Manager"
#define AppVersion "2.10.3"
#define AppExe "MarqueeManager.exe"

[Setup]
AppId={{7C2F0A10-1D3B-4E55-9AA1-MARQUEEMGR001}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}.0
UsePreviousAppDir=yes
UsePreviousTasks=yes
AppPublisher=NelfeTech
AppPublisherURL=https://www.nelfetech.com
DefaultDirName={code:GetPluginInstallDir|MarqueeManager}
DirExistsWarning=no
AppendDefaultDirName=no
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=MarqueeManager-Setup
Compression=lzma2
SolidCompression=yes
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no
WizardStyle=modern

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
french.SelectDirDesc=Choisissez le dossier plugins\MarqueeManager de VOTRE RetroBat (ex. D:\RetroBat\plugins\MarqueeManager).

[Tasks]
Name: "eshook"; Description: "Installer les scripts EmulationStation (démarrage et économiseur d’écran)"; Flags: checkedonce

[Files]
; Liste positive : aucun état local, override, secret, média personnel ou outil de développement.
Source: "..\MarqueeManager.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\MarqueeManagerSetup.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\config.template.ini"; DestDir: "{app}"; Flags: ignoreversion
; Le hook exige config.ini AVANT le premier lancement : initialiser uniquement les nouvelles installations.
Source: "default-config.ini"; DestDir: "{app}"; DestName: "config.ini"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\install-es-start-hook.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\uninstall-es-start-hook.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\.installer\scripts\start\MarqueeManager-start.bat"; DestDir: "{app}\.installer\scripts\start"; Flags: ignoreversion
; Le fichier installé et enregistré par Inno est également désinstallé par Inno.
Source: "..\.installer\scripts\start\MarqueeManager-start.bat"; DestDir: "{code:GetHookDir}"; Tasks: eshook; Check: AppParentIsRetroBat; Flags: ignoreversion
Source: "..\.installer\scripts\screensaver-start\MarqueeManager-attract-start.bat"; DestDir: "{app}\.installer\scripts\screensaver-start"; Flags: ignoreversion
Source: "..\.installer\scripts\screensaver-start\MarqueeManager-attract-start.bat"; DestDir: "{code:GetScriptsDir}\screensaver-start"; Tasks: eshook; Check: AppParentIsRetroBat; Flags: ignoreversion
Source: "..\.installer\scripts\screensaver-stop\MarqueeManager-attract-stop.bat"; DestDir: "{app}\.installer\scripts\screensaver-stop"; Flags: ignoreversion
Source: "..\.installer\scripts\screensaver-stop\MarqueeManager-attract-stop.bat"; DestDir: "{code:GetScriptsDir}\screensaver-stop"; Tasks: eshook; Check: AppParentIsRetroBat; Flags: ignoreversion
Source: "..\Resources\*"; DestDir: "{app}\Resources"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "\sprites\master\*,\lighting\*,*.bak,*.log,*.ps1,*.py"
Source: "..\Resources\lighting\*"; DestDir: "{app}\Resources\lighting"; Flags: onlyifdoesntexist uninsneveruninstall recursesubdirs; Excludes: "*.bak,*.log"
; Les pilotes natifs sont restaurés depuis le bundle existant : ne jamais remplacer les pilotes
; ou les paramètres matériels déjà présents sur une borne.
Source: "..\tools\*"; DestDir: "{app}\tools"; Flags: onlyifdoesntexist uninsneveruninstall recursesubdirs; Excludes: "\dmd\DmdDevice.ini,\rbmarquee-gen\*,*.log,*.bak,*.pdb,*.lib,*.ps1,*.py,*.cs,*.csproj,.env,.env.*"
Source: "..\tools\dmd\ini-template\DmdDevice.ini"; DestDir: "{app}\tools\dmd"; DestName: "DmdDevice.ini"; Flags: onlyifdoesntexist uninsneveruninstall

; Dépendance APIExpose (dossier frère) - DÉTECTION (fournit ApiExposeInstalled) ;
; on avertit dans [Code] si absent (installée par APIExpose-Cabinet-Setup, pas ici)
#include "..\..\APIExpose\installer\apiexpose-bootstrap.iss"
#include "..\..\APIExpose\installer\retrobat-detect.iss"

[Dirs]
Name: "{app}\state"; Flags: uninsneveruninstall
Name: "{app}\media"; Flags: uninsneveruninstall
Name: "{app}\overrides"; Flags: uninsneveruninstall

Name: "{app}\media\dmd\user"; Flags: uninsneveruninstall
Name: "{app}\media\dmd\attract"; Flags: uninsneveruninstall

[Run]
Filename: "{app}\MarqueeManagerSetup.exe"; WorkingDir: "{app}"; Description: "Ouvrir Marquee Manager Setup maintenant"; Flags: postinstall nowait skipifsilent unchecked

[UninstallRun]
Filename: "taskkill"; Parameters: "/f /im {#AppExe}"; Flags: runhidden; RunOnceId: "StopMarquee"
Filename: "taskkill"; Parameters: "/f /im MarqueeManagerSetup.exe"; Flags: runhidden; RunOnceId: "StopMarqueeSetup"

[Code]
function GetScriptsDir(Param: String): String;
var
  RetroBatRoot: String;
begin
  RetroBatRoot := ExtractFilePath(RemoveBackslashUnlessRoot(
    ExtractFilePath(RemoveBackslashUnlessRoot(ExpandConstant('{app}')))));
  Result := AddBackslash(RetroBatRoot) + 'emulationstation\.emulationstation\scripts';
end;

function GetHookDir(Param: String): String;
begin
  Result := GetScriptsDir(Param) + '\start';
end;

// APIExpose (dossier frère) est requis : on ne le bundle pas (dossier complet +
// Data Pack, via APIExpose-Cabinet-Setup) ; on avertit s'il manque, sans bloquer.
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    WarnIfNotRetroBat();
    if not ApiExposeInstalled() then
      SuppressibleMsgBox('APIExpose n''est pas installé à côté (plugins\APIExpose).'#13#10#13#10
        + 'Marquee Manager en a besoin pour fonctionner. Lancez d''abord'#13#10
        + 'APIExpose-Cabinet-Setup.exe - l''installation continue quand même.',
        mbInformation, MB_OK, IDOK);
  end;
end;
