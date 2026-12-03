$previousRoaming = $env:APPDATA
$previousLocal = $env:LOCALAPPDATA
try {
    $env:APPDATA = [IO.Directory]::CreateDirectory((Join-Path $Folder 'preferencias-assinaturas')).FullName
    $env:LOCALAPPDATA = [IO.Directory]::CreateDirectory((Join-Path $Folder 'cache-assinaturas')).FullName
    $originalHash = (Get-FileHash -LiteralPath (Join-Path $Folder 'contrato-protegido.pdf')).Hash
    $certification = Run-Steps @(
        @{tool='sign_id_create';args=@{name='Identidade de ensaio';password='QA-local-2026';path='identidade-qa.p12';key='p256'}}
        @{tool='doc_open';args=@{path='contrato-protegido.pdf';password='edicao-qa'}}
        @{tool='sign_document';args=@{doc=1;id='identidade-qa.p12';password='QA-local-2026';out='contrato-certificado.pdf';certify='form_fill';reason='Conferido'}}
        @{tool='doc_close';args=@{doc=1}}
        @{tool='doc_open';args=@{path='contrato-certificado.pdf';password='leitura-qa'}}
        @{tool='doc_info';args=@{doc=2}}
        @{tool='sign_list';args=@{doc=2}}
        @{tool='sign_trust';args=@{paths=@('identidade-qa.p12');password='QA-local-2026'}}
        @{tool='sign_list';args=@{doc=2}}
    )
    $security = $certification[5].result[0].security
    $before = $certification[6].result[0].signatures[0]
    $trusted = $certification[7].result[0].trusted
    $after = $certification[8].result[0].signatures[0]
    if (!$security.protected -or $security.method -ne 'AES, 256-bit' -or $security.opened_as_owner -or $security.copy -or
        $before.status -ne 'unknown' -or $before.certify -ne 2 -or $before.signer -cne 'Identidade de ensaio' -or
        $null -ne $before.rect -or $before.reason -cne 'Conferido' -or $before.modification -ne 'none' -or
        $after.status -ne 'valid' -or $trusted.sha256 -notcontains $before.certificate.sha256 -or
        (Get-FileHash -LiteralPath (Join-Path $Folder 'contrato-protegido.pdf')).Hash -ne $originalHash) {
        throw 'A certificação, a proteção da cópia ou a confiança na identidade diferiu do esperado.'
    }
    'Assinatura invisível em cópia AES-256 e confiança verificada pelo certificado público do signatário'
    $signedForm = Run-Steps @(
        @{tool='doc_open';args=@{path='com-eventos.pdf'}}
        @{tool='sign_document';args=@{doc=1;id='identidade-qa.p12';password='QA-local-2026';out='ficha-certificada.pdf';certify='form_fill'}}
        @{tool='form_fill';args=@{doc=1;values=@{Unidades='4'}}}
        @{tool='doc_save';args=@{doc=1}}
        @{tool='doc_close';args=@{doc=1}}
        @{tool='doc_open';args=@{path='ficha-certificada.pdf'}}
        @{tool='sign_list';args=@{doc=2}}
        @{tool='form_fields';args=@{doc=2}}
    )
    $approval = $signedForm[6].result[0].signatures[0]
    $fields = $signedForm[7].result[0].fields
    if (!$approval.signed -or $approval.certify -ne 2 -or $approval.modification -ne 'allowed' -or
        $approval.changes -notcontains 'form fill' -or ($fields | Where-Object name -eq 'Duplo').value -cne '8') {
        throw 'O preenchimento autorizado não foi identificado na revisão certificada.'
    }
    'Preenchimento e cálculo reconhecidos como alteração permitida depois da certificação'
} finally {
    $env:APPDATA = $previousRoaming
    $env:LOCALAPPDATA = $previousLocal
}
