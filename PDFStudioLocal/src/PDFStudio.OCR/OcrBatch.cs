using System.Diagnostics;
using PDFStudio.Imaging;
using SkiaSharp;

namespace PDFStudio.OCR;

/// <summary>Quanto do lote ja foi, e quanto falta.</summary>
/// <param name="Concluidas">Paginas ja reconhecidas.</param>
/// <param name="Total">Paginas no lote.</param>
/// <param name="PaginaAtual">Indice da pagina concluida agora.</param>
/// <param name="Decorrido">Tempo desde o inicio do lote.</param>
/// <param name="EstimadoRestante">
/// Estimativa do que falta, ou <c>null</c> enquanto ainda nao ha pagina
/// suficiente para estimar.
/// </param>
/// <remarks>
/// <b>A estimativa e honesta sobre a propria incerteza.</b> Depois da primeira
/// pagina ela e uma extrapolacao de uma amostra unica e pode errar por muito;
/// por isso o campo e anulavel e a interface nao e obrigada a mostra-lo.
/// </remarks>
public sealed record OcrProgress(
    int Concluidas,
    int Total,
    int PaginaAtual,
    TimeSpan Decorrido,
    TimeSpan? EstimadoRestante)
{
    /// <summary>Fracao concluida, de 0 a 1.</summary>
    public double Fracao => Total <= 0 ? 1.0 : Concluidas / (double)Total;
}

/// <summary>
/// Reconhecimento de varias paginas em sequencia, com progresso e cancelamento.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que sincrono e nao async.</b> O trabalho e CPU puro: nao ha E/S para
/// esperar, e transforma-lo em <c>async</c> daria a ilusao de concorrencia sem
/// nenhum ganho. Quem chama da interface e que deve rodar isso fora da thread de
/// UI. O cancelamento e verificado <b>entre</b> paginas — o ponto em que parar
/// custa zero; abortar no meio de uma inferencia deixaria a sessao do ONNX em
/// estado imprevisivel.
/// </para>
/// <para>
/// <b>Uma pagina que falha nao derruba o lote.</b> Num documento de 300 paginas
/// escaneadas, e estatisticamente certo que alguma venha torta, ilegivel ou
/// corrompida. Abortar todas por causa de uma transformaria "OCR parcial" em
/// "OCR nenhum", entao a pagina problematica entra como <see cref="OcrPage"/>
/// vazio com o motivo em <see cref="OcrPage.Warning"/>.
/// </para>
/// </remarks>
public static class OcrBatch
{
    /// <summary>
    /// Reconhece as paginas na ordem, reportando o progresso a cada uma.
    /// </summary>
    /// <param name="engine">Motor (reusado: carregar modelo por pagina e caro).</param>
    /// <param name="pages">Bitmaps, um por pagina, na ordem do documento.</param>
    /// <param name="progress">Destino do progresso; pode ser nulo.</param>
    /// <param name="preprocessing">Pre-processamento da S18, ou nulo.</param>
    /// <param name="ct">Cancelamento, verificado entre paginas.</param>
    public static IReadOnlyList<OcrPage> Run(
        IOcrEngine engine,
        IReadOnlyList<SKBitmap> pages,
        IProgress<OcrProgress>? progress = null,
        PreprocessOptions? preprocessing = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            return [];
        }

        var cronometro = Stopwatch.StartNew();
        var resultados = new List<OcrPage>(pages.Count);

        for (var i = 0; i < pages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            OcrPage pagina;
            try
            {
                pagina = engine.Recognize(pages[i], i, preprocessing, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                pagina = new OcrPage
                {
                    PageIndex = i,
                    BitmapWidth = pages[i].Width,
                    BitmapHeight = pages[i].Height,
                    Objects = [],
                    MeanConfidence = 0,
                    Elapsed = TimeSpan.Zero,
                    Warning = $"Falha no OCR: {ex.Message}",
                };
            }

            resultados.Add(pagina);

            var decorrido = cronometro.Elapsed;
            var restantes = pages.Count - resultados.Count;
            var medio = decorrido.TotalMilliseconds / Math.Max(1, resultados.Count);
            progress?.Report(new OcrProgress(
                resultados.Count,
                pages.Count,
                i,
                decorrido,
                restantes == 0
                    ? TimeSpan.Zero
                    : TimeSpan.FromMilliseconds(medio * restantes)));
        }

        return resultados;
    }
}
