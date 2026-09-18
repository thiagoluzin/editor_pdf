using PDFStudio.Analysis;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — o preview do diálogo de compressão: a formatação, o texto de cada
/// perfil, a estimativa e o medidor de streams.
/// </summary>
/// <remarks>
/// <b>Por que esta classe existe separada das outras quatro da S24.</b> As
/// outras medem o motor que <i>comprime</i>; esta mede o que o usuário <i>lê
/// antes de decidir</i>. São coisas diferentes e falham de formas diferentes:
/// uma compressão errada estraga o arquivo, um preview errado estraga a
/// decisão — e a segunda não aparece em nenhum arquivo, só na confiança.
/// </remarks>
public sealed class S24PreviewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s24-preview-").FullName;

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

    // ------------------------------------------------------------ formatacao

    [Fact]
    public void Bytes_pequenos_ficam_em_bytes()
    {
        Assert.Equal("900 B", CompressionSizes.Formatar(900));
        Assert.Equal("0 B", CompressionSizes.Formatar(0));

        // Controle positivo: 1024 é a fronteira e já é quilobyte.
        Assert.Equal("1,0 KB", CompressionSizes.Formatar(1024));
    }

    /// <summary>
    /// A base é 1024 porque é a do Explorer: o mesmo arquivo tem de aparecer
    /// com o mesmo número nas duas janelas. Com base 1000, 4096 bytes viraria
    /// "4,1 KB" — e a diferença seria lida como defeito da compressão.
    /// </summary>
    [Fact]
    public void A_base_e_1024_e_nao_1000()
    {
        Assert.Equal("4,0 KB", CompressionSizes.Formatar(4096));
        Assert.Equal("45,0 MB", CompressionSizes.Formatar(45L * 1024 * 1024));
    }

    [Fact]
    public void Tamanhos_em_megabyte_e_gigabyte()
    {
        Assert.Equal("812,0 KB", CompressionSizes.Formatar(812L * 1024));
        Assert.Equal("2,0 GB", CompressionSizes.Formatar(2L * 1024 * 1024 * 1024));
    }

    /// <summary>
    /// O sinal de menos é o tipográfico (U+2212). O hífen fica curto ao lado de
    /// um número grande, e é justamente o número que o usuário está lendo.
    /// </summary>
    [Fact]
    public void Reducao_sai_com_sinal_tipografico_e_zero_sem_sinal()
    {
        Assert.Equal("\u221286 %", CompressionSizes.FormatarReducao(0.86));
        Assert.Equal("0 %", CompressionSizes.FormatarReducao(0.0));
    }

    [Fact]
    public void Reducao_negativa_nao_vira_desconto()
    {
        // Arquivo que CRESCEU não tem "redução negativa": tem zero.
        Assert.Equal("0 %", CompressionSizes.FormatarReducao(-0.5));
    }

    // -------------------------------------------------------------- uma linha

    [Fact]
    public void Sem_estimativa_o_texto_nao_inventa_numero()
    {
        var linha = new ProfilePreview(CompressionProfile.Balanced, 1000, null, 0, []);

        var texto = linha.ToDisplayText();

        Assert.Contains("→ ?", texto);
        Assert.Contains("não foi possível estimar", texto);
        // Controle positivo: com estimativa, o texto traz o número.
        var comEstimativa = new ProfilePreview(CompressionProfile.Balanced, 1000, 500, 1, []);
        Assert.DoesNotContain("?", comEstimativa.ToDisplayText());
    }

    /// <summary>
    /// Perfil sem perda estima o mesmo tamanho do original, porque o ganho dele
    /// é a compactação estrutural — que só se mede ao gravar. Mostrar
    /// "45,0 MB → 45,0 MB" sem dizer isso faria o usuário concluir que o perfil
    /// não serve para nada, quando é ele que costuma dar o maior ganho.
    /// </summary>
    [Fact]
    public void Perfil_que_nao_mexe_em_imagem_explica_de_onde_vem_a_reducao()
    {
        var original = 45L * 1024 * 1024;
        var linha = new ProfilePreview(CompressionProfile.Lossless, original, original, 0, []);

        var texto = linha.ToDisplayText();

        Assert.Contains("45,0 MB → 45,0 MB", texto);
        Assert.Contains("sem ganho em imagem", texto);
        Assert.Contains("compactação estrutural", texto);
    }

    [Fact]
    public void Com_ganho_em_imagem_o_texto_mostra_antes_depois_e_porcentagem()
    {
        // 45 MB -> 6,2 MB: o exemplo do DoD da S24, palavra por palavra.
        var linha = new ProfilePreview(
            CompressionProfile.Balanced, 45L * 1024 * 1024, 6501171, 4, []);

        Assert.Equal(
            "45,0 MB → 6,2 MB  (\u221286 %) · 4 imagem(ns) reamostrada(s)",
            linha.ToDisplayText());
    }

    [Fact]
    public void SavedBytes_e_a_diferenca_entre_antes_e_depois()
    {
        var linha = new ProfilePreview(CompressionProfile.Balanced, 1000, 250, 1, []);

        Assert.Equal(750L, linha.SavedBytes);
    }

    /// <summary>
    /// Sem tamanho de origem não existe fração — e não existe "NaN %" na tela.
    /// </summary>
    [Fact]
    public void Sem_tamanho_de_origem_nao_ha_fracao()
    {
        var linha = new ProfilePreview(CompressionProfile.Balanced, 0, 0, 0, []);

        Assert.Null(linha.SavedFraction);
        Assert.Equal("0 B", CompressionSizes.Formatar(linha.OriginalBytes));
    }

    // ------------------------------------------------------------ estimativa

    [Fact]
    public void Build_devolve_uma_linha_por_perfil_na_ordem_do_enum()
    {
        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 1000, null, AnalisadorQueIgnora());

        Assert.Equal(
            Enum.GetValues<CompressionProfile>().ToList(),
            preview.Profiles.Select(p => p.Profile).ToList());
        Assert.Equal(1000L, preview.OriginalBytes);
    }

    /// <summary>
    /// Sem o mapa de tamanhos não há estimativa — e é <b>isto</b> que acontece
    /// com o analisador de produção, que nunca preenche <c>StreamBytes</c>.
    /// </summary>
    [Fact]
    public void Sem_os_tamanhos_nao_ha_estimativa()
    {
        var decisoes = new[] { Decisao("p0/i0", streamBytes: null, reamostra: true) };
        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000, null, AnalisadorFixo(decisoes));

        Assert.All(preview.Profiles, p => Assert.Null(p.EstimatedBytes));

        // Controle positivo: com o mapa, a estimativa aparece.
        var comMapa = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000,
            new Dictionary<string, long> { ["p0/i0"] = 100_000 },
            AnalisadorFixo(decisoes));
        Assert.All(comMapa.Profiles, p => Assert.NotNull(p.EstimatedBytes));
    }

    [Fact]
    public void Com_os_tamanhos_a_estimativa_desconta_o_que_a_imagem_vai_perder()
    {
        // 1000x1000 -> 100x100 é 1% da área: 100 000 bytes viram 1 000.
        // 500 000 - 100 000 + 1 000 = 401 000.
        var decisoes = new[] { Decisao("p0/i0", streamBytes: null, reamostra: true) };

        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000,
            new Dictionary<string, long> { ["p0/i0"] = 100_000 },
            AnalisadorFixo(decisoes));

        Assert.All(preview.Profiles, p => Assert.Equal(401_000L, p.EstimatedBytes));
    }

    /// <summary>
    /// O mapa não passa por cima de quem já mediu. O analisador de produção não
    /// mede, mas trocar uma medida direta por uma aproximada seria trocar o
    /// certo pelo duvidoso.
    /// </summary>
    [Fact]
    public void O_tamanho_do_analisador_nao_e_sobrescrito_pelo_mapa()
    {
        // O analisador já sabe: 999 bytes (1000x1000 -> 100x100 dá 10).
        // 500 000 - 999 + 10 = 499 011.
        var decisoes = new[] { Decisao("p0/i0", streamBytes: 999, reamostra: true) };

        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000,
            new Dictionary<string, long> { ["p0/i0"] = 100_000 },
            AnalisadorFixo(decisoes));

        Assert.All(preview.Profiles, p => Assert.Equal(499_011L, p.EstimatedBytes));
    }

    [Fact]
    public void Perfil_sem_ganho_em_imagem_nao_desconta_nada()
    {
        var decisoes = new[] { Decisao("p0/i0", streamBytes: 4_000, reamostra: false) };

        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000,
            new Dictionary<string, long> { ["p0/i0"] = 4_000 },
            AnalisadorFixo(decisoes));

        // Nada é reamostrado: o arquivo estimado é o original.
        Assert.All(preview.Profiles, p => Assert.Equal(500_000L, p.EstimatedBytes));
        Assert.All(preview.Profiles, p => Assert.False(p.TemGanhoEmImagem));
        Assert.All(preview.Profiles, p => Assert.Contains("sem ganho em imagem", p.ToDisplayText()));
    }

    /// <summary>
    /// Mapa parcial erra para menos, e é o lado certo de errar: a imagem que não
    /// foi medida continua contando como "resto do documento", então a economia
    /// sai subestimada. Um preview otimista prometeria redução que não vem.
    /// </summary>
    [Fact]
    public void Mapa_parcial_estima_para_menos()
    {
        var decisoes = new[]
        {
            Decisao("p0/i0", streamBytes: null, reamostra: true),
            Decisao("p0/i1", streamBytes: null, reamostra: true),
        };

        var parcial = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000,
            new Dictionary<string, long> { ["p0/i0"] = 100_000 },
            AnalisadorFixo(decisoes));

        var completo = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000,
            new Dictionary<string, long> { ["p0/i0"] = 100_000, ["p0/i1"] = 100_000 },
            AnalisadorFixo(decisoes));

        var linhaParcial = parcial.Profiles[0];
        var linhaCompleta = completo.Profiles[0];

        Assert.True(linhaParcial.EstimatedBytes > linhaCompleta.EstimatedBytes,
            $"parcial ({linhaParcial.EstimatedBytes}) deve estimar MAIS que completo " +
            $"({linhaCompleta.EstimatedBytes}) — o não medido continua pesando");
        Assert.True(linhaCompleta.EstimatedBytes < 500_000L);
    }

    [Fact]
    public void Tamanho_de_origem_zero_nao_estima()
    {
        var decisoes = new[] { Decisao("p0/i0", streamBytes: null, reamostra: true) };

        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 0,
            new Dictionary<string, long> { ["p0/i0"] = 100_000 },
            AnalisadorFixo(decisoes));

        Assert.All(preview.Profiles, p => Assert.Null(p.EstimatedBytes));
    }

    /// <summary>
    /// Mapa que não casa com o documento pode somar mais stream do que o
    /// arquivo tem. Sem o piso em zero a tela mostraria "10 B → -98990 B", que é
    /// pior do que não estimar.
    /// </summary>
    [Fact]
    public void Estimativa_nunca_e_negativa()
    {
        var decisoes = new[] { Decisao("p0/i0", streamBytes: null, reamostra: true) };

        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 10,
            new Dictionary<string, long> { ["p0/i0"] = 100_000 },
            AnalisadorFixo(decisoes));

        Assert.All(preview.Profiles, p => Assert.Equal(0L, p.EstimatedBytes));
        Assert.All(preview.Profiles, p => Assert.Contains("→ 0 B", p.ToDisplayText()));
    }

    // -------------------------------------------------------------- a tabela

    [Fact]
    public void A_tabela_lista_o_tamanho_atual_os_cinco_perfis_e_a_ressalva()
    {
        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000, null, AnalisadorQueIgnora());

        var linhas = preview.ToDisplayText()
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        // 1 do tamanho atual + 5 perfis + 1 da ressalva.
        Assert.Equal(7, linhas.Length);
        Assert.Contains("Tamanho atual: 488,3 KB", linhas[0]);
        Assert.Contains(CompressionPreview.Ressalva, linhas);
    }

    [Fact]
    public void For_devolve_a_linha_do_perfil()
    {
        var preview = CompressionPreviewer.Build(
            [PaginaSemImagem()], 500_000, null, AnalisadorQueIgnora());

        Assert.NotNull(preview.For(CompressionProfile.Extreme));
        Assert.Equal(CompressionProfile.Compact, preview.For(CompressionProfile.Compact)!.Profile);

        // Perfil fora da lista não inventa linha.
        var vazio = new CompressionPreview(500_000, []);
        Assert.Null(vazio.For(CompressionProfile.Balanced));
    }

    // --------------------------------------------------------------- medidor

    /// <summary>
    /// O medidor é o que faz o preview funcionar: sem ele o texto cairia sempre
    /// em "não foi possível estimar". A medida tem de ser a do <b>stream</b>
    /// (comprimido), e não a dos pixels crus — é a mesma conta que a gravação
    /// usa para dizer quanto economizou.
    /// </summary>
    [Fact]
    public void Medidor_le_o_tamanho_do_stream_de_imagem()
    {
        const int amostrasW = 400;
        const int amostrasH = 300;

        var pdf = CriarPdfComImagem(amostrasW, amostrasH);
        var modelo = new PdfAnalyzer().Analyze(pdf);
        var tamanhoDoArquivo = new FileInfo(pdf).Length;

        var mapa = new PdfImageStreamSizer().Medir(pdf, modelo.Pages);

        var (id, bytes) = Assert.Single(mapa);
        Assert.Equal("p0/i0", id);
        Assert.True(bytes > 0, "o tamanho do stream não foi medido");

        // Controle: é o stream COMPRIMIDO. Os pixels crus de um RGB 400x300
        // pesariam 360 000 bytes, e um stream não pode ser maior que o arquivo
        // que o contém.
        Assert.True(bytes < (long)amostrasW * amostrasH * 3,
            $"{bytes} bytes parece pixel cru, não stream comprimido");
        Assert.True(bytes < tamanhoDoArquivo,
            $"o stream ({bytes}) não pode ser maior que o arquivo ({tamanhoDoArquivo})");
    }

    /// <summary>
    /// Documento sem imagem não abre o arquivo — e por isso não tropeça num PDF
    /// criptografado, que é justamente o caso em que o modelo vem sem páginas.
    /// </summary>
    [Fact]
    public void Documento_sem_imagem_nao_abre_o_arquivo()
    {
        var mapa = new PdfImageStreamSizer()
            .Medir(Path.Combine(_dir, "nao-existe.pdf"), [PaginaSemImagem()]);

        Assert.Empty(mapa);
    }

    // ------------------------------------------------------------------ apoio

    private string CriarPdfComImagem(int amostrasW, int amostrasH)
    {
        var jpeg = SyntheticPdf.MakeJpeg(amostrasW, amostrasH);
        var bytes = SyntheticPdf.BuildWithImageAndText(
            jpeg,
            SyntheticPdf.JpegDict(amostrasW, amostrasH),
            "q 100 0 0 75 20 30 cm /Im1 Do Q");

        var caminho = Path.Combine(_dir, "com-imagem.pdf");
        File.WriteAllBytes(caminho, bytes);
        return caminho;
    }

    private static PageModel PaginaSemImagem() => new() { PageIndex = 0 };

    /// <summary>
    /// Uma decisão com dimensões controladas: 1000x1000 reduzida a 100x100 é
    /// 1% da área, então a conta da estimativa é conferível de cabeça.
    /// </summary>
    private static ImageCompressionDecision Decisao(
        string id,
        long? streamBytes,
        bool reamostra) =>
        new(
            Id: id,
            PageIndex: 0,
            WidthInSamples: 1000,
            HeightInSamples: 1000,
            EffectiveDpi: 600,
            BitsPerComponent: 8,
            ColorSpace: "DeviceRGB",
            Filters: ["DCTDecode"],
            IsImageMask: false,
            StreamBytes: streamBytes,
            NeedsResample: reamostra,
            TargetDpi: reamostra ? 200 : null,
            TargetWidth: reamostra ? 100 : null,
            TargetHeight: reamostra ? 100 : null,
            Codec: reamostra ? ImageCodecKind.Jpeg : ImageCodecKind.Keep,
            Reason: "fixture");

    /// <summary>Analisador que devolve o mesmo plano para qualquer perfil.</summary>
    private static ICompressionAnalyzer AnalisadorFixo(ImageCompressionDecision[] decisoes) =>
        new AnalisadorFalso(perfil => new CompressionPlan(perfil, decisoes, [], []));

    private static ICompressionAnalyzer AnalisadorQueIgnora() =>
        new AnalisadorFalso(perfil => new CompressionPlan(perfil, [], [], []));

    private sealed class AnalisadorFalso : ICompressionAnalyzer
    {
        private readonly Func<CompressionProfile, CompressionPlan> _plano;

        public AnalisadorFalso(Func<CompressionProfile, CompressionPlan> plano) => _plano = plano;

        public CompressionPlan Analyze(IReadOnlyList<PageModel> pages, CompressionProfile profile) =>
            _plano(profile);
    }
}
