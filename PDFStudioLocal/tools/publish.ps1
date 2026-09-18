# S26 - publica o aplicativo para empacotamento.
#
# Uso:  powershell -ExecutionPolicy Bypass -File tools\publish.ps1
#       (ou `pwsh tools/publish.ps1`, se houver PowerShell 7 instalado)
#
# ESTE ARQUIVO E 100% ASCII, e nao e preciosismo: o Windows PowerShell 5.1 le
# arquivo UTF-8 SEM BOM como ANSI, e um travessao dentro de uma string quebra o
# terminador - o script morria no PARSER, antes de executar uma linha, quando o
# `pwsh` documentado nao estava instalado (medido em 2026-09-18, S26a). Os
# vizinhos ja seguiam a regra: build.ps1 e fetch-native.ps1 tem 0 bytes > 127.
#
# Produz `artifacts/publish/` com tudo que o Inno Setup precisa:
#   PDFStudio.App.exe + dependencias (self-contained)
#   native\   (pdfium e qpdf - binarios nativos, NAO versionados)
#   models\   (OCR/ONNX - 14 MB; vao juntos para o app funcionar SEM INTERNET)
#
# POR QUE SELF-CONTAINED: o DoD da S26 exige "o app abre em maquina limpa".
# Um build framework-dependent exige o runtime instalado, e isso e uma
# dependencia que o instalador nao controla.
#
# POR QUE OS MODELOS VAO JUNTOS (e nao baixados no primeiro uso): o DoD exige
# "app funciona com a internet desligada" e "nenhuma requisicao de rede". Baixar
# no primeiro uso violaria os dois no exato momento em que o usuario mais
# confiaria que o app e local.

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot          # PDFStudioLocal
$Out  = Join-Path $Root 'artifacts/publish'

Write-Host "publicando em $Out ..."

# O RuntimeIdentifier vem pela linha de comando de proposito: o csproj do App e
# de composicao (WPF) e fixar RID nele mudaria o build de todo mundo.
dotnet publish (Join-Path $Root 'src/PDFStudio.App/PDFStudio.App.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -o $Out

if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou ($LASTEXITCODE)" }

# Binarios nativos: o resolvedor do qpdf sobe a partir do diretorio base
# procurando `native/qpdf`, entao a pasta TEM de ficar ao lado do executavel.
foreach ($dir in @('native', 'models')) {
    $from = Join-Path $Root $dir
    if (-not (Test-Path $from)) {
        throw "esperado '$from' - rode tools/fetch-native.ps1 antes de publicar."
    }

    $to = Join-Path $Out $dir
    Write-Host "copiando $dir ..."

    # Apagar antes de copiar NAO e zelo. `Copy-Item <dir> -Destination <destino
    # que JA EXISTE> -Recurse` copia o diretorio PARA DENTRO do destino: a
    # SEGUNDA publicacao criava `native/native`, a terceira `native/native/native`.
    # Medido em 2026-09-18 (S26a), com o destino ja existente como o publish o
    # deixa: 2 arquivos na 1a copia, 4 na 2a. O pacote engordava ~30 MB por
    # publicacao, em silencio, e o setup.iss embarca tudo (`recursesubdirs`) --
    # o resolvedor continuava achando `native/qpdf`, entao nada quebrava: so
    # crescia.
    if (Test-Path $to) {
        Remove-Item -Path $to -Recurse -Force
    }

    Copy-Item -Path $from -Destination $to -Recurse -Force
}

# O que NAO pode estar no pacote, porque e dado de usuario ou lixo de build.
foreach ($lixo in @('logs', 'workspace', 'cache')) {
    $p = Join-Path $Out $lixo
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

Write-Host "pronto: $Out"
Write-Host "arquivos: $((Get-ChildItem $Out -Recurse -File).Count)"
