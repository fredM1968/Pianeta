; Installateur de Pianeta (plugin NINA) – Inno Setup 6
; Compiler ce script avec Inno Setup Compiler après avoir compilé le projet en Release
; (ou lancer Publier.ps1, qui le fait et écrit aussi le manifeste du dépôt des plugins NINA).
; Résultat : Installer\Sortie\Pianeta-<version>-setup.exe

#define AppName "Pianeta"
#define DllPath "..\bin\Release\net8.0-windows\Pianeta.dll"
#define AppVersion GetVersionNumbersString(DllPath)
; Manuel exporté depuis le document « Pianeta – Manuel utilisateur » (facultatif : ignoré s'il manque)
#define ManualPdf "Sortie\Pianeta – Manuel utilisateur.pdf"

[Setup]
; Identifiant de l'installateur : ne plus le changer après la première diffusion
AppId={{0EB8FAA7-98A6-41E1-A4E6-9D4AEAB44AA1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Fred
AppPublisherURL=https://github.com/fredM1968/Pianeta
AppSupportURL=https://github.com/fredM1968/Pianeta/issues
; Dossier des plugins de NINA 3.x, propre à l'utilisateur : pas besoin des droits administrateur
DefaultDirName={localappdata}\NINA\Plugins\3.0.0\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=Sortie
OutputBaseFilename={#AppName}-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName} (plugin NINA)
UninstallDisplayIcon={app}\{#AppName}.dll
LicenseFile=..\LICENSE.txt
InfoBeforeFile=AvantInstallation.txt

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#DllPath}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LISEZMOI.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ManualPdf}"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[InstallDelete]
; Symboles laissés par une compilation dans Visual Studio : ils ne correspondraient plus à la DLL installée
Type: files; Name: "{app}\Pianeta.pdb"

; Le journal de collimation (%LOCALAPPDATA%\NINA\Pianeta) et les réglages (profil NINA) ne sont jamais touchés :
; ils restent après une mise à jour ou une désinstallation.

[Code]
// NINA garde la DLL ouverte : on demande de le fermer avant d'installer ou de désinstaller.
function NinaRunning(): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  // tasklist renvoie 0 dans tous les cas : on passe par find pour tester la présence du processus
  if Exec(ExpandConstant('{cmd}'), '/C tasklist /FI "IMAGENAME eq NINA.exe" | find /I "NINA.exe" >nul',
          '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := (ResultCode = 0);
end;

function WaitForNinaClosed(): Boolean;
begin
  Result := True;
  while NinaRunning() do
  begin
    if MsgBox('NINA est ouvert. Ferme NINA puis clique sur OK pour continuer (Annuler pour abandonner).',
              mbInformation, MB_OKCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function InitializeSetup(): Boolean;
begin
  Result := WaitForNinaClosed();
end;

function InitializeUninstall(): Boolean;
begin
  Result := WaitForNinaClosed();
end;
