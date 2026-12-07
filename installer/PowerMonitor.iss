; Instalador do PowerMonitor (Inno Setup 6.3 ou mais novo; gratuito: https://jrsoftware.org/isinfo.php).
; Quem gera o instalador e o gerar-instalador.cmd: ele publica o programa COM o .NET junto (pasta installer\publicado) e chama o
; compilador do Inno Setup (ISCC) passando /DPublishDir e /DMyAppVersion. O instalador pronto fica em installer\saida\PowerMonitor-Setup.exe.
; O PC de destino nao precisa ter .NET, SDK nem nada instalado.

#ifndef MyAppVersion
  #define MyAppVersion "1.0"
#endif
#ifndef PublishDir
  #define PublishDir "publicado"
#endif

#define MyAppName "PowerMonitor"
#define MyAppExe "PowerMonitor.exe"

[Setup]
; GUID fixo: e ele que faz uma versao nova atualizar a anterior em vez de instalar uma segunda copia. Nao mude.
AppId={{42424BBA-8B2F-4B96-A762-C4138F8CFDAB}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppName}
; mesma pasta fixa do instalar.cmd, para atualizar essa instalacao no lugar (e a tarefa "Iniciar com o Windows" continuar valendo)
DefaultDirName=C:\PowerMonitor
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=saida
OutputBaseFilename=PowerMonitor-Setup
SetupIconFile=..\src\PowerMonitor.Desktop\Assets\PowerMonitor_Escuro.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; o programa pede administrador (ler os sensores do PC), entao o instalador tambem
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; o programa fica na bandeja sem janela: o fechamento e feito pelo codigo abaixo (pergunta antes)
CloseApplications=no
RestartApplications=no

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar um atalho na Área de Trabalho"; GroupDescription: "Atalhos:"

[Files]
; tudo o que o dotnet publish gerou: o programa, o .NET, as bibliotecas e a tabela de CPUs (pasta data)
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; guia de primeiro uso: vai junto na pasta do programa (copia sem os marcadores [PRINT:] do original em your_files)
Source: "..\Tutorial-Primeiro-Uso.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; O guia de primeiro uso vai em C:\PowerMonitor (ver [Files] acima), mas sem atalho no Menu Iniciar:
; o atalho apontava direto para o .md e ficava com o icone generico de pagina em branco.
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; WorkingDir: "{app}"; Comment: "Consumo de energia do PC"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; WorkingDir: "{app}"; Comment: "Consumo de energia do PC"; Tasks: desktopicon

[UninstallDelete]
; O desinstalador do Inno apaga so os atalhos que ele mesmo criou (todos os usuarios, {autoprograms}). Mas o
; instalar.cmd cria o atalho no Menu Iniciar do proprio usuario (%APPDATA%\Microsoft\Windows\Start Menu\Programs),
; fora do instalador — por isso ele ficava no Menu Iniciar depois de desinstalar. Apaga esses tambem.
Type: files; Name: "{userprograms}\{#MyAppName}.lnk"
Type: files; Name: "{userprograms}\{#MyAppName} - Tutorial de primeiro uso.lnk"
Type: files; Name: "{userdesktop}\{#MyAppName}.lnk"

[Run]
; "Abrir agora" roda, por padrao, com o usuario original (sem elevacao), e o programa exige administrador: o Windows recusa (erro 740).
; shellexec abre do mesmo jeito que o atalho: com o aviso de administrador (UAC).
Filename: "{app}\{#MyAppExe}"; Description: "Abrir o {#MyAppName} agora"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; se "Iniciar com o Windows" estava ligado, a tarefa agendada e removida junto
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#MyAppName}"" /F"; Flags: runhidden; RunOnceId: "RemoverTarefaIniciarComWindows"

[Code]
// O PowerMonitor fica aberto na bandeja e trava a troca dos arquivos. Antes de instalar ou desinstalar, pergunta e fecha.
function PowerMonitorRodando(): Boolean;
var
  Codigo: Integer;
begin
  Result := False;
  if Exec(ExpandConstant('{cmd}'), '/C tasklist /FI "IMAGENAME eq {#MyAppExe}" /NH | find /I "{#MyAppExe}"', '', SW_HIDE, ewWaitUntilTerminated, Codigo) then
    Result := (Codigo = 0);
end;

function FecharPowerMonitor(): Boolean;
var
  Codigo: Integer;
begin
  if not PowerMonitorRodando() then
  begin
    Result := True;
    Exit;
  end;

  if MsgBox('O PowerMonitor está aberto e precisa ser fechado para continuar (perde no máximo o último minuto de medição).' + #13#10#13#10 + 'Fechar agora?', mbConfirmation, MB_YESNO) = IDNO then
  begin
    Result := False;
    Exit;
  end;

  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExe}', '', SW_HIDE, ewWaitUntilTerminated, Codigo);
  Sleep(1500);
  Result := not PowerMonitorRodando();
  if not Result then
    MsgBox('Não consegui fechar o PowerMonitor. Feche pelo ícone da bandeja (botão direito > Sair) e rode de novo.', mbError, MB_OK);
end;

function InitializeSetup(): Boolean;
begin
  Result := FecharPowerMonitor();
end;

function InitializeUninstall(): Boolean;
begin
  Result := FecharPowerMonitor();
end;

// O banco e as configuracoes ficam em %LOCALAPPDATA%\PowerMonitor. Por padrao o desinstalador NAO apaga isso (para reinstalar sem perder o
// historico); pergunta antes, com "Nao" como resposta padrao. Em desinstalacao silenciosa nunca apaga.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Pasta: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    Pasta := ExpandConstant('{localappdata}\PowerMonitor');
    if DirExists(Pasta) and (not UninstallSilent()) then
    begin
      if MsgBox('Remover também o histórico e as configurações do PowerMonitor?' + #13#10 + Pasta + #13#10#13#10 + 'Se pretende reinstalar depois, escolha Não para manter o histórico.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(Pasta, True, True, True);
    end;
  end;
end;
