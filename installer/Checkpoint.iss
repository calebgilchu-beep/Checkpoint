; Instalador de Checkpoint (Inno Setup 6)
; Compilar: ISCC.exe /DSrcExe=<ruta Checkpoint.exe> /O<salida> Checkpoint.iss
#ifndef SrcExe
  #define SrcExe "..\publish\Checkpoint.exe"
#endif
#define AppVer "1.4.0"

[Setup]
AppId={{B7C1E2A4-6F3D-4E8B-9A21-C4E5D7F80A11}
AppName=Checkpoint
AppVersion={#AppVer}
AppPublisher=Checkpoint
DefaultDirName={autopf}\Checkpoint
DefaultGroupName=Checkpoint
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Checkpoint-Setup-{#AppVer}
SetupIconFile=..\src\ListaJuegos.App\app.ico
UninstallDisplayIcon={app}\Checkpoint.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
ChangesAssociations=yes

[CustomMessages]
es.DepsTitle=Comprobando dependencias
es.DepsOk=Microsoft Edge WebView2 Runtime: ya está instalado.
es.DepsWillInstall=Se instalará primero: Microsoft Edge WebView2 Runtime (falta en este equipo; Checkpoint lo necesita para mostrar su interfaz).
es.DepsNote=.NET no hace falta: Checkpoint ya lo lleva incluido.
es.DownloadingWebView2=Descargando Microsoft Edge WebView2 Runtime...
es.InstallingWebView2=Instalando Microsoft Edge WebView2 Runtime...
es.WebView2Failed=No se pudo instalar Microsoft Edge WebView2 Runtime (hace falta conexión a Internet).%n%nPuedes instalarlo después desde https://developer.microsoft.com/microsoft-edge/webview2 y Checkpoint funcionará.%n%n¿Continuar instalando Checkpoint de todos modos?
es.WebView2Required=La instalación se ha cancelado porque falta Microsoft Edge WebView2 Runtime.
es.AssocTask=Abrir los archivos .checkpoint con Checkpoint
es.ListType=Lista de Checkpoint
en.DepsTitle=Checking dependencies
en.DepsOk=Microsoft Edge WebView2 Runtime: already installed.
en.DepsWillInstall=It will be installed first: Microsoft Edge WebView2 Runtime (missing on this PC; Checkpoint needs it to show its interface).
en.DepsNote=.NET is not needed: Checkpoint already includes it.
en.DownloadingWebView2=Downloading Microsoft Edge WebView2 Runtime...
en.InstallingWebView2=Installing Microsoft Edge WebView2 Runtime...
en.WebView2Failed=Microsoft Edge WebView2 Runtime could not be installed (an Internet connection is needed).%n%nYou can install it later from https://developer.microsoft.com/microsoft-edge/webview2 and Checkpoint will work.%n%nContinue installing Checkpoint anyway?
en.WebView2Required=Setup was cancelled because Microsoft Edge WebView2 Runtime is missing.
en.AssocTask=Open .checkpoint files with Checkpoint
en.ListType=Checkpoint list
pt.DepsTitle=Verificando dependências
pt.DepsOk=Microsoft Edge WebView2 Runtime: já está instalado.
pt.DepsWillInstall=Será instalado primeiro: Microsoft Edge WebView2 Runtime (falta neste computador; o Checkpoint precisa dele para mostrar a interface).
pt.DepsNote=O .NET não é necessário: o Checkpoint já o inclui.
pt.DownloadingWebView2=Baixando o Microsoft Edge WebView2 Runtime...
pt.InstallingWebView2=Instalando o Microsoft Edge WebView2 Runtime...
pt.WebView2Failed=Não foi possível instalar o Microsoft Edge WebView2 Runtime (é preciso conexão com a Internet).%n%nVocê pode instalá-lo depois em https://developer.microsoft.com/microsoft-edge/webview2 e o Checkpoint funcionará.%n%nContinuar instalando o Checkpoint mesmo assim?
pt.WebView2Required=A instalação foi cancelada porque falta o Microsoft Edge WebView2 Runtime.
pt.AssocTask=Abrir os arquivos .checkpoint com o Checkpoint
pt.ListType=Lista do Checkpoint

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "assoc"; Description: "{cm:AssocTask}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SrcExe}"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Asociación por usuario (HKA = HKCU sin administrador, HKLM con él). El doble clic usa la instancia única de la app.
Root: HKA; Subkey: "Software\Classes\.checkpoint"; ValueType: string; ValueName: ""; ValueData: "Checkpoint.List"; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Checkpoint.List"; ValueType: string; ValueName: ""; ValueData: "{cm:ListType}"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Checkpoint.List\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\Checkpoint.exe,0"; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Checkpoint.List\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Checkpoint.exe"" ""%1"""; Tasks: assoc

[Icons]
Name: "{group}\Checkpoint"; Filename: "{app}\Checkpoint.exe"
Name: "{autodesktop}\Checkpoint"; Filename: "{app}\Checkpoint.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Checkpoint.exe"; Description: "{cm:LaunchProgram,Checkpoint}"; Flags: nowait postinstall skipifsilent

[Code]
const
  WebView2Id = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';   // instalador oficial de Microsoft (siempre la última versión)

var
  DownloadPage: TDownloadWizardPage;

function WebView2Version(Root: Integer; const SubKey: string): string;
begin
  if not RegQueryStringValue(Root, SubKey + chr(92) + WebView2Id, 'pv', Result) then Result := '';
end;

// WebView2 Runtime puede estar instalado para todo el equipo (vista de 32 o 64 bits) o solo para este usuario
function WebView2Installed: Boolean;
var
  V: string;
begin
  V := WebView2Version(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients');
  if V = '' then V := WebView2Version(HKLM64, 'SOFTWARE\Microsoft\EdgeUpdate\Clients');
  if V = '' then V := WebView2Version(HKCU, 'Software\Microsoft\EdgeUpdate\Clients');
  Result := (V <> '') and (V <> '0.0.0.0');
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(CustomMessage('DepsTitle'), CustomMessage('DownloadingWebView2'), nil);
end;

// Dependencias: se resumen antes de instalar y, si falta WebView2, se descarga e instala el runtime oficial
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: string): string;
begin
  Result := MemoDirInfo;
  if MemoTasksInfo <> '' then Result := Result + NewLine + NewLine + MemoTasksInfo;
  Result := Result + NewLine + NewLine + CustomMessage('DepsTitle') + ':' + NewLine + Space;
  if WebView2Installed then Result := Result + CustomMessage('DepsOk')
  else Result := Result + CustomMessage('DepsWillInstall');
  Result := Result + NewLine + Space + CustomMessage('DepsNote');
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
var
  Code: Integer;
  Failed: Boolean;
  Why: string;
begin
  Result := '';
  if WebView2Installed then Exit;

  Failed := False;
  Why := '';
  DownloadPage.Clear;
  DownloadPage.Add(WebView2Url, 'MicrosoftEdgeWebview2Setup.exe', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      DownloadPage.SetText(CustomMessage('InstallingWebView2'), '');
      DownloadPage.SetProgress(0, 0);
      // Sin ventanas; si no se es administrador, Microsoft lo instala solo para este usuario
      if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, Code) then
        Failed := True
      else if not WebView2Installed then
        Failed := True;
    except
      Failed := True;
      Why := GetExceptionMessage;
    end;
  finally
    DownloadPage.Hide;
  end;

  if Failed then
  begin
    if Why <> '' then Log('WebView2: ' + Why);
    // En instalaciones silenciosas se continúa: la app avisa por sí sola si no encuentra WebView2
    if SuppressibleMsgBox(CustomMessage('WebView2Failed'), mbError, MB_YESNO, IDYES) = IDNO then
      Result := CustomMessage('WebView2Required');
  end;
end;
