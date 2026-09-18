using PDFStudio.Compression;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — o relatório do resultado <b>medido</b>: o que a tela diz depois de
/// gravar, com o número que vale.
/// </summary>
/// <remarks>
/// <b>O caso que esta classe existe para cobrir é o arquivo que cresce.</b> Sem
/// compactação a atualização incremental deixa o arquivo maior; um relatório
/// que só sabe dizer "reduzido" transformaria o comportamento normal do
/// programa numa aparência de defeito.
/// </remarks>
public sealed class S24ReportTests
{
    [Fact]
    public void Relatorio_mostra_os_dois_tamanhos_e_a_reducao()
    {
        var texto = Resultado(45L * 1024 * 1024, 6501171).ToDisplayText();

        Assert.Contains("45,0 MB → 6,2 MB  (\u221286 %)", texto);
    }

    [Fact]
    public void Relatorio_de_arquivo_que_cresceu_diz_que_cresceu()
    {
        // O caso normal quando não houve compactação: 1000 -> 1200.
        var texto = Resultado(1000, 1200).ToDisplayText();

        Assert.Contains("o arquivo cresceu", texto);
        Assert.DoesNotContain("\u2212", texto);
    }

    /// <summary>
    /// Tamanho igual não é crescimento: é economia de zero. A fronteira é
    /// <c>&lt; 0</c> e este é o caso logo dentro dela.
    /// </summary>
    [Fact]
    public void Relatorio_de_arquivo_que_nao_mudou_nao_diz_que_cresceu()
    {
        var texto = Resultado(1000, 1000).ToDisplayText();

        Assert.Contains("(0 %)", texto);
        Assert.DoesNotContain("cresceu", texto);
    }

    [Fact]
    public void Relatorio_diz_quantas_imagens_foram_reamostradas()
    {
        Assert.Contains("3 imagem(ns) reamostrada(s)", Resultado(1000, 500, reamostradas: 3).ToDisplayText());

        // Controle positivo do outro lado: sem reamostragem, o texto explica de
        // onde veio o ganho em vez de dizer "0 imagem(ns)".
        var semNenhuma = Resultado(1000, 500).ToDisplayText();
        Assert.Contains("Nenhuma imagem foi reamostrada", semNenhuma);
        Assert.DoesNotContain("0 imagem(ns)", semNenhuma);
    }

    [Fact]
    public void Relatorio_lista_as_duplicatas_removidas()
    {
        var comDuplicatas = Resultado(1000, 500, duplicatas: 2).ToDisplayText();
        Assert.Contains("2 imagem(ns) duplicada(s) removida(s)", comDuplicatas);

        // Controle: sem duplicata, a linha não aparece.
        Assert.DoesNotContain("duplicada", Resultado(1000, 500).ToDisplayText());
    }

    [Fact]
    public void Relatorio_mostra_o_motivo_de_nao_ter_compactado()
    {
        var comNota = Resultado(1000, 1200, nota: "o qpdf não está instalado.").ToDisplayText();
        Assert.Contains("o qpdf não está instalado.", comNota);

        Assert.DoesNotContain("qpdf", Resultado(1000, 1200).ToDisplayText());
    }

    [Fact]
    public void Relatorio_lista_o_que_ficou_de_fora()
    {
        var comPuladas = Resultado(
            1000, 500,
            puladas: [("p0/i7", "não foi possível ler os pixels.")]).ToDisplayText();

        Assert.Contains("1 imagem(ns) ficaram de fora:", comPuladas);
        Assert.Contains("p0/i7: não foi possível ler os pixels.", comPuladas);

        // Controle: sem imagem pulada, o bloco não aparece.
        Assert.DoesNotContain("ficaram de fora", Resultado(1000, 500).ToDisplayText());
    }

    [Fact]
    public void Relatorio_diz_onde_gravou()
    {
        var texto = Resultado(1000, 500).ToDisplayText();

        Assert.Contains(@"Gravado em C:\saida\doc-comprimido.pdf", texto);
    }

    // ------------------------------------------------------ aviso de degradacao

    /// <summary>
    /// Só o perfil que degrada exige confirmação, e é a tela de compressão que
    /// depende disso: a marcação "entendo que piora a qualidade" só faz sentido
    /// se o aviso valer exatamente para o perfil que degrada.
    /// </summary>
    /// <remarks>
    /// O controle positivo está em cada linha: sem os casos que <b>não</b>
    /// avisam, um <c>ExigeAviso</c> que devolvesse <c>true</c> para tudo
    /// passaria — e a caixa de confirmação apareceria até no perfil sem perda.
    /// </remarks>
    [Theory]
    [InlineData(CompressionProfile.Lossless, false)]
    [InlineData(CompressionProfile.HighQuality, false)]
    [InlineData(CompressionProfile.Balanced, false)]
    [InlineData(CompressionProfile.Compact, false)]
    [InlineData(CompressionProfile.Extreme, true)]
    public void So_o_perfil_que_degrada_exige_confirmacao(CompressionProfile perfil, bool esperado)
    {
        Assert.Equal(esperado, perfil.ExigeAviso());
    }

    // ------------------------------------------------------------ nome da saida

    [Fact]
    public void A_saida_fica_ao_lado_do_original_com_o_sufixo()
    {
        Assert.Equal(
            @"C:\docs\relatorio-comprimido.pdf",
            CompressionOutput.SugerirCaminho(@"C:\docs\relatorio.pdf"));
    }

    /// <summary>
    /// A propriedade que sustenta a classe: o nome sugerido <b>não</b> é o do
    /// original. Aceitar o "Salvar como" sem editar nada tem de gravar num
    /// arquivo novo, e não sobrescrever a origem.
    /// </summary>
    [Fact]
    public void O_nome_sugerido_nunca_e_o_do_original()
    {
        const string origem = @"C:\docs\relatorio.pdf";

        var sugerido = CompressionOutput.SugerirCaminho(origem);

        Assert.NotEqual(origem, sugerido);
        Assert.StartsWith(@"C:\docs\", sugerido);
    }

    [Fact]
    public void O_sufixo_da_compressao_e_o_mesmo_do_lote()
    {
        // Prende os dois: se um mudar sozinho, este teste cai. Sem ele, o mesmo
        // PDF comprimido pela tela e em lote sairia com dois nomes diferentes.
        Assert.Equal(
            CompressionOutput.Sufixo,
            PDFStudio.Batch.BatchCatalog.SufixoDe(PDFStudio.Batch.BatchOperation.Comprimir));
    }

    // ------------------------------------------------------------------ apoio

    private static CompressionResult Resultado(
        long antes,
        long depois,
        int reamostradas = 0,
        int duplicatas = 0,
        string? nota = null,
        (string, string)[]? puladas = null) =>
        new(
            CompressionProfile.Balanced,
            @"C:\saida\doc-comprimido.pdf",
            antes,
            depois,
            StreamBytesBefore: 0,
            StreamBytesAfter: 0,
            ImagesResampled: reamostradas,
            Skipped: puladas ?? [],
            Compacted: nota is null,
            CompactionNote: nota,
            DuplicatesRemoved: duplicatas,
            DuplicateBytesSaved: 0);
}
