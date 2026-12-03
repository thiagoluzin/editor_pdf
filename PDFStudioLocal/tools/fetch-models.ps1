# Downloads de desenvolvimento; o aplicativo continua offline.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$destination = Join-Path (Split-Path -Parent $PSScriptRoot) 'models/ocr'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$baseUrl = 'https://modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2'
$models = @(
    @('onnx/PP-OCRv4/det/ch_PP-OCRv4_det_mobile.onnx', 'd2a7720d45a54257208b1e13e36a8479894cb74155a5efe29462512d42f49da9'),
    @('onnx/PP-OCRv4/rec/latin_PP-OCRv3_rec_mobile.onnx', 'e9d7a33667e8aaa702862975186adf2012e3f390cc0f9422865957125f8071cf'),
    @('onnx/PP-OCRv4/cls/ch_ppocr_mobile_v2.0_cls_mobile.onnx', 'e47acedf663230f8863ff1ab0e64dd2d82b838fceb5957146dab185a89d6215c'),
    @('paddle/PP-OCRv4/rec/latin_PP-OCRv3_rec_mobile/latin_dict.txt', '8e6d4e3629788c35c31f7e530287d6147b549bb7a265bd6708bb281134429e2c')
)
$profiles = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../src/PDFStudio.OCR/recognition-models.json') -Encoding UTF8 -Raw | ConvertFrom-Json
foreach ($profile in $profiles) { $models += ,@("onnx/PP-OCRv5/rec/$($profile.File)", $profile.Sha256) }
foreach ($model in $models) {
    $name = Split-Path $model[0] -Leaf
    $target = Join-Path $destination $name
    if ((Test-Path -LiteralPath $target) -and
        (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $model[1]) {
        Write-Host "Verificado: $name"
        continue
    }
    $temp = Join-Path $destination ('.download-' + [guid]::NewGuid().ToString('N'))
    try {
        Invoke-WebRequest -Uri "$baseUrl/$($model[0])" -OutFile $temp -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $model[1]) {
            throw "SHA256 incorreto: $name. O arquivo existente foi preservado."
        }
        Move-Item -LiteralPath $temp -Destination $target -Force
        Write-Host "Baixado e verificado: $name"
    }
    finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    }
}
