using PDFStudio.Analysis;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — a gravação da compressão, em PDF gerado no teste.
/// </summary>
public sealed class S24WriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s24-writer-").FullName;
    private readonly CompressionWriter _writer = new();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario de teste: nao vale derrubar a suite por isso.
        }
    }

    [Fact]
    public void Grava_sem_tocar_no_prefixo_do_original()
    {
        var pdf = CriarPdf(100, 75); // 288 dpi
        var original = File.ReadAllBytes(pdf);
        var saida = Path.Combine(_dir, "comprimido.pdf");

        var resultado = _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Balanced);

        // A regra de ouro do projeto: atualizacao incremental, nunca reescrever.
        var salvo = File.ReadAllBytes(saida);
        Assert.True(salvo.Length > original.Length, "o writer nao anexou nada");
        Assert.True(
            salvo.AsSpan(0, original.Length).SequenceEqual(original),
            "o prefixo do salvo nao e byte-identico ao original");

        Assert.Equal(1, resultado.ImagesResampled);
    }

    [Fact]
    public void Reamostragem_reduz_os_streams_de_imagem()
    {
        var pdf = CriarPdf(100, 75);
        var saida = Path.Combine(_dir, "streams.pdf");

        var resultado = _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Balanced);

        Assert.True(
            resultado.StreamBytesAfter < resultado.StreamBytesBefore,
            $"os streams nao encolheram: {resultado.StreamBytesBefore} -> " +
            $"{resultado.StreamBytesAfter}");
    }

    /// <summary>
    /// O achado que esta sessao precisava medir: comprimir por atualizacao
    /// incremental <b>aumenta</b> o arquivo, porque os bytes antigos do stream
    /// continuam no prefixo. O ganho so vira tamanho de arquivo depois de uma
    /// compactacao (qpdf), que e o passo seguinte da S24.
    /// </summary>
    [Fact]
    public void Arquivo_ainda_cresce_sem_compactacao()
    {
        var pdf = CriarPdf(100, 75);
        var antes = new FileInfo(pdf).Length;
        var saida = Path.Combine(_dir, "cresce.pdf");

        var resultado = _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Balanced);

        Assert.True(
            resultado.FileBytesAfter > antes,
            "esperava-se que o arquivo crescesse: a reamostragem e anexada");

        // E a economia de streams existe, so nao apareceu no disco ainda.
        Assert.True(resultado.StreamBytesSaved > 0);
        Assert.Equal(0.0, resultado.FileReductionRatio);
    }

    [Fact]
    public void Perfil_sem_perda_devolve_arquivo_utilizavel_sem_reamostrar()
    {
        var pdf = CriarPdf(100, 75);
        var antes = new FileInfo(pdf).Length;
        var saida = Path.Combine(_dir, "sem-perda.pdf");

        var resultado = _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Lossless);

        // Nada a comprimir ainda assim produz arquivo: quem chama reabre a
        // saida, e um caminho inexistente derrubaria essa reabertura.
        Assert.True(File.Exists(saida));
        Assert.Equal(0, resultado.ImagesResampled);
        Assert.Equal(antes, resultado.FileBytesAfter);
    }

    /// <summary>
    /// O pedido de troca aponta para um temporario que e apagado. Deixa-lo no
    /// modelo faria um save posterior falhar com "arquivo nao encontrado",
    /// longe da causa.
    /// </summary>
    /// <summary>
    /// A prova de que a compactacao e o que faltava: com ela, o arquivo
    /// finalmente fica MENOR que o original.
    /// </summary>
    [Fact]
    public void Compactacao_transforma_a_economia_de_streams_em_arquivo_menor()
    {
        var pdf = CriarPdf(100, 75); // 288 dpi
        var antes = new FileInfo(pdf).Length;
        var saida = Path.Combine(_dir, "compactado.pdf");

        var resultado = _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Balanced, compact: true);

        Assert.True(resultado.Compacted, $"nao compactou: {resultado.CompactionNote}");
        Assert.Null(resultado.CompactionNote);
        Assert.True(
            resultado.FileBytesAfter < antes,
            $"o arquivo nao encolheu: {antes} -> {resultado.FileBytesAfter}");
        Assert.True(resultado.FileReductionRatio > 0.0);
    }

    /// <summary>
    /// A mesma entrada, sem compactar: o contraste que mostra que o ganho vem
    /// da reescrita, e nao da reamostragem sozinha.
    /// </summary>
    [Fact]
    public void Sem_compactacao_o_arquivo_fica_maior_que_o_compactado()
    {
        var pdf = CriarPdf(100, 75);
        var semCompactar = Path.Combine(_dir, "sem.pdf");
        var comCompactar = Path.Combine(_dir, "com.pdf");
        var paginas = Modelo(pdf).Pages;

        var a = _writer.Write(
            pdf, semCompactar, paginas, CompressionProfile.Balanced, compact: false);
        var b = _writer.Write(
            pdf, comCompactar, paginas, CompressionProfile.Balanced, compact: true);

        Assert.True(
            b.FileBytesAfter < a.FileBytesAfter,
            $"compactar nao ajudou: {a.FileBytesAfter} -> {b.FileBytesAfter}");
    }

    [Fact]
    public void Nao_deixa_pedido_de_troca_no_modelo()
    {
        var pdf = CriarPdf(100, 75);
        var paginas = Modelo(pdf).Pages;
        var saida = Path.Combine(_dir, "limpo.pdf");

        _writer.Write(pdf, saida, paginas, CompressionProfile.Balanced);

        Assert.All(
            paginas.SelectMany(p => p.ImageObjects),
            img => Assert.Null(img.Replacement));
    }

    // ------------------------------------------------------------------ apoio

    private static PdfDocumentModel Modelo(string pdfPath) =>
        new PdfAnalyzer().Analyze(pdfPath);

    private string CriarPdf(int larguraCaixa, int alturaCaixa)
    {
        const int amostrasW = 400;
        const int amostrasH = 300;

        var jpeg = SyntheticPdf.MakeJpeg(amostrasW, amostrasH);
        var conteudo = $"q {larguraCaixa} 0 0 {alturaCaixa} 20 30 cm /Im1 Do Q";
        var bytes = SyntheticPdf.BuildWithImageAndText(
            jpeg,
            SyntheticPdf.JpegDict(amostrasW, amostrasH),
            conteudo);

        var caminho = Path.Combine(_dir, $"w-{larguraCaixa}x{alturaCaixa}.pdf");
        File.WriteAllBytes(caminho, bytes);
        return caminho;
    }
}
