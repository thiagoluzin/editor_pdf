; S26 — instalador do PDFStudioLocal (Inno Setup 6).
;
; Compilar:  ISCC.exe installer\setup.iss
; Antes:     pwsh tools\publish.ps1   (gera artifacts\publish)
;
; PRIVACIDADE (verificacao final da tarefa 5, e nao e decorativo):
;   - instala em %LOCALAPPDATA%\Programs, SEM privilégio de administrador
;     (PrivilegesRequired=lowest): nao escreve em lugar nenhum do sistema;
;   - NAO cria atalho de nuvem, NAO registra telemetria, NAO cria servico,
;     NAO exige conta e NAO tem auto-update;
;   - NAO ha uma unica URL neste arquivo. Se aparecer uma, e regressao.
;
; Os modelos de OCR vao JUNTOS (nao baixados no primeiro uso) porque o DoD
; exige que o app funcione com a internet desligada.

#define MyAppName "PDFStudioLocal"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "PDFStudioLocal"
#define MyAppExeName "PDFStudio.App.exe"
#define PublishDir "..\artifacts\publish"

[Setup]
AppId={{B4F2A1C8-6D3E-4A57-9C21-5E8D7F0A1B62}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; Tudo debaixo de %LOCALAPPDATA%: instalacao por usuario, sem UAC.
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
; Sem admin: um editor local e pessoal nao precisa de acesso de maquina.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; Nada de "executar ao sair" com surpresa, nada de auto-update.
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=PDFStudioLocal-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Sem tela de "escolha de idioma": um idioma so, sem download de traducao.
ShowLanguageDialog=no

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Atalho na area de trabalho"; GroupDescription: "Atalhos:"; Flags: unchecked

[Files]
; O executavel e TUDO que o publish gerou, incluindo native\ e models\.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Nao inicia o app automaticamente: o usuario decide. Nada de "abrir site".
; (Nada aqui de proposito.)

[Registry]
; Nenhuma chave de Run, nenhuma chave de associacao forcing, nenhuma
; chave de telemetria. Instalacao limpa: desinstalar remove a pasta e so.

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
{ Nenhuma funcao de rede, nenhum download, nenhuma chamada WinHTTP.
  Se este arquivo crescer com codigo que fala com a internet, o DoD da S26
  ("nenhuma requisicao de rede detectada") deixa de valer. }
