using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.OCR;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Lote com progresso, cancelamento e estimativa de tempo.
/// </summary>
/// <remarks>
/// <b>Paginas pequenas de proposito.</b> O que esta em teste e o <b>controle</b>
/// do lote (progresso, cancelamento, estimativa, tolerancia a falha), nao a
/// acuracia — essa e coberta pelos testes de reconhecimento. Rodar 50 paginas em
/// tamanho de scan real poria minutos numa suíte que tem de voltar rapido, e o
/// custo nao compraria nenhuma garantia nova.
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S19LoteTests : IDisposable
{
    private readonly List<SKBitmap> _bitmaps = [];

    public void Dispose()
    {
        foreach (var bitmap in _bitmaps)
        {
            bitmap.Dispose();
        }
    }

    private SKBitmap CriarPagina(int numero)
    {
        var bitmap = TestPageFactory.Renderizar(
            240,
            120,
            [new TestPageFactory.Linha($"Pagina {numero:00}", 20f, 70f, 28f)]);
        _bitmaps.Add(bitmap);
        return bitmap;
    }

    [Fact]
    public void CinquentaPaginas_ReportaProgressoParaCadaUma()
    {
        var paginas = Enumerable.Range(1, 50).Select(CriarPagina).ToArray();
        var motor = OcrTestSupport.MotorRapido;

        var progresso = new ProgressoSincrono();
        var resultados = OcrBatch.Run(motor, paginas, progresso);
        var eventos = progresso.Eventos;

        Assert.Equal(50, resultados.Count);
        Assert.Equal(50, eventos.Count);
        Assert.Equal(50, eventos[^1].Concluidas);
        Assert.Equal(1.0, eventos[^1].Fracao, 5);

        // O progresso tem de subir de um em um: relatar 50 de uma vez no fim e
        // tao inutil quanto nao relatar nada.
        Assert.Equal(Enumerable.Range(1, 50).ToArray(), eventos.Select(e => e.Concluidas).ToArray());

        // A estimativa existe enquanto falta pagina; na ultima, zero.
        Assert.NotNull(eventos[0].EstimadoRestante);
        Assert.True(eventos[0].EstimadoRestante!.Value > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, eventos[^1].EstimadoRestante);

        // O lote tem de reconhecer algo: se nao reconhecer, o teste de progresso
        // estaria passando sobre um monte de paginas vazias.
        Assert.True(
            resultados.Sum(r => r.Objects.Count) > 0,
            "Nenhuma das 50 paginas produziu texto.");
    }

    [Fact]
    public void CancelamentoNoMeio_ParaEDevolveAsJaFeitas()
    {
        var paginas = Enumerable.Range(1, 10).Select(CriarPagina).ToArray();
        var motor = OcrTestSupport.MotorRapido;
        using var fonte = new CancellationTokenSource();

        var progresso = new ProgressoSincrono();
        progresso.AoReportar = p =>
        {
            if (p.Concluidas >= 2)
            {
                fonte.Cancel();
            }
        };

        Assert.Throws<OperationCanceledException>(() =>
            OcrBatch.Run(motor, paginas, progresso, null, fonte.Token));

        // Parou cedo: o cancelamento e verificado ENTRE paginas, e num lote de
        // 10 ele nao pode ter chegado ao fim.
        Assert.True(
            progresso.Eventos.Count <= 4,
            $"O lote continuou muito depois do cancelamento ({progresso.Eventos.Count} paginas).");
    }

    [Fact]
    public void CancelamentoEntrePaginas_ParaMesmoComMotorQueIgnoraOToken()
    {
        // O lote e um componente a parte: ele TEM de verificar o cancelamento
        // entre paginas por conta propria. Um motor que ignora o token e o unico
        // jeito de provar isso — com o motor real, quem para e o motor, e o
        // teste passaria mesmo que o lote nunca olhasse para o token.
        var paginas = Enumerable.Range(1, 50).Select(CriarPagina).ToArray();
        var motor = new MotorFalso { ChecarCancelamento = false };
        using var fonte = new CancellationTokenSource();

        var progresso = new ProgressoSincrono();
        progresso.AoReportar = p =>
        {
            if (p.Concluidas >= 2)
            {
                fonte.Cancel();
            }
        };

        Assert.Throws<OperationCanceledException>(() =>
            OcrBatch.Run(motor, paginas, progresso, null, fonte.Token));

        Assert.True(
            motor.Chamadas <= 4,
            $"O lote chamou o motor {motor.Chamadas} vezes depois do cancelamento: " +
            "nao e o motor quem tem de parar, e o lote.");
    }

    [Fact]
    public void PaginaQueEstoura_NaoDerrubaOLote()
    {
        // Mesma ideia: a tolerancia a pagina com defeito e do LOTE. O motor real
        // devolve um aviso em vez de estourar para um bitmap 0x0, entao so um
        // motor que estoura de verdade exercita o catch.
        var paginas = Enumerable.Range(1, 3).Select(CriarPagina).ToArray();
        var motor = new MotorFalso { PaginaQueEstoura = 1 };

        var resultados = OcrBatch.Run(motor, paginas);

        Assert.Equal(3, resultados.Count);
        Assert.False(resultados[1].HasText);
        Assert.Contains("pagina corrompida", resultados[1].Warning, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, resultados[2].PageIndex);
    }

    [Fact]
    public void PaginaInvalida_NaoDerrubaLote()
    {
        // Bitmap 0x0: nao da para reconhecer, e o motor tem de dizer isso em vez
        // de estourar.
        var invalida = new SKBitmap();
        _bitmaps.Add(invalida);
        var paginas = new[] { CriarPagina(1), invalida, CriarPagina(2) };

        var motor = OcrTestSupport.MotorRapido;

        var resultados = OcrBatch.Run(motor, paginas);

        Assert.Equal(3, resultados.Count);
        Assert.False(resultados[1].HasText);
        Assert.False(string.IsNullOrEmpty(resultados[1].Warning));
        Assert.True(resultados[0].BitmapWidth > 0);
        Assert.True(resultados[2].BitmapWidth > 0);
    }

    [Fact]
    public void LoteVazio_DevolveVazioSemTocarNoMotor()
    {
        var motor = OcrTestSupport.MotorRapido;

        Assert.Empty(OcrBatch.Run(motor, []));
    }

    /// <summary>
    /// Motor de mentira: devolve pagina vazia e, se mandado, ignora o token ou
    /// estoura numa pagina escolhida.
    /// </summary>
    /// <remarks>
    /// <b>Por que existe.</b> As garantias do lote (parar no cancelamento,
    /// tolerar pagina com defeito) sao do <see cref="OcrBatch"/>, nao do motor.
    /// Testar as duas coisas com o motor real junto prova apenas que o conjunto
    /// funciona — o harness de mutacao pegou exatamente esse furo: desligar a
    /// checagem de cancelamento do lote (O14) e o catch por pagina (O16) nao
    /// deixou nenhum teste vermelho, porque o motor real continua fazendo as
    /// duas coisas. Com o motor falso, cada garantia e do dono dela.
    /// </remarks>
    private sealed class MotorFalso : IOcrEngine
    {
        public int Chamadas { get; private set; }

        public bool ChecarCancelamento { get; init; } = true;

        public int? PaginaQueEstoura { get; init; }

        public OcrPage Recognize(
            SKBitmap page,
            PreprocessOptions? preprocessing = null,
            CancellationToken ct = default) =>
            Reconhecer(page, 0, ct);

        public OcrPage Recognize(
            SKBitmap page,
            int pageIndex,
            PreprocessOptions? preprocessing = null,
            CancellationToken ct = default) =>
            Reconhecer(page, pageIndex, ct);

        private OcrPage Reconhecer(SKBitmap page, int pageIndex, CancellationToken ct)
        {
            Chamadas++;
            if (ChecarCancelamento)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (PaginaQueEstoura == pageIndex)
            {
                throw new InvalidDataException("pagina corrompida (motor de mentira)");
            }

            return new OcrPage
            {
                PageIndex = pageIndex,
                BitmapWidth = page.Width,
                BitmapHeight = page.Height,
                Objects = [],
                MeanConfidence = 0,
                Elapsed = TimeSpan.Zero,
            };
        }
    }

    /// <summary>
    /// <c>IProgress</c> que chama o callback na hora.
    /// </summary>
    /// <remarks>
    /// <b>Por que nao <c>Progress&lt;T&gt;</c>.</b> Ele posta no
    /// <c>SynchronizationContext</c>, e sem um (o caso do xunit) usa a thread
    /// pool: o callback chegaria <b>depois</b> de <see cref="OcrBatch.Run"/>
    /// voltar, e contar eventos viraria uma corrida. O teste de cancelamento
    /// entao nao saberia se o lote parou ou se a notificacao atrasou.
    /// </remarks>
    private sealed class ProgressoSincrono : IProgress<OcrProgress>
    {
        public List<OcrProgress> Eventos { get; } = [];

        public Action<OcrProgress>? AoReportar { get; set; }

        public void Report(OcrProgress value)
        {
            Eventos.Add(value);
            AoReportar?.Invoke(value);
        }
    }
}
