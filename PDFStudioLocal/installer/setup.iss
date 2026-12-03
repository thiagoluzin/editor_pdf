; S26 — instalador do PDFStudioLocal (Inno Setup 6).
;
; Compilar:  ISCC.exe /DPublishDir=<candidato> /O<saida-nova> installer\setup.iss
; Antes:     pwsh tools\publish.ps1 -OutputDirectory <candidato-novo>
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

#define MyAppName "FolioForge"
#ifndef MyAppVersion
  #define MyAppVersion "2.1.0"
#endif
#define MyAppPublisher "FolioForge"
#define MyAppExeName "PDFStudio.App.exe"
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif
#define RepoRoot ".."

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
;
; NAO ha escolha de modo (nenhum PrivilegesRequiredOverridesAllowed). A versao
; anterior tinha `=dialog` e isso quebrava a instalacao silenciosa: pela doc do
; Inno ([Setup]: PrivilegesRequiredOverridesAllowed) o dialogo de escolha de modo
; e "suppressible", ou seja, ele NAO e pulado em /VERYSILENT — o setup para no
; dialogo, reinicia elevado para o oferecer e nunca chega a copiar arquivo algum
; (medido em 2026-09-20: tres lancamentos silenciosos, zero arquivos trocados,
; nenhum log escrito, e o assistente esquecido aberto travando as tentativas
; seguintes por exclusao mutua).
;
; A instalacao e por usuario ({localappdata}) e nao precisa de escolha: com
; PrivilegesRequired=lowest e sem overrides, o setup nunca eleva. Se algum dia
; fizer falta instalar para todos os usuarios, acrescente SOMENTE `commandline`
; (aceita /ALLUSERS e /CURRENTUSER sem abrir dialogo) — nunca `dialog`.
PrivilegesRequired=lowest
; Nada de "executar ao sair" com surpresa, nada de auto-update.
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
; Identidade visual: icone multi-resolucao gerado por tools/make-icon.py —
; aparece no exe, no assistente, no Adicionar/Remover Programas e no atalho.
SetupIconFile={#RepoRoot}\src\PDFStudio.App\appicon.ico
WizardStyle=modern
; Wizard e redimensionavel por padrao no Inno 6.3+ (a diretiva WizardResizable
; virou obsoleta); SizePercent 120 deixa o wizard maior e legivel em 4K.
WizardSizePercent=120,120
OutputDir=..\artifacts\installer
OutputBaseFilename=FolioForge-Setup
; Metadados do exe/ARP (sem URL de proposito: nenhuma URL neste arquivo).
AppCopyright=(c) 2026 FolioForge
AppComments=FolioForge - Editor de PDF local: leitura, edicao, OCR offline, assinaturas e lote.
AppContact={#MyAppPublisher}
Compression=lzma2/max
SolidCompression=yes
; Sem tela de "escolha de idioma": um idioma so, sem download de traducao.
ShowLanguageDialog=no

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Atalho na area de trabalho"; GroupDescription: "Atalhos:"; Flags: unchecked

[Files]
; O executavel e TUDO que o publish gerou, incluindo native\ e models\.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.lib"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Nao inicia o app automaticamente: o usuario decide. Nada de "abrir site".
; (Nada aqui de proposito.)

[Registry]
; Nenhuma chave de Run, nenhuma chave de associacao forcing, nenhuma
; chave de telemetria. Desinstalar remove somente os arquivos instalados.

; Inno removes only installed files. User-created documents in {app} are preserved.

[Code]
{ Nenhuma funcao de rede, nenhum download, nenhuma chamada WinHTTP.
  Se este arquivo crescer com codigo que fala com a internet, o DoD da S26
  ("nenhuma requisicao de rede detectada") deixa de valer. }
