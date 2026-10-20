using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Configuracao do <b>Jev</b> (System One Model, TypeSafe) como realce
/// opcional da triagem: decisões estruturadas type-safe com probabilidade
/// calibrada — não gera texto, não vê conteúdo do documento, só recebe
/// <b>features numéricas</b> que a S08 já mediu.
/// </summary>
/// <remarks>
/// <para>
/// <b>Postura local-first e contrato §5.</b> O nucleo do PDFStudio não faz
/// chamada de rede (guardado por <c>ContractSemRedeTests</c>). A consulta ao
/// Jev acontece <b>fora do processo</b>: um adaptador externo
/// (<see cref="Comando"/>) recebe o payload JSON no stdin e responde no
/// stdout — o mesmo padrão do qpdf na S16. O transporte HTTP vive no
/// adaptador (<c>tools/jev-triage.ps1</c>), nunca no app.
/// </para>
/// <para>
/// <b>Sem adaptador configurado o comportamento é idêntico ao de hoje</b>: a
/// heurística da S08 decide sozinha, zero processo filho, zero rede.
/// </para>
/// </remarks>
public sealed record JevOptions
{
    /// <summary>Variável que aponta o adaptador externo (ex.: o caminho de
    /// <c>tools/jev-triage.ps1</c>). Vazia = Jev desativado.</summary>
    public const string VariavelAmbienteComando = "PDFSTUDIO_JEV_TOOL";

    /// <summary>
    /// Adaptador externo: programa + argumentos. O payload vai no stdin; a
    /// resposta JSON sai no stdout. Ex.: <c>["pwsh", "-File", "tools\jev-triage.ps1"]</c>.
    /// </summary>
    public IReadOnlyList<string> Comando { get; init; } = [];

    /// <summary>Teto do processo filho. O post declara 70-500 ms; 1,5 s cobre
    /// a partida do interpretador do adaptador.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Jev está configurado e pode ser consultado?</summary>
    public bool Ativa => Comando is { Count: > 0 } && !string.IsNullOrWhiteSpace(Comando[0]);

    /// <summary>Padrão de fábrica: offline, sem subprocesso, comportamento idêntico ao atual.</summary>
    public static JevOptions Desativado { get; } = new();

    /// <summary>Lê a configuração do ambiente. Sem adaptador = desativado.</summary>
    public static JevOptions DoAmbiente()
    {
        var comando = Environment.GetEnvironmentVariable(VariavelAmbienteComando)?.Trim();
        if (string.IsNullOrWhiteSpace(comando))
        {
            return Desativado;
        }

        // "pwsh -File caminho" no mesmo valor: divide respeitando aspas.
        var partes = new List<string>();
        var atual = new StringBuilder();
        var dentroDeAspas = false;
        foreach (var c in comando)
        {
            switch (c)
            {
                case '"':
                    dentroDeAspas = !dentroDeAspas;
                    break;
                case ' ' when !dentroDeAspas:
                    if (atual.Length > 0)
                    {
                        partes.Add(atual.ToString());
                        atual.Clear();
                    }
                    break;
                default:
                    atual.Append(c);
                    break;
            }
        }
        if (atual.Length > 0)
        {
            partes.Add(atual.ToString());
        }

        return partes.Count == 0 ? Desativado : new JevOptions { Comando = partes };
    }
}

/// <summary>Decisão de triagem de uma página, com fonte e probabilidade.</summary>
/// <remarks>
/// <b>A confiança aqui é calibrada quando vem do Jev</b> (probabilidade
/// declarada) e <b>medida</b> quando vem da heurística (S08) — nunca um número
/// escolhido. <see cref="Source"/> diz de onde veio.
/// </remarks>
public sealed record PageTriageDecision(
    int PageIndex,
    PageKind Kind,
    bool RequiresOcr,
    double Confidence,
    string Reason,
    string Source,
    bool JevConsultado);

/// <summary>
/// Triagem de página: a heurística da S08 decide sempre; o Jev é consultado
/// <b>só nas páginas ambíguas</b> para afinar a recomendação de OCR.
/// </summary>
public interface IPageTriageService
{
    /// <summary>Decide a recomendação de OCR para a página classificada.</summary>
    /// <remarks>Nunca lança por falha de adaptador/serviço: cai na heurística.</remarks>
    Task<PageTriageDecision> DecidirAsync(PageClassification heuristica, CancellationToken cancellationToken);
}

/// <summary>
/// Implementação da triagem (S27). A consulta ao Jev acontece apenas na
/// <b>faixa de ambiguidade</b> — onde a heurística está perto dos limiares e
/// uma probabilidade calibrada muda a decisão. Página confiante passa direto,
/// sem subprocesso, sem custo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que só a ambígua.</b> Consultar tudo é gastar subprocessos para
/// confirmar o que já se sabe; o valor do Jev é exatamente nas bordas (scan
/// com rodapé grande, digital com blocos mal decodificados, misto). Mesmo
/// princípio do herdr-jev: heurística local primeiro, modelo na dúvida.
/// </para>
/// <para>
/// <b>Privacidade.</b> O payload carrega só contagens e razões medidas —
/// nunca texto da página, nunca conteúdo do documento.
/// </para>
/// </remarks>
public sealed class PageTriageService : IPageTriageService
{
    /// <summary>Limiares da faixa de ambiguidade (ver <see cref="Ambigua"/>).</summary>
    public const double AmbiguidadeScannedInferior = 0.70;

    public const double AmbiguidadeScannedSuperior = 0.95;

    public const double AmbiguidadeDigital = 0.95;

    private readonly JevOptions _opcoes;

    private readonly Func<string, CancellationToken, Task<string>> _consultar;
    internal Action<Process>? AfterProcessStartForTest;

    /// <summary>
    /// <paramref name="consultar"/> é o ponto de injeção do transporte:
    /// produção usa o <see cref="ConsultarPorSubprocesso"/> (adaptador
    /// externo, payload no stdin e resposta no stdout — o padrão qpdf da
    /// S16); teste passa um lambda que devolve a resposta gravada — zero
    /// processo filho nos testes.
    /// </summary>
    public PageTriageService(
        JevOptions opcoes,
        Func<string, CancellationToken, Task<string>>? consultar = null)
    {
        _opcoes = opcoes ?? throw new ArgumentNullException(nameof(opcoes));
        _consultar = consultar ?? ConsultarPorSubprocesso;
    }

    /// <summary>
    /// A página está na faixa onde a decisão da heurística é incerta?
    /// </summary>
    /// <remarks>
    /// SCANNED perto do limiar 0,80 da S08 (0,70-0,95), DIGITAL com blocos mal
    /// decodificados (&lt; 0,95), MIXED (texto sobre imagem — OCR vale?) e
    /// UNKNOWN (a heurística desistiu). FORM, VECTOR, TABLE_HEAVY e BLANK são
    /// fatos ou caminhos que o OCR não melhora — nunca ambíguos.
    /// </remarks>
    public static bool Ambigua(PageClassification c) => c.Kind switch
    {
        PageKind.Unknown => true,
        PageKind.Scanned => c.Confidence is > AmbiguidadeScannedInferior and < AmbiguidadeScannedSuperior,
        PageKind.Digital => c.Confidence < AmbiguidadeDigital,
        PageKind.Mixed => true,
        _ => false,
    };

    /// <inheritdoc />
    public async Task<PageTriageDecision> DecidirAsync(
        PageClassification heuristica,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heuristica);

        // Sem ambiguidade (ou sem adaptador): o caminho de hoje, byte a byte —
        // zero subprocesso, zero mudança de comportamento.
        if (!Ambigua(heuristica) || !_opcoes.Ativa)
        {
            return DaHeuristica(heuristica, jevConsultado: false);
        }

        var comecou = Environment.TickCount64;
        try
        {
            using var porConsulta = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            porConsulta.CancelAfter(_opcoes.Timeout);

            var resposta = await _consultar(
                JsonSerializer.Serialize(Corpo(heuristica, "jev-latest")),
                porConsulta.Token).ConfigureAwait(false);

            return DaResposta(heuristica, resposta, comecou);
        }
        // Cancelamento do CHAMADOR propaga (quem pediu para sair manda). O
        // rethrow explicito importa: sem ele, um OCE com filtro false cairia
        // no catch generico abaixo e o chamador nunca veria o cancelamento.
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        // Timeout do subprocesso e qualquer falha dele: heuristica mantida.
        catch (OperationCanceledException)
        {
            return Recusa(heuristica, $"Jev excedeu {_opcoes.Timeout.TotalMilliseconds:0} ms", comecou);
        }
        catch (Exception ex)
        {
            // A mensagem inteira no Reason: "saiu 3: explodiu" diagnosticavel
            // na barra — recusa explicita, nunca silencio (S27a).
            return Recusa(heuristica, $"Jev indisponível ({ex.Message})", comecou);
        }
    }

    // ------------------------------------------------------------- montagem --

    private static PageTriageDecision DaHeuristica(PageClassification c, bool jevConsultado) => new(
        c.PageIndex,
        c.Kind,
        c.RequiresOcr,
        c.Confidence,
        c.Reason,
        Source: "heuristica",
        JevConsultado: jevConsultado);

    /// <summary>Falha de Jev NÃO muda a decisão: mantém a heurística e diz o porquê.</summary>
    private PageTriageDecision Recusa(PageClassification c, string motivo, long comecou)
    {
        var ms = Environment.TickCount64 - comecou;
        return DaHeuristica(c, jevConsultado: true) with
        {
            Reason = $"{c.Reason} — {motivo} após {ms} ms; heurística mantida",
        };
    }

    /// <summary>
    /// Corpo da consulta. <b>Números em cultura invariante</b>: o payload é
    /// consumido por máquina — com a cultura corrente (pt-BR), 0,910 sairia
    /// "0,910" e a decisão ficaria à mercê do locale do Windows (medido).
    /// </summary>
    private static object Corpo(PageClassification c, string modelo)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return new
        {
            model = modelo,
            state = "Classifique uma pagina de PDF para um editor local. A heuristica medida diz: " +
                    $"kind={c.Kind}, image_coverage={c.ImageCoverageRatio.ToString("F3", inv)}, " +
                    $"visible_text_blocks={c.TextBlockCount}, invisible_text_blocks={c.InvisibleTextBlockCount}, " +
                    $"image_count={c.ImageCount}, vector_paths={c.VectorCount}, form_widgets={c.FormWidgetCount}, " +
                    $"heuristic_confidence={c.Confidence.ToString("F3", inv)}, heuristic_requires_ocr={c.RequiresOcr}. " +
                    "Decida se o usuario deve rodar OCR nesta pagina.",
            questions = new
            {
                requires_ocr = new
                {
                    type = "noul",
                    instructions = "Should the user run OCR on this page to make its text searchable and editable? " +
                        "Answer with a calibrated probability.",
                },
                page_role = new
                {
                    type = "choice",
                    instructions = "What is this page, given the measured features?",
                    criteria = new
                    {
                        text_document = "Mostly selectable text: the OCR would add nothing.",
                        scanned_document = "Full-page image of a document: OCR makes it searchable.",
                        scan_with_footer = "Full-page image where the only visible text is scanner footer/pagination.",
                        form = "Fillable form; OCR must not touch the widgets.",
                        drawing = "Drawing/diagram page: no text worth recovering.",
                        cover_or_blank = "Cover, separator or blank page: OCR is wasted work.",
                    },
                },
            },
        };
    }

    private PageTriageDecision DaResposta(PageClassification c, string corpo, long comecou)
    {
        using var documento = JsonDocument.Parse(corpo);
        var answers = documento.RootElement.TryGetProperty("answers", out var a)
            ? a
            : throw new JsonException("resposta sem 'answers'");

        var noul = answers.TryGetProperty("requires_ocr", out var req)
            && req.TryGetProperty("noul", out var n)
            && n.TryGetDouble(out var valor)
            ? valor
            : throw new JsonException("resposta sem answers.requires_ocr.noul");

        var papel = answers.TryGetProperty("page_role", out var pr)
            && pr.TryGetProperty("choice", out var ch)
            ? ch.GetString() ?? "desconhecido"
            : "desconhecido";

        var ms = Environment.TickCount64 - comecou;
        return new PageTriageDecision(
            c.PageIndex,
            c.Kind,
            RequiresOcr: noul >= 0.5,
            Confidence: noul,
            Reason: $"{c.Reason}; Jev (role={papel}) dá {noul:P0} para OCR após {ms} ms",
            Source: "jev",
            JevConsultado: true);
    }

    // ------------------------------------------------------------ transporte --

    /// <summary>
    /// Transporte de produção: subprocesso do adaptador (padrão qpdf da S16).
    /// O payload JSON vai no stdin; a resposta JSON sai no stdout. O app nunca
    /// liga API de rede — o contrato §5 fica de pé e o HTTP vive no adaptador.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>S27a (R2 da revisão): cancelamento reclama o filho.</b> O cancelamento
    /// — do chamador ou do teto — registra um <see cref="CancellationToken.Register"/>
    /// que mata o processo: <see cref="Process.Kill(bool)"/> com
    /// <c>entireProcessTree: true</c>, a lição medida da S16a (matar só o
    /// launcher deixa o filho órfão). Antes, o filho era <b>abandonado</b>:
    /// <c>WaitForExitAsync</c> devolvia a chamada no teto e um adaptador
    /// pendurado sobrevivia até o teto dele — num fluxo de páginas, os filhos
    /// se acumulam.
    /// </para>
    /// <para>
    /// <b>stderr é drenado junto</b>: um adaptador que despeja stack trace
    /// enche o buffer do pipe e trava esperando leitor — o teto estouraria
    /// com diagnóstico falso ("timeout" no lugar de "erro").
    /// </para>
    /// <para>
    /// <b>Exit ≠ 0 é recusa explícita</b>, não silêncio: stdout de um processo
    /// que saiu com erro pode carregar resposta parcial, e o
    /// <see cref="JsonException"/> disfarçaria o motivo da queda.
    /// </para>
    /// </remarks>
    private async Task<string> ConsultarPorSubprocesso(string payload, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _opcoes.Comando[0],
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argumento in _opcoes.Comando.Skip(1))
        {
            psi.ArgumentList.Add(argumento);
        }

        using var processo = new Process { StartInfo = psi };
        cancellationToken.ThrowIfCancellationRequested();
        processo.Start();

        // Teto ou chamador: quem cancela mata. O Kill não relança — quem sai
        // do WaitForExitAsync abaixo é o OCE do token; o filtro em DecidirAsync
        // distingue chamador (propaga) de teto (vira fallback).
        using var registro = cancellationToken.Register(() =>
        {
            try
            {
                processo.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // O processo terminou entre o cancelamento e o Kill.
            }
        });

        // Register cleanup before observing cancellation after Start. A timeout
        // can expire during process creation; throwing first abandons that child.
        AfterProcessStartForTest?.Invoke(processo);
        cancellationToken.ThrowIfCancellationRequested();

        // Leitores ANTES da escrita: um adaptador que responde antes de
        // consumir o stdin não pode travar num pipe cheio (o mesmo porquê do
        // qpdf ler a saída antes do WaitForExit).
        var tarefaSaida = processo.StandardOutput.ReadToEndAsync(cancellationToken);
        var tarefaErro = processo.StandardError.ReadToEndAsync();

        // A escrita leva o token: cancelamento durante o Write sai OCE (o
        // filtro de DecidirAsync distingue), não IOException de pipe quebrado.
        await processo.StandardInput.WriteAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
        processo.StandardInput.Close();

        await processo.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(tarefaSaida, tarefaErro).ConfigureAwait(false);

        // O Kill não relança: se o token cancelou no meio, sai por aqui — o
        // chamador vê o OCE dele (filtro em DecidirAsync), o teto vira fallback.
        cancellationToken.ThrowIfCancellationRequested();

        if (processo.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"adaptador saiu {processo.ExitCode}: {tarefaErro.Result.Trim()}");
        }

        return tarefaSaida.Result;
    }
}
