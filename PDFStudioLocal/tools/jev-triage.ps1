# Adaptador externo do Jev (System One Model, TypeSafe) para o PDFStudio.
#
# O nucleo do app nao faz chamada de rede (contrato §5, guardado por
# ContractSemRedeTests). Este script e o UNICO lugar onde HTTP existe: le o
# payload JSON no stdin, consulta a API System One e escreve a resposta no
# stdout — o mesmo padrao do qpdf na S16 (subprocesso, stdin/stdout).
#
# Configuracao:
#   PDFSTUDIO_JEV_TOOL = pwsh -NoProfile -File "C:\caminho\jev-triage.ps1"
#
# Erros: qualquer falha (sem chave, HTTP diferente de 2xx, JSON invalido) sai
# no stderr e o stdout fica vazio — o app mantem a heuristica da S08, que e
# exatamente o comportamento de fallback definido no PageTriageService.

$ErrorActionPreference = "Stop"

$payloadBruto = [Console]::In.ReadToEnd()
$payload = $payloadBruto | ConvertFrom-Json

# Mesma resolucao de chave do herdr-jev: ambiente, com trim.
$chave = $env:TYPESAFE_API_KEY
if (-not $chave -or $chave.Trim().Length -eq 0) {
    [Console]::Error.WriteLine("TYPESAFE_API_KEY ausente; Jev desativado")
    exit 1
}

$endpoint = "https://api.typesafe.ai/v1/systemone"

try {
    $resposta = Invoke-RestMethod -Method Post -Uri $endpoint `
        -ContentType "application/json; charset=utf-8" `
        -Headers @{ Authorization = "Bearer $($chave.Trim())" } `
        -Body $payloadBruto -TimeoutSec 5

    # O app espera o envelope de answers; repassa sem reinterpretar.
    $resposta | ConvertTo-Json -Depth 12 -Compress | [Console]::Out.Write()
} catch {
    [Console]::Error.WriteLine("Consulta falhou: $($_.Exception.Message)")
    exit 2
}
