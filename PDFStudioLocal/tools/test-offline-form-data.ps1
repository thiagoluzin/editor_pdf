# Run in a child scope so shared fixtures keep their original variable names.
$client = 'Lia, "Norte"'
$second = 'João da Silva'
$item = '東京'
$forms = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='form_add_field';args=@{doc=1;type='text';name='Cliente';page=1;rect=@(45,200,245,226)}}
    @{tool='form_add_field';args=@{doc=1;type='text';name='Produto';page=1;rect=@(45,150,245,176)}}
    @{tool='doc_save';args=@{doc=1;path='cliente-em-branco.pdf'}}
    @{tool='form_fill';args=@{doc=1;values=@{Cliente=$client;Produto=$item}}}
    @{tool='doc_save';args=@{doc=1;path='primeiro-cliente.pdf'}}
    @{tool='doc_export_data';args=@{doc=1;what='fields';path='ficha.csv'}}
    @{tool='doc_export_data';args=@{doc=1;what='fields';path='ficha.xml'}}
    @{tool='doc_export_data';args=@{doc=1;what='fields';path='ficha.txt'}}
    @{tool='form_fill';args=@{doc=1;values=@{Cliente=$second;Produto='A4'}}}
    @{tool='doc_export_data';args=@{doc=1;what='fields';path='segundo-cliente.xfdf'}}
    @{tool='form_merge_data';args=@{paths=@('primeiro-cliente.pdf','segundo-cliente.xfdf');path='dois-clientes.csv'}}
)
foreach ($extension in 'csv','xml','txt') {
    $reread = Run-Steps @(
        @{tool='doc_open';args=@{path='cliente-em-branco.pdf'}}
        @{tool='doc_import_data';args=@{doc=1;path="ficha.$extension"}}
        @{tool='doc_save';args=@{doc=1;path="cliente-de-$extension.pdf"}}
        @{tool='doc_open';args=@{path="cliente-de-$extension.pdf"}}
        @{tool='form_fields';args=@{doc=2}}
    )
    $fields = $reread[-1].result[0].fields
    if (($fields | Where-Object name -ceq Cliente).value -cne $client -or
        ($fields | Where-Object name -ceq Produto).value -cne $item) { throw "Dados divergentes após exportar e importar $extension." }
}
$rows = @(Import-Csv -LiteralPath (Join-Path $Folder 'dois-clientes.csv') -Encoding UTF8)
if ($rows.Count -ne 2 -or $rows[0].Cliente -cne $client -or $rows[0].Produto -cne $item -or
    $rows[1].Cliente -cne $second -or $rows[1].Produto -cne 'A4') { throw 'A planilha consolidada perdeu uma linha, coluna ou valor.' }
'Respostas exportadas e reimportadas em XML, CSV e TXT. Um PDF e um XFDF foram consolidados em duas linhas com acentos, ideogramas, aspas e vírgulas.'
