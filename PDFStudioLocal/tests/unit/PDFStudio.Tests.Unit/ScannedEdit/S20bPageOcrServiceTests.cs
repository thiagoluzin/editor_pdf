using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.ScannedEdit;
using Xunit;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// T3 da S20b — o servico de OCR da pagina: recusas ANTES do gasto, um render
/// so na grade da imagem, camada pesquisavel e plano na resposta.
/// </summary>
/// <remarks>
/// <b>Sem janela.</b> O render entra por delegado (em producao e o
/// <c>IPdfDocument.RenderPage</c> do documento aberto) e o motor e um falso
/// que registra o que recebeu — e o que o teste asserta, nao o que ele
/// supõe. A regra da casa: decisao no motor, tela so liga e notifica.
/// </remarks>
public sealed class S20bPageOcrServiceTests
{
    // A pagina padrao do S20Support: 600x800 px sobre 300x400 pt => escala 2.0
    // (144 dpi), render esperado de 600x800 px — exatamente a grade da imagem.
    private static PageModel Pagina(int rotacao = 0, bool comImagem = true) =>
        new()
        {
            PageIndex = 0,
            WidthPt = S20Support.LarguraPaginaPt,
            HeightPt = S20Support.AlturaPaginaPt,
            Rotation = rotacao,
            ImageObjects = comImagem ? [S20Support.Imagem()] : [],
        };

    /// <summary>
    /// O render falso devolve um bitmap <b>do tamanho que a pagina manda</b>:
    /// o teste que a recusa de grade acontece sem render nenhum e que o teste
    /// feliz roda com o bitmap do tamanho esperado (o mesmo do motor real).
    /// </summary>
    private static PageOcrService.RenderDelegate RenderRegistro(
        List<(double Escala, int Largura, int Altura)>? log = null,
        int? larguraForcada = null,
        int? alturaForcada = null)
    {
        return (escala, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var largura = larguraForcada ?? (int)Math.Round(S20Support.LarguraPaginaPt * escala);
            var altura = alturaForcada ?? (int)Math.Round(S20Support.AlturaPaginaPt * escala);
            log?.Add((escala, largura, altura));
            return new SkiaSharp.SKBitmap(largura, altura);
        };
    }

    private static PageOcrOutcome Rodar(
        PageModel pagina,
        FakeEngine motor,
        PageOcrService.RenderDelegate render,
        PageClassification? classificacao = null) =>
        new PageOcrService(motor).Executar(
            pagina,
            classificacao ?? S20Support.Classificacao(PageKind.Scanned),
            render);

    /// <summary>O motor falso com uma linha reconhecida (pagina "lida").</summary>
    private static FakeEngine MotorComLinha() =>
        new(pagina: S20Support.Pagina(
            S20Support.Linha("p0/o0", "Valor total", (60, 100, 300, 34), 126)));

    [Fact]
    public void Pagina_Scanned_ComGradeCerta_Executa_UmRenderSo()
    {
        var renders = new List<(double Escala, int Largura, int Altura)>();
        var motor = MotorComLinha();

        var resultado = Rodar(Pagina(), motor, RenderRegistro(renders));

        Assert.True(resultado.Ok, resultado.Motivo);
        // A escala manda: amostras / larguraPt = 600/300 = 2.0 (144 dpi).
        var render = Assert.Single(renders);
        // O bitmap reconhecido e o QUE O RENDER DEVOLVEU — nao um segundo.
        var chamada = Assert.Single(motor.Chamadas);
        Assert.Equal(2.0, render.Escala, 9);
        Assert.Equal(S20Support.Largura, render.Largura);
        Assert.Equal(S20Support.Altura, render.Altura);
        Assert.Equal(S20Support.Largura, chamada.Largura);
        Assert.Equal(S20Support.Altura, chamada.Altura);
    }

    [Fact]
    public void Sem_Classificacao_Recusa_Antes_Do_Render()
    {
        var renders = new List<(double Escala, int Largura, int Altura)>();
        var motor = new FakeEngine();

        var resultado = new PageOcrService(motor).Executar(
            Pagina(), classificacao: null, render: RenderRegistro(renders));

        Assert.False(resultado.Ok);
        Assert.Contains("classificacao", resultado.Motivo);
        Assert.Empty(renders); // a aritmetica recusou antes do gasto.
        Assert.Empty(motor.Chamadas);
    }

    [Fact]
    public void Sem_Imagem_Aproveitavel_Recusa_Com_O_Motivo_Do_Raster()
    {
        var renders = new List<(double Escala, int Largura, int Altura)>();
        var motor = new FakeEngine();

        var resultado = Rodar(Pagina(comImagem: false), motor, RenderRegistro(renders));

        Assert.False(resultado.Ok);
        Assert.Contains("imagem", resultado.Motivo);
        Assert.Empty(renders);
    }

    [Fact]
    public void Grade_Que_Nao_Fecha_Recusa_Antes_Do_Render()
    {
        // Imagem de 640 de largura numa pagina de 300 pt: a escala da largura
        // produz 640x853 contra a grade 640x800 — fecha em largura e estoura em
        // altura (a mesma armadilha do scan de paginas em pe).
        var imagemTorta = S20Support.Imagem(largura: 640, altura: 800);
        var pagina = new PageModel
        {
            PageIndex = 0,
            WidthPt = S20Support.LarguraPaginaPt,
            HeightPt = S20Support.AlturaPaginaPt,
            ImageObjects = [imagemTorta],
        };
        var renders = new List<(double Escala, int Largura, int Altura)>();
        var motor = new FakeEngine();

        var resultado = Rodar(pagina, motor, RenderRegistro(renders));

        Assert.False(resultado.Ok);
        Assert.Contains("grade", resultado.Motivo);
        Assert.Contains("640x800", resultado.Motivo); // as duas pontas na mensagem.
        Assert.Empty(renders);
    }

    [Fact]
    public void Ocr_Vazio_Recusa_Com_O_Numero_Do_Dpi()
    {
        var motor = new FakeEngine(vazio: true);

        var resultado = Rodar(Pagina(), motor, RenderRegistro());

        Assert.False(resultado.Ok);
        Assert.Contains("nao reconheceu texto nenhum", resultado.Motivo);
        Assert.Contains("144 dpi", resultado.Motivo);
    }

    [Fact]
    public void Sucesso_Traz_Plano_Camada_E_Confianca_No_Motivo()
    {
        var linha = S20Support.Linha("p0/o0", "Valor total", (60, 100, 300, 34), 126);
        var motor = new FakeEngine(pagina: S20Support.Pagina(linha));

        var resultado = Rodar(Pagina(), motor, RenderRegistro());

        Assert.True(resultado.Ok, resultado.Motivo);
        // O plano vem do planejador de verdade — a regra de editabilidade nao
        // foi copiada para o servico.
        Assert.NotNull(resultado.Plano);
        Assert.True(resultado.Plano!.SupportsRegionEditing);
        Assert.Single(resultado.Plano.Regions);
        // A camada e convertida para pontos: X da linha = 60 px * (300/600) = 30 pt.
        Assert.NotNull(resultado.Camada);
        var pontos = Assert.Single(resultado.Camada!.Lines);
        Assert.Equal(30.0, pontos.X, 6);
        Assert.Equal("Valor total", pontos.Text);
        // O motivo e o que a barra de status mostra: tem a confianca media
        // (a Linha do apoio vem com 0,99). 
        Assert.Contains("99%", resultado.Motivo);
    }

    [Fact]
    public void Rotacao_90_Recusa_Com_O_Numero_Na_Mensagem()
    {
        var linha = S20Support.Linha("p0/o0", "Valor", (60, 100, 300, 34), 126);
        var motor = new FakeEngine(pagina: S20Support.Pagina(linha));

        // Pagina com /Rotate 90 e imagem QUADRADA (a que o portao por dimensao
        // aceitaria): quem recusa e o planejador, com o numero.
        var pagina = new PageModel
        {
            PageIndex = 0,
            WidthPt = 300,
            HeightPt = 400,
            Rotation = 90,
            ImageObjects = [S20Support.Imagem(largura: 600, altura: 800)],
        };

        var resultado = Rodar(pagina, motor, RenderRegistro());

        // O servico executa o OCR (a regra de editabilidade nao e dele) e o
        // plano vem NAO-editavel com a rotacao na mensagem.
        Assert.True(resultado.Ok);
        Assert.NotNull(resultado.Plano);
        Assert.False(resultado.Plano!.SupportsRegionEditing);
        Assert.Contains("90", resultado.Plano.Reason);
    }

    [Fact]
    public void Preprocessamento_Escolhido_E_O_Que_Entra_No_Recognize()
    {
        // T7: o que a tela escolheu (aqui, o perfil Escaneado) e o que chega ao
        // motor — nao existe um segundo caminho de pre-processamento.
        var opcoes = PreprocessOptions.FromProfile(PreprocessProfile.Scanner);
        var motor = new FakeEngine(pagina: S20Support.Pagina(
            S20Support.Linha("p0/o0", "x", (0, 0, 10, 10), 10)));

        var servico = new PageOcrService(motor, opcoes);
        var resultado = servico.Executar(
            Pagina(), S20Support.Classificacao(PageKind.Scanned), RenderRegistro());

        Assert.True(resultado.Ok, resultado.Motivo);
        Assert.Same(opcoes, motor.Chamadas[0].Preprocessamento);
    }

    [Fact]
    public async Task Cancelamento_Antes_Do_Render_Interrompe_Sem_Gasto()
    {
        var motor = new FakeEngine();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(
            () => new PageOcrService(motor).Executar(
                Pagina(),
                S20Support.Classificacao(PageKind.Scanned),
                RenderRegistro(),
                cts.Token)));
        Assert.Empty(motor.Chamadas);
    }

    /// <summary>
    /// O falso que registra: bitmap recebido, opcoes recebidas. Nao devolve
    /// geometria de verdade — a correlacao pixel/ponto e do planejador e ja tem
    /// teste na S20; aqui o que importa e <b>o que o serviço entrega a quem</b>.
    /// </summary>
    private sealed class FakeEngine : PDFStudio.OCR.IOcrEngine
    {
        /// <summary>
        /// Dimensões capturadas NA CHAMADA. O serviço descarta o bitmap ao
        /// terminar (é dono, como o contrato de RenderPage manda) — guardar a
        /// referência e ler <c>Width</c> depois do dispose é access violation
        /// nativo, medido no primeiro run deste teste.
        /// </summary>
        public sealed record Chamada(
            int Largura,
            int Altura,
            PDFStudio.Imaging.PreprocessOptions? Preprocessamento);

        public List<Chamada> Chamadas { get; } = [];

        private readonly OcrPage _pagina;
        private readonly bool _vazio;

        public FakeEngine(OcrPage? pagina = null, bool vazio = false)
        {
            _pagina = pagina ?? new OcrPage
            {
                PageIndex = 0,
                BitmapWidth = S20Support.Largura,
                BitmapHeight = S20Support.Altura,
            };
            _vazio = vazio;
        }

        public OcrPage Recognize(
            SkiaSharp.SKBitmap page,
            PDFStudio.Imaging.PreprocessOptions? preprocessing = null,
            CancellationToken ct = default) =>
            Recognize(page, _pagina.PageIndex, preprocessing, ct);

        public OcrPage Recognize(
            SkiaSharp.SKBitmap page,
            int pageIndex,
            PDFStudio.Imaging.PreprocessOptions? preprocessing = null,
            CancellationToken ct = default)
        {
            Chamadas.Add(new Chamada(page.Width, page.Height, preprocessing));
            return _vazio
                ? new OcrPage
                {
                    PageIndex = pageIndex,
                    BitmapWidth = page.Width,
                    BitmapHeight = page.Height,
                }
                : _pagina;
        }
    }
}
