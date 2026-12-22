; Instalador do Brisa, feito com o Inno Setup 6.7 (https://jrsoftware.org/isinfo.php).
; O publicar.yml o gera com: ISCC /DVersao=0.1.5 /DPasta=<pasta do dotnet publish> instalador.iss

#ifndef Versao
  #define Versao "0.1.0"
#endif
#ifndef Pasta
  #define Pasta "bin\Release\net10.0-windows\win-x64\publish"
#endif

[Setup]
; Não mude: é por este código que o Windows sabe que uma versão nova substitui a antiga.
AppId={{6B0E2F0C-3C0B-4C57-9A55-6D2B7E1F8A34}
AppName=Brisa
AppVersion={#Versao}
AppVerName=Brisa {#Versao}
AppPublisher=JoaoPe22
AppPublisherURL=https://github.com/JoaoPe22/Brisa
AppCopyright=Copyright 2026 JoaoPe22
VersionInfoVersion={#Versao}
DefaultDirName={autopf}\Brisa
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
AppMutex=Brisa-Aberto
SetupMutex=Brisa-Instalador
WizardStyle=modern dynamic
SetupIconFile=brisa.ico
UninstallDisplayIcon={app}\Brisa.exe
UninstallDisplayName=Brisa
Compression=lzma2/max
SolidCompression=yes
OutputDir=.
OutputBaseFilename=BrisaInstalador
; O registro de navegador é de cada pessoa, e quem instala costuma ser quem usa.
UsedUserAreasWarning=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#Pasta}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Brisa"; Filename: "{app}\Brisa.exe"
Name: "{autodesktop}\Brisa"; Filename: "{app}\Brisa.exe"; Tasks: desktopicon

[Registry]
; O Brisa cria estas chaves quando a pessoa o torna navegador padrão. Aqui, só saem junto com ele.
Root: HKCU; Subkey: "Software\Classes\BrisaURL"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\BrisaHTML"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\Brisa"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: none; ValueName: "Brisa"; Flags: dontcreatekey uninsdeletevalue

[Run]
; O Brisa abre como a pessoa, e nunca como administrador.
Filename: "{app}\Brisa.exe"; Description: "{cm:LaunchProgram,Brisa}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\Brisa.exe"; Flags: nowait skipifnotsilent runasoriginaluser

[Code]
{ Na atualização, o Brisa só fecha quando este aviso aparece, ou seja, depois da permissão de administrador.
  Se ela for negada, ele continua aberto. O outro lado está no Updater.cs. }
function InitializeSetup(): Boolean;
var
  Tentativas: Integer;
begin
  Result := True;
  if not WizardSilent then Exit;
  CreateMutex('Brisa-Instalando');
  Tentativas := 0;
  while CheckForMutexes('Brisa-Aberto') and (Tentativas < 150) do
  begin
    Sleep(200);
    Tentativas := Tentativas + 1;
  end;
end;
