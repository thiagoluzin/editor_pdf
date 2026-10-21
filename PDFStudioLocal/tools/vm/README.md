# Laboratório Windows offline

Ferramentas de desenvolvimento; não entram no aplicativo distribuído.
O laboratório usa somente um disco qcow2 próprio, duas mídias somente de leitura,
uma porta serial de saída e QMP limitado a `127.0.0.1:44441`. Não tem placa de
rede ou compartilhamento de diretórios com o host.

## Preparação

1. Obter Windows Enterprise Evaluation no Evaluation Center da Microsoft.
2. Extrair a distribuição oficial de QEMU para Windows em `<lab>/tools/qemu`.
3. Disponibilizar pycdlib 1.14.0 no Python usado para preparar as mídias.
4. Gerar a mídia com `prepare-lab.py --package <pacote> --installer <setup>
   --previous-installer <setup-anterior> --corpus <corpus> --output <lab>/seed.iso`.
5. Opcionalmente usar `prepare-boot.py <iso-original> <iso-noprompt>` para copiar
   a ISO e trocar sua imagem EFI pela variante sem prompt, fornecida na própria
   ISO. O original não é modificado.
6. Executar `start-lab.ps1 -LabDirectory <lab>`. Para iniciar uma VM existente,
   acrescentar `-Resume`. O script recusa sobrescrever disco/firmware existentes.

Os nomes de entrada usados pelo script de partida estão explícitos no próprio
script. O laboratório de 2026-10-20 possui versões anteriores das mídias para
rastrear os ajustes; `seed-v4.iso` é a revisão usada no segundo ensaio TCG.

**Não conectar `Autounattend.xml` a computadores físicos.** O roteiro de instalação
particiona o disco zero do convidado. Somente o script de partida, que conecta
um arquivo qcow2 isolado, deve consumir essa mídia.

## Configuração revisada em 21/10

O modo padrão agora é BIOS, um CPU emulado e disco qcow2. O teste com firmware
UEFI gravável travou no primeiro snapshot; essa configuração não foi aprovada.
O modo BIOS gravou `bios-boot`, encerrou o QEMU e restaurou o mesmo estado com
`-Resume -CheckpointTag bios-boot`. Esse teste confirma a retomada persistente;
a aprovação do Windows e do produto é registrada separadamente.

Instalar as bibliotecas isoladas com `requirements-lab.txt`. Criar a mídia FAT
com `prepare-answer.py <lab>/answer-v7.img --bios`; criar a mídia de QA com
`prepare-lab.py ... --omit-answer --output <lab>/seed-<revisao>.iso`. Assim há
apenas um Autounattend, na mídia removível. O modo UEFI exige a variante do XML
sem `--bios`. O script recusa substituir imagens existentes.

`prepare-lab.py --ocr-fixture <scan-sintetico.pdf>` também inclui `scan-qa.pdf`.
Após o QA automatizado, atalhos exclusivos do laboratório permitem abrir o
scan e o PDF protegido pela interface, sem depender do clipboard do console.

`start-lab.ps1 -LabDirectory <lab> -SeedFile <arquivo-iso> -AnswerFile <arquivo-img>`
inicia uma instalação nova; com `-Resume`, inicia pelo disco existente. Nunca
usar uma nova instalação para retomar uma VM pausada.

`checkpoint.py <lab> --tag latest` pausa brevemente, grava disco e memória
juntos, confirma a presença do snapshot e continua a execução. Com `--pause`,
mantém a VM pausada após gravar. `checkpoint.json` registra a confirmação.
Para restaurar após fechar o processo, usar `start-lab.ps1 ... -Resume
-CheckpointTag latest` com as mesmas mídias e configuração da captura.
**QMP stop sozinho apenas pausa em memória: não permite recuperar o estado
após encerrar o processo.** Não confundir stop com checkpoint.

## Verificação

O primeiro login copia `guest-qa.ps1` para `C:\PDFStudioLab` e o agenda com token
sem elevação. O script registra ambiente, ausência de SDK/rede, instalação,
integridade, atalhos, abertura, desinstalação, preservação de documentos,
atualização e retorno ao instalador anterior quando fornecido.

Saídas no convidado: `C:\PDFStudioLab\results.jsonl`, `qa.log`, logs do Inno.
O mesmo resultado JSON é transmitido para `<lab>/guest-serial.log`.
Somente `AUTOMATED-QA-PASSED` confirma a conclusão do roteiro; a existência da
VM, da mídia ou dos scripts não confirma aprovação.

Após esse resultado e os ensaios visuais, o roteiro aguarda até 45 minutos
por `COLLECT-NOW.txt` no CD de QA. Preparar um CD pequeno com
`receive-evidence.py marker <lab>/collect-evidence.iso`; somente ao terminar
o ensaio visual, inseri-lo em `ide3-cd0` via `blockdev-change-medium` do QMP.
Não trocar o CD do Windows (`ide2-cd0`) nem retirar o instalador durante QA.
O convidado compacta logs do Inno/aplicativo e PDFs sintéticos do laboratório,
e envia o ZIP em blocos pela porta serial já existente. Nenhum agente de
convidado, adaptador de rede ou pasta compartilhada é necessário.

Executar `receive-evidence.py receive <lab>/guest-serial.log <saida-nova>`
depois de `transfer=end`. O receptor valida ordem, tamanho, SHA-256, CRC,
limites e caminhos antes de extrair, e recusa substituir uma saída existente.
Não imprimir o conteúdo base64 do log. Esse arquivo pode ser maior após a
coleta; consultar somente os metadados JSON dos registros de transferência.

`qmp.py query-status` inspeciona o estado do emulador. `qmp.py query-blockstats`
fornece estatísticas dos discos. `qmp.py system_powerdown` pede desligamento
normal do convidado. Não encerrar à força durante instalação ou gravação.

Para outro laboratório independente, `start-lab.ps1` aceita `-IsoFile`,
`-QemuDirectory`, `-QmpPort`, `-CpuCount` e `-VmName`. Usar diretório, disco e
porta exclusivos. Exemplo da alternativa Windows 10: `-QmpPort 44442
-CpuCount 2 -VmName PDFStudio-1.0.4-win10-offline-lab`. Não mudar a configuração
da VM existente para iniciar outra instalação. Consultar essa instância com
`qmp.py query-status --port 44442`; `checkpoint.py` lê a porta gravada em
`vm-process.json`. Restaurar snapshots com o mesmo número de CPUs e mídias.

Os fluxos visuais do produto são verificados separadamente, com cópias do corpus.
A conta e senha do XML são exclusivas da VM descartável e não devem ser usadas
em nenhum sistema com dados reais. O Windows de avaliação e os binários das
ferramentas não devem ser incluídos no pacote de distribuição do PDF Studio.

## Diagnóstico da VM

`read-guest-ntfs.py` lê arquivos específicos de uma VM BIOS/MBR pausada por
uma exportação NBD local explicitamente marcada `writable:false`. O cliente
implementa somente leitura e desconexão; recusa exportações graváveis, arquivos
acima de 64 MiB, caminhos absolutos e substituição da pasta de saída. Pausar
antes de exportar e sempre remover a exportação, parar o servidor NBD e retomar
a VM em um bloco `finally`. Consultar `query-block` para obter o node-name
atual; ele muda entre processos. Usar porta local livre. Não exportar discos
físicos nem dados pessoais.

As bibliotecas Dissect usadas aqui são exclusivas do laboratório e não podem
ser incorporadas ao PDFStudio. A licença AGPL do leitor NTFS/registro não é
autorização para acrescentar dependências AGPL ao produto.

`prepare-repair.py <nova-imagem-fat>` prepara somente um ajuste de timeout de
serviços para o Windows descartável já instalado. Exige o identificador do lab
nos logs, salva SYSTEM antes da alteração, carrega/descarrega o hive offline
e reinicia. Não contém instalação ou particionamento. Usar um snapshot completo
antes e iniciar com `start-lab.ps1 ... -Resume -RepairBoot -AnswerFile
<nova-imagem-fat>`. O DVD é tentado somente no primeiro boot. Confirmar a
execução lendo `C:\PDFStudioLab\repair-timeout.log`; mídia preparada não prova
reparo bem-sucedido. O ajuste não faz parte dos requisitos do PDFStudio.

O relógio por instruções (`icount`) foi tentado e abandonado neste host:
travou o emulador durante o boot. Não usá-lo para restaurar os snapshots normais.
