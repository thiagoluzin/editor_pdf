# Fechamento da entrega 1.0.4 — 2026-10-20

## Estado

**Projeto pausado a pedido do usuário em 21/10/2026. Não retomar trabalho,
instalação ou testes automaticamente.** A retomada agendada
`retomar-pdf-studio-s-00h05` foi alterada para PAUSED e isso foi confirmado
no arquivo de configuração. Não havia processos QEMU ou portas QMP em escuta
na verificação após o pedido.

**VMs apagadas após o usuário reiterar a ordem de exclusão em 21/10/2026.**
A nova remoção com caminhos literais, sem Force e sem exclusão recursiva,
foi aceita e concluída. Foram removidos os dois discos principais, os discos
de tentativas anteriores e de inspeção, snapshots internos, variáveis UEFI e
as imagens FAT de respostas/reparo: 13 arquivos. A verificação posterior não
encontrou discos qcow2/VHD/VHDX/VMDK ou arquivos de memória de VM no laboratório,
nem processos QEMU em execução. As recusas anteriores deixaram de ser um
impedimento. O código, os pacotes e as evidências foram preservados; as ISOs
de instalação permanecem como mídias, sem VM instalada. O projeto segue pausado.

Candidato atual: **revisão 4**, com os mesmos binários
da revisão 3 (produto `62bb7f0`) e correção do manifesto no commit `055e509`.
As seções “Revisão 3” e “Revisão 4” abaixo reúnem os resultados atuais;
as seções anteriores preservam o histórico.
Resta o roteiro no Windows limpo. A abertura protegida pela interface passou
na revisão 4 no host às 04:29 de 21/10, conforme registro ao final.
Busca durante indexação, movimento de página e troca/fechamento sob atividade
foram conferidos. Este registro ainda não aprova a publicação.

Antes da pausa, o usuário havia autorizado terminar a 1.0.4 antes das melhorias
de sessão, desfazer e recuperação. Essas melhorias continuam somente planejadas;
a publicação da 1.0.4 ainda não está aprovada.

## Base preservada

- Branch: `codex/entrega-1.0.4-e-sessao`.
- Commit `9c2ebbd`: preserva as alterações previamente existentes e verificadas.
- Nenhum push executado.
- Pacote congelado:
  `artifacts/candidato-estavel-20261011/package/PDFStudioLocal-1.0.4-win-x64-final`.
- ZIP SHA-256:
  `1DABFA8A59B31CB3A3B67DE74690A2320E4153560EFC6EDA818FA60CB82BF7C0`.
- Fontes exatos: `artifacts/fechamento-1.0.4-20261020/sources-1.0.4-9c2ebbd.zip`.
  SHA-256: `B10F411CF744995823B32B60A0A79A5DE106D8BBD8A635E520F9BCE9F4D293D8`.

## Evidência concluída no host

- `verify.ps1`: build sem avisos/erros; 1490 testes unitários aprovados,
  seis ignorados por ausência de LibreOffice; 85 testes de aplicativo aprovados.
  Log: `artifacts/verificacao-2026-10-20.log`.
- LibreOffice 26.8.1 extraído como imagem administrativa em diretório isolado,
  sem instalação global. Integração direcionada: 15 aprovados, zero ignorados,
  zero falhas. Log e TRX:
  `artifacts/fechamento-1.0.4-20261020/libreoffice-tests.log` e
  `tests/libreoffice.trx` sob essa mesma pasta.
- Instalador gerado com Inno Setup 6.7.3 a partir do pacote congelado.
  Arquivo: `artifacts/fechamento-1.0.4-20261020/installer/PDFStudioLocal-Setup.exe`.
  SHA-256: `DBA35A700BDF83A98EC947C572AB6AD2690FFB9DC697C1F112C8E333C193349E`.
- Instalador anterior localizado:
  `PDFStudioLocal/artifacts/release-1.0.3/PDFStudioLocal-1.0.3-Setup.exe`;
  metadado ProductVersion confirma 1.0.3.

## Laboratório

Scripts reproduzíveis em `PDFStudioLocal/tools/vm`.
Dados descartáveis em `artifacts/fechamento-1.0.4-20261020`.

O host não tem hipervisor ativo. QEMU usa emulação TCG, disco qcow2 de capacidade
virtual de 64 GiB, sem placa de rede, sem pastas compartilhadas e sem discos
físicos expostos. O instalador do Windows só pode particionar esse arquivo.
A VM usa conta local exclusiva de laboratório; sua senha pública de teste
não é credencial do usuário.

Windows obtido no [Evaluation Center da Microsoft](https://www.microsoft.com/en-us/evalcenter/download-windows-11-enterprise).
ISO original preservada, SHA-256 calculado:
`67CEC5865EAA037A72DDC633A717A10A2BED50778862267223DDB9C60EF5DA68`.
Uma cópia usa a imagem EFI `efisys_noprompt.bin` da própria Microsoft para
dispensar a janela de cinco segundos para pressionar uma tecla.
Apenas essa imagem de boot foi trocada; o programa valida o conteúdo original
antes da troca. SHA-256 da cópia:
`07B76CAFE7AD00879A83BFEFB34F12CB72E0FEA29B2824B3A180F13764CCC07B`.

O roteiro preparado verifica token sem elevação, ausência de SDK e rede,
integridade de 489 arquivos instalados, atalhos, abertura do aplicativo,
desinstalação, preservação de PDF criado pelo usuário, atualização da 1.0.3
e retorno à 1.0.3. Resultados serão enviados por porta serial virtual para
`guest-serial.log`; a execução preparada ainda não equivale a aprovação.

A primeira tentativa com TCG de múltiplas threads travou antes do instalador
(CPU parou de avançar, console e QMP sem resposta). O processo exclusivo da VM
foi encerrado e o laboratório reiniciado com TCG de uma thread, dois CPUs
virtuais e 4 GiB de RAM.

## Ainda pendente

- Concluir instalação do Windows e executar o roteiro dentro da VM.
- Ensaios visuais: senha de PDF protegido, busca durante indexação, mover página,
  trocar/fechar documento durante atividade.
- Consolidar hashes, registros e procedimento de retorno.
- Só depois avançar para sessão, desfazer contínuo e recuperação de trabalho.

No ensaio visual preliminar no host, a automação perdeu o foco de uma janela
modal de senha WPF. Isso não foi classificado como defeito do produto nem como
teste aprovado.

## Ponto de retomada

O segundo processo da VM responde ao QMP, mas a janela foi minimizada durante
o trabalho. A ferramenta de UI retorna `window is minimized` ao observar e
`user input was detected in this window` ao tentar restaurar, impedindo a
inspeção do console. Foi solicitado ao usuário restaurar a janela QEMU pela
barra de tarefas. Não usar outra ferramenta para contornar essa proteção.

Na última inspeção, o DVD havia fornecido aproximadamente 525 MiB e ainda não
havia escrita no qcow2. Portanto, não há evidência de Windows instalado nem de
execução do roteiro de QA. O processo continua ativo; consultar `vm-process.json`
e `qmp.py query-status` antes de iniciar outra instância.

### Retomada noturna autorizada

Em 20/10, foi possível restaurar o console e confirmar visualmente a instalação
do Windows em 11%, com escrita no disco virtual. O usuário informou que estava
usando a máquina e depois pediu trabalho somente de madrugada, iniciando às
00:05. A interação visual foi interrompida e a VM foi pausada via QMP `stop`;
`query-status` confirmou `paused`, `running: false`.

Foi criada a automação de retomada única `retomar-pdf-studio-s-00h05`, para
21/10/2026 às 00:05, America/Sao_Paulo. Retomar o processo existente com
`python PDFStudioLocal/tools/vm/qmp.py cont`, após conferir sua identidade e
estado. Não reiniciar a instalação nem criar outra VM. A conclusão da 1.0.4
continua precedendo as melhorias de sessão, desfazer e recuperação.

### Execução de 21/10 e revisão do candidato

Às 00:05, o processo anterior já não existia e o QMP recusava conexão. A imagem
qcow2 passou na verificação estrutural, mas a partição EFI estava vazia. Uma
cópia VHD de inspeção foi criada sem modificar o disco original. O usuário
autorizou explicitamente refazer a instalação e continuar sem novas consultas.

O primeiro ensaio de snapshot com firmware UEFI em qcow2 travou. A configuração
BIOS, com um CPU emulado e disco qcow2, gravou o snapshot `bios-boot` (439 MiB de
memória). O QEMU foi encerrado normalmente e reaberto com `-loadvm bios-boot`;
o estado voltou a `running` e a tela de carregamento do Windows reapareceu.
Isso prova a persistência de disco e memória, não a instalação do Windows.
Registro em `artifacts/fechamento-1.0.4-20261020/checkpoint.json`.

O roteiro de instalação está também numa imagem FAT removível independente.
No modo BIOS, a variante do XML usa uma partição NTFS primária ativa. A mídia
de QA foi ejetada temporariamente para evitar conflito entre dois arquivos
Autounattend; será reinserida com o instalador e manifesto atualizados.

O ensaio de interface do candidato congelado revelou um bloqueador: clicar na
terceira miniatura mudava o contador, mas mantinha a primeira página na tela.
O controle conectava a navegação somente em Loaded, antes de existir documento.
Foi corrigida a conexão em DataContextChanged e a desconexão da sessão anterior.
O teste com janela WPF real falhou antes da correção e passou depois, incluindo
a troca de documento. Logs `viewer-before-fix.log`, `viewer-after-fix.log` e TRX.

Foram adicionadas ações de mover uma página para cima/baixo no menu das
miniaturas, reutilizando MovePageCommand e Undo. Quatro testes direcionados de
interface passaram (navegação, troca, movimento nos dois sentidos e menu
existente). O arraste pela ferramenta de UI não foi considerado aprovado.

Está sendo gerado um novo candidato 1.0.4 em diretório `package/...-revisao2`.
Os hashes e binários registrados acima continuam identificando o candidato
anterior; não representam a revisão com a correção de navegação.

### Revisão 3 — validação e empacotamento

O candidato atual está em `package/PDFStudioLocal-1.0.4-win-x64-revisao3`,
separado dos candidatos anteriores preservados. Além da conexão do viewer,
restaura a página inicial após o layout terminar: abrir outro PDF não pode
deixá-lo rolado até o meio da primeira página. O teste WPF cobre posição
inicial, navegação, troca e eventos atrasados do documento anterior.

`verify.ps1 -IncludePublish` concluiu com **1.498 testes unitários e 88 testes
de aplicação aprovados**, sem falhas, pulos, avisos ou erros de compilação.
O LibreOffice isolado foi fornecido para executar também os testes de Office.
Registro: `artifacts/fechamento-1.0.4-20261020/verify-publish-revisao3.log`.

Os **88 testes de aplicação** passaram também numa cópia isolada dos testes
com as **16 DLLs PDFStudio do pacote publicado**, incluindo o App.dll com RID.
Hashes correspondentes em `tests/published-assembly-hashes.json`, resultado
em `tests/published-assemblies-root-fixed.log` e TRX de mesmo nome. A primeira
tentativa isolada ficou fora de `PDFStudioLocal`, impedindo os fixtures de
encontrar a solução, corpus e dependências: 76 falhas de preparação, 12 passes.
Foi preservada em `tests/published-assemblies.log`; reposicionar a cópia sob
`PDFStudioLocal/artifacts` resolveu sem modificar produto ou testes.

O manifesto do publish valida 511 arquivos; a distribuição exclui PDB e LIB,
restando 493 arquivos, incluindo o próprio manifesto. Todos os SHA-256 do
manifesto foram recalculados, e o ZIP passou CRC e comparação de entradas.
Evidência: `tests/revisao3-integrity.json`.

A auditoria de imports PE encontrou dependências do ONNX Runtime que não
estavam na raiz do aplicativo: `msvcp140.dll`, `msvcp140_1.dll`,
`vcruntime140.dll` e `vcruntime140_1.dll`. O publish agora copia os mesmos
redistribuíveis Microsoft já presentes no bundle qpdf, sem modificar os
arquivos. Hashes iguais, versão 14.51.36247.0 e assinaturas válidas constam
em `tests/app-local-runtime-audit.json`. A mídia final inclui teste de carga
das bibliotecas nativas no Windows sem SDK; esse teste ainda precisa rodar.

Instalador da revisão 3: `installer-revisao3/PDFStudioLocal-Setup.exe`.
SHA-256: `D6F26F9D75EB0977709707DBBFE9713229F1F1B3F4B36D605501C0343E4E394F`.
ZIP portátil: `PDFStudioLocal-1.0.4-win-x64-revisao3.zip`, excluindo PDB e LIB
como no instalador. SHA-256:
`37702327582BC12E54BD8CEF22F4B6573A19D4BDCC3C1B08B038E2C9D5C70F4B`.
Mídia de QA `seed-final-r3.iso`, com manifesto de **493 arquivos** e sem
Autounattend duplicado, reinserida na VM existente.
Depois foi substituída por `seed-final-r3-visual.iso`, mantendo o mesmo
instalador e manifesto e acrescentando um scan sintético e atalhos de ensaio
após o QA. A cópia usada no Windows 10 fica dentro de `windows10-lab/`.

Ensaios visuais executados na revisão 2, sobre os mesmos fluxos de edição:

- Mover página pelo menu: ordem 1,3,2; Ctrl+Z restaura; Ctrl+Y reaplica.
  Salvar como gerou PDF estruturalmente válido (`qpdf --check`), com ordem
  1,3,2 confirmada por conteúdo, preservando o hash do original.
  Evidência: `tests/manual-ui-move.json`.
- Buscar `agulha` durante indexação: resultado e destaques apareceram sem
  esperar terminar a classificação. Limite de 5.000 resultados respeitado.
- Trocar documento durante indexação de 5.000 páginas: o PDF de uma página
  assumiu o viewer, sem progresso antigo reaparecer. Evidência:
  `tests/manual-ui-search-switch.json`.
- Fechar durante indexação: processo terminou no prazo e registrou parada
  normal do host. O observador não disponibilizou código de saída; não
  inferir zero. Evidência: `tests/manual-ui-close.json`.

O Windows 11 permanece no carregamento do Setup em TCG. Foi iniciado outro
laboratório isolado para Windows 10 Enterprise LTSC 2021, sistema suportado
pelo aplicativo, com dois CPUs emulados e QMP na porta 44442. A VM Windows 11
continua preservada na porta 44441. A imagem do Windows 10 veio do CDN oficial
Microsoft; SHA-256 `E4AB2E3535BE5748252A8D5D57539A6E59BE8D6726345EE10E7AFD2CB89FEFB5`,
igual ao valor EN-US x64 do documento oficial
[Windows 10 Evaluation Hash Values](https://download.microsoft.com/download/c/1/1/c11d2ca5-967c-45c0-bc7d-2d9ca3f1fe07/Windows10Enterprise22H2HashValues.pdf).
Imagem e documento de hashes estão em `downloads/`; configuração e resultados
da segunda VM ficam em `windows10-lab/`.
Às 01:44 de 21/10, a interface confirmou “Installing Windows”, cópia de
arquivos concluída e preparação de arquivos em 0%, com escrita no qcow2.
O snapshot `winpe-loaded` foi gravado antes dessa etapa e confirmado pelo QMP.
Às 01:47, ambas as VMs tiveram o snapshot persistente `latest` confirmado.
O Windows 11 ficou **pausado** nesse snapshot, para concentrar recursos na
instalação do Windows 10; este continuou em execução. Não iniciar uma terceira
instalação nem recriar os discos. Consultar `vm-process.json` e `checkpoint.json`
de cada laboratório antes de retomá-los.

A aprovação da entrega continua pendente do ensaio real no Windows limpo e
da senha do PDF protegido. Não iniciar as melhorias de sessão antes de fechar
esses critérios. Os registros acima de tentativas anteriores são históricos;
esta seção identifica o candidato e os testes atuais.

Na conferência visual da revisão 3, a primeira página abriu no topo e clicar
na terceira miniatura exibiu de fato “Página 3 de 3”. Cancelar a abertura
protegida preservou o documento anterior. A ferramenta também perde o foco
ao enviar uma tecla ao PasswordBox modal; a senha continua pendente na VM,
sem atribuir a limitação de automação a um defeito do aplicativo.

### Revisão 4 — manifesto da distribuição

Foi detectado que o manifesto interno da revisão 3 ainda listava PDB e LIB,
apesar de esses arquivos não serem distribuídos pelo instalador e pelo ZIP.
O publish foi corrigido para gerar o manifesto somente dos arquivos de runtime.
A revisão 3 continua preservada; o candidato corrente é
`package/PDFStudioLocal-1.0.4-win-x64-revisao4`.

A revisão 4 foi copiada da 3 e teve **somente `manifest-sha256.json` alterado**.
Os outros **511 arquivos têm SHA-256 idêntico**, incluindo as 16 DLLs
PDFStudio já exercitadas pelos 88 testes do pacote publicado. Não houve nova
compilação de código nem alteração de bibliotecas/modelos. Evidência:
`tests/revisao4-only-manifest-change.json`.

O manifesto agora tem **492 entradas**, correspondentes exatamente aos arquivos
da distribuição além dele próprio; instalador e ZIP contêm **493 arquivos**.
O instalador Inno foi recompilado a partir dessa árvore, sem alterar AppId ou
versão. A mídia `seed-final-r4.iso` foi inserida nas duas VMs, com o mesmo
roteiro de QA e scan sintético do ensaio visual.

- Instalador: `installer-revisao4/PDFStudioLocal-Setup.exe`, SHA-256
  `989ED2D8951837CBF74F7E7DD3818934198165E22B6276BC539733D2A2D102FC`.
- ZIP portátil: `PDFStudioLocal-1.0.4-win-x64-revisao4.zip`, SHA-256
  `87506DACCB8FA0A0B157F10316236B53670783E6D1F742F76F6DF98544A49351`.

Às 02:01 de 21/10, o Windows 10 mostrou preparação de arquivos em **44%**.
O Windows 11 continua pausado. Não confundir progresso da instalação do
sistema operacional com aprovação do aplicativo; aguardar o roteiro no
convidado e os ensaios visuais restantes.

Atualização do laboratório: o Windows 10 usa agora `seed-final-r4-v3.iso`.
O instalador e manifesto continuam os mesmos da revisão 4. O roteiro verifica
também os hashes das 16 DLLs PDFStudio depois da atualização e da restauração
da versão corrente, e exige versão 1.0.3 na instalação anterior e no retorno.
O script passou no parser do **Windows PowerShell 5.1**, usado pelo convidado.
O scan visual incluído é `ui/scan-normalizado.pdf` do ensaio de 11/10: RGB,
1273×1800, sem cadeia ASCII85+Flate. A variante `scan-texto.pdf` com essa cadeia
foi substituída antes do primeiro login, para usar o fixture já normalizado.
Isso não modifica o programa nem os documentos do corpus.

Snapshot mais recente do Windows 10 confirmado às 02:13, antes dessa última
troca de fixture: disco e 3,98 GiB de RAM em `latest`, mídia `seed-final-r4-v2.iso`.
O processo continuou normalmente e, às 02:23, a interface mostrava **98%**.
`vm-process.json` identifica a mídia atual; `checkpoint.json` identifica a mídia
exata da captura. Um próximo snapshot deve registrar a mídia v3 já inserida.

Antes do primeiro login, a mídia passou a `seed-final-r4-evidence.iso`, com o
mesmo pacote e fixture normalizado. O roteiro acrescenta coleta opcional dos
logs/PDFs sintéticos pela porta serial, após inserir `collect-evidence.iso`
**somente depois do QA automatizado e visual**. O receptor
`tools/vm/receive-evidence.py` verifica integridade e caminhos antes de extrair.
Um round-trip sintético passou; um ZIP com travessia de diretórios foi recusado
antes de criar saída. A API ZIP foi exercitada no Windows PowerShell 5.1.
Isso é preparação de evidências, não execução aprovada do convidado.

Às 02:35, a VM iniciou o Windows pelo disco após concluir arquivos, recursos
e atualizações da mídia. A porta serial ainda estava vazia; o roteiro do
aplicativo só começa no primeiro login. O Windows 11 permanece pausado.

O laboratório Windows 10 usa agora `seed-final-r4-taskfix.iso`. Um ensaio real
de passagem de argumentos para Windows PowerShell 5.1 encontrou que a raiz
citada `"E:\"` chega ao processo como `E:"`. A ação da tarefa passa `E:\.`
e usa o caminho absoluto do PowerShell, preservando a raiz do DVD. Os códigos
de caracteres antes/depois constam de `tests/task-argument-root.json`.
O ajuste é do roteiro do laboratório, sem mudança no instalador da revisão 4.

Às 03:00, `latest` do Windows 10 foi novamente confirmado com essa mídia,
disco já instalado e 788 MiB de RAM no início posterior. A VM continuou em
execução; às 03:05 chegou à configuração inicial (“Just a moment”).

### Diagnóstico da configuração inicial — 21/10, 04:20

A instalação dos arquivos do Windows terminou, mas a configuração OOBE ainda
não terminou. Às 03:32 apareceu “Why did my PC restart?”. A tentativa pelo
botão Next voltou à configuração e reiniciou novamente. **Nenhum teste do
aplicativo foi executado no convidado; a 1.0.4 continua pendente de aprovação.**

A inspeção somente de leitura do NTFS pela exportação NBD local da VM pausada
confirmou que a conta descartável Lab existe. Os eventos registram o serviço
State Repository travado na inicialização, AppXSvc com dependência falhando
e outros serviços excedendo o limite de 30 segundos. Há também avisos de
repetição de I/O e timeout de ativação de CloudExperienceHost. Evidências em
`windows10-lab/oobe-inspection-4` e `oobe-inspection-7`; isso aponta falhas da
preparação do sistema em TCG, sem demonstrar defeito do PDFStudio.

A experiência com relógio por instruções (`icount`) travou o QEMU tanto com
uma quanto com duas CPUs. Ela foi abandonada e removida do launcher. O
snapshot normal `oobe-normal-clock` foi restaurado. Um novo snapshot completo
`before-service-repair` foi confirmado às 04:17, antes de qualquer reparo.

Foi preparada uma mídia FAT separada, `answer-repair-timeout.img`, cujo
unattend contém **somente RunSynchronous do WinPE**, sem DiskConfiguration
nem ImageInstall. O roteiro exige o identificador do laboratório nos logs,
preserva uma cópia do hive SYSTEM e amplia ServicesPipeTimeout para 120 s,
depois descarrega o hive e reinicia. Nenhum SDK, driver adicional ou software
do produto é instalado por esse reparo. A execução ainda precisa ser
confirmada pelo log no disco. A alteração de timeout é restrita ao convidado;
o host e o pacote da revisão 4 permanecem preservados.

Referência do timeout: [Microsoft KB 922918](https://learn.microsoft.com/en-us/troubleshoot/windows-server/system-management-components/service-not-start-events-7000-7011-time-out-error).
O artigo trata de Windows Server; a aplicação ao laboratório cliente emulado
é uma tentativa de diagnóstico, não uma correção já comprovada.

Às 04:29, foi concluído no host o ensaio pendente de **abertura visual com
senha correta** na revisão 4. O diálogo foi preenchido via acessibilidade
SetValue e o botão Abrir exibiu o documento de uma página, título “Amostra 01
- uma pagina” e rodapé Página 1/1. A dificuldade anterior era o foco do helper
durante digitação, e não uma falha demonstrada do aplicativo. Evidências:
`tests/manual-ui-protected-revisao4.json` e `ui-profile-revisao4/logs`. O processo
foi encerrado normalmente pela janela, sem modificar o fixture. Este ensaio
no host não substitui o gate de instalação limpa.

O primeiro boot do reparo retornou sem alterar o hive. A inspeção do `boot.wim`
original confirmou que **findstr.exe não está no WinPE da mídia**, embora reg
e wpeutil estejam presentes. O roteiro agora usa explicitamente o findstr do
Windows instalado e agrupa o laço de ControlSet com parênteses. Nova mídia
`answer-repair-timeout-v3.img`; snapshot completo `before-service-repair-v3`
confirmado às 04:33. A execução do reparo continua sujeita à confirmação do log.

Para iniciar o DVD sem perder a confirmação de cinco segundos entre chamadas
de ferramenta, foi criada uma cópia da ISO Windows 10 removendo somente
`/boot/bootfix.bin`. A ISO original permanece preservada. Cópia BIOS noprompt:
`downloads/windows10-ltsc-eval-bios-noprompt.iso`, 4.898.580.480 bytes, SHA-256
`662D194212044BD86795AB104604C571A7C04E0C987AE6DACF56E854F1CD33B3`.
As mídias de reparo não contêm ImageInstall nem DiskConfiguration e o launcher
retorna ao disco no próximo boot. O laboratório continua sem adaptador de rede.
