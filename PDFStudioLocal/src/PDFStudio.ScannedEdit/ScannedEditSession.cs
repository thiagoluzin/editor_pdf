using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Uma edição decidida pelo usuário numa região da página (S20c).
/// </summary>
/// <param name="Region">A região editada (do plano do OCR).</param>
/// <param name="NewText">O texto novo; vazio apaga sem redesenhar.</param>
/// <param name="Options">Os ajustes manuais usados (fonte/corpo/cor/posição).</param>
/// <remarks>
/// <b>Este registro é a decisão, não o resultado.</b> A imagem editada não é
/// guardada: ela é <i>recomposta</i> das decisões sobre o bitmap original — o
/// mesmo desenho da S20b para as pendências (estado mínimo + função pura).
/// Guardar o bitmap de cada passo encadearia ~33 MB por região (armadilha 5 da
/// spec) e o desfazer precisaria re-executar de todo jeito.
/// </remarks>
public sealed record ScannedEditDecision(
    ScannedEditRegion Region,
    string NewText,
    ScannedEditOptions Options);

/// <summary>
/// O preview de uma edição pendente, a 400% (S20c).
/// </summary>
/// <remarks>
/// <b>Sem posse, de propósito.</b> Os bitmaps pertencem à sessão e valem até o
/// próximo <c>Prever</c>/<c>Aplicar</c>/<c>Desfazer</c>/<c>Dispose</c>. Se este
/// registro fosse <c>IDisposable</c> (como o <see cref="ScannedRegionEdit"/>,
/// que é dono dos quatro bitmaps dele), o <c>using</c> natural do chamador
/// destruiria o estado interno da sessão — o candidato promovido pelo
/// <c>Aplicar</c> estaria disposto antes de virar o corrente.
/// </remarks>
/// <param name="Antes">Recorte da região antes, a 400%.</param>
/// <param name="Depois">Recorte da região depois, a 400%.</param>
/// <param name="Comparacao">Os dois lado a lado, a 400%.</param>
/// <param name="Report">O que a edição fez e o que pode não ter ficado perfeito.</param>
public sealed record ScannedEditPreview(
    SKBitmap Antes,
    SKBitmap Depois,
    SKBitmap Comparacao,
    ScannedRegionReport Report);

/// <summary>
/// A sessão de edição de <b>uma</b> página escaneada (S20c): o dono do par
/// (<see cref="OcrPage"/>, camada) que a revisão da S20b achou separado (R2),
/// mais o bitmap da página na resolução do OCR e as decisões pendentes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que mora no ScannedEdit e não no App.</b> <c>PDFStudio.App</c> é
/// <c>net10.0-windows</c> e a suíte é <c>net10.0</c>: decisão que fica só na
/// tela não tem teste nem mutante. Aqui a sessão é testável de ponta a ponta —
/// a interface liga e notifica (o mesmo recorte da S20b).
/// </para>
/// <para>
/// <b>Regra de ouro: nada aqui toca o PDF.</b> O arquivo só muda no Salvar, com
/// o patch que <see cref="MontarPatch"/> monta. O preview vive em memória — é o
/// que permite o desfazer honesto: desfazer volta ao estado anterior da
/// <i>sessão</i>, e salvar cristaliza (zera as pendências, como na S20b).
/// </para>
/// <para>
/// <b>Recomposição determinística.</b> <see cref="ScannedRegionEditor.Edit"/> é
/// função pura da entrada (nunca altera o bitmap de entrada). O estado corrente
/// é sempre <c>original + decisões na ordem</c>: recompor devolve o mesmo
/// bitmap e as mesmas linhas — invariante que os testes provam comparando a
/// linha regenerada com a guardada. É o que faz o desfazer ser barato e sem
/// cadeia de bitmaps: guardar o original e a lista de decisões, não o histórico
/// de imagens (armadilha 5).
/// </para>
/// <para>
/// <b>Preview é o que fica.</b> O <see cref="Prever"/> executa o Edit uma vez e
/// o <see cref="Aplicar"/> promove o bitmap aprovado — nunca re-executa. O que
/// o usuário viu a 400% é o que permanece pendente; recalcular por conta nova
/// criaria uma segunda verdade entre o visto e o salvo.
/// </para>
/// <para>
/// <b>Afinidade de thread.</b> Os métodos que mudam estado
/// (<see cref="Prever"/>, <see cref="Aplicar"/>, <see cref="Desfazer"/>) são
/// para a thread da UI, um de cada vez (o chamador mantém o padrão
/// <c>IsBusy</c> da casa). <see cref="MontarPatch"/> é puro.
/// </para>
/// </remarks>
public sealed class ScannedEditSession : IDisposable
{
    /// <summary>A decisão e a linha do OCR que ela produz — juntos, porque a
    /// linha nasce do desenho (largura medida, corpo ajustado) e é o que a
    /// camada pesquisável leva.</summary>
    private sealed record Decisao(ScannedEditDecision Escolha, OCRObject LinhaNova);

    private static ScannedEditRegion CurrentRegion(ScannedEditRegion original, List<Decisao> history)
    {
        var text = history.FindLast(d => d.LinhaNova.Id == original.Text.Id)?.LinhaNova;
        if (text == null) return original;
        var polygon = ScannedEditPlanner.Polygon(text, original.Image.WidthInSamples, original.Image.HeightInSamples);
        return original with { Text = text, Polygon = polygon, Bounds = OpenCvSharp.Cv2.BoundingRect(polygon) };
    }

    public ScannedPagePlan CurrentPlan()
    {
        lock (_gate)
            return Plano with { Regions = Plano.Regions.Select(r => CurrentRegion(r, _decisoes)).Where(r => r.CurrentText.Length > 0).ToArray() };
    }

    private readonly SKBitmap _paginaOriginal;
    private readonly List<Decisao> _decisoes = [];
    private SKBitmap _bitmapCorrente;
    private SKBitmap? _previewAntes;
    private SKBitmap? _previewDepois;
    private SKBitmap? _previewComparacao;
    private ScannedEditDecision? _candidato;
    private SKBitmap? _imagemCandidata;
    private OCRObject? _linhaCandidata;
    private bool _disposta;
    // All native bitmap ownership and revision transitions share this gate.
    // Workers only own a copy; adoption checks and mutations are atomic here.
    private readonly object _gate = new();

    /// <summary>S20e/R1: a "época" do estado mutável — incrementa em TODO
    /// mutador de bitmap/candidato (a instalação de candidato via
    /// AdotarCandidato, Aplicar, Desfazer, DescartarCandidato, Dispose) e é a
    /// prova de corrida da adoção do PreverAsync. Substitui o antigo guarda
    /// por referência do corrente, cego para Prever sincrono (troca só o
    /// candidato) e para a sessão disposta (nenhum campo muda — a referência
    /// continua igual e a adoção entraria num cadáver).</summary>
    private int _epoca;

    /// <summary>Costura de prova de corrida (só o projeto de testes define;
    /// nula em produção): acionado DEPOIS da cópia do worker e ANTES do Edit —
    /// o ponto exato da janela que a adoção guarda. Existe porque a janela
    /// real (Edit de ~ms num scan de teste) não é determinística por timing:
    /// o teste que dependia dela provou o próprio R1 ao falhar intermitente.</summary>
    internal Action? PosCopiaParaTeste;
    internal Action? AntesAdocaoParaTeste;

    /// <summary>O resultado do OCR da página, <b>antes</b> de qualquer edição.</summary>
    public OcrPage Ocr { get; }

    /// <summary>A camada pesquisável produzida pelo OCR (o que o save so-de-camada da S20b gravava).</summary>
    public SearchablePageText Camada { get; }

    /// <summary>O plano da página (suporte e motivo, para a tela recusar com razão).</summary>
    public ScannedPagePlan Plano { get; }

    /// <summary>Dimensões da página em pontos, para a camada.</summary>
    public double PageWidthPt { get; }

    /// <summary>Altura da página em pontos.</summary>
    public double PageHeightPt { get; }

    /// <summary>
    /// Quantas vezes o XObject da página é desenhado no documento (o aviso da
    /// armadilha 7: o mesmo scan desenhado em duas páginas troca nas duas).
    /// </summary>
    public int SharedReferenceCount { get; }

    /// <summary>
    /// Fator do raster do OCR (pixels por ponto), derivado do próprio
    /// <see cref="OcrPage.BitmapWidth"/> — a mesma conta do
    /// <see cref="OcrRasterPlan.EscalaPara"/>. É a escala em que o chamador tem
    /// de renderizar a página para a edição bater na grade (armadilha 2).
    /// </summary>
    public double Escala => Ocr.BitmapWidth / PageWidthPt;

    /// <summary>As decisões pendentes, na ordem — o que o desfazer desfaz.</summary>
    public IReadOnlyList<ScannedEditDecision> Decisoes
    { get { lock (_gate) return _decisoes.Select(d => d.Escolha).ToArray(); } }

    /// <summary>Verdadeiro quando há decisões pendentes de salvar.</summary>
    public bool TemDecisoes { get { lock (_gate) return _decisoes.Count > 0; } }

    /// <summary>
    /// Verdadeiro quando existe uma prévia ainda não aplicada. O painel usa
    /// para habilitar o "Aplicar": só se aplica o que se viu a 400%.
    /// </summary>
    public bool TemCandidato { get { lock (_gate) return _candidato is not null; } }

    /// <summary>Read the candidate under the bitmap ownership gate; return a managed copy.</summary>
    public T LerComparacao<T>(Func<SKBitmap, T> converter)
    {
        lock (_gate)
        {
            RecusarSeDisposta();
            if (_candidato is null || _previewComparacao is null)
                throw new InvalidOperationException("Nenhuma prévia válida para mostrar.");
            return converter(_previewComparacao);
        }
    }

    /// <summary>
    /// Descarta a prévia pendente (o bitmap candidato morre) — o chamador
    /// fez outra escolha (outra região, outro texto) e a prévia na tela não
    /// é mais a que seria aplicada. Invalida também o cálculo em voo, mesmo
    /// quando ainda não existe candidato instalado.
    /// </summary>
    public void DescartarCandidato()
    {
        lock (_gate) { DescartarCandidatoInterno(); _epoca++; }
    }

    /// <summary>Cria a sessão de uma página. O bitmap passado passa a ser seu.</summary>
    /// <param name="ocr">Resultado do OCR da página (com as linhas reconhecidas).</param>
    /// <param name="camada">A camada pesquisável do OCR.</param>
    /// <param name="plano">O plano da página (o mesmo que a tela recebeu).</param>
    /// <param name="paginaRenderizada">
    /// A página na resolução da imagem — o bitmap sobre o qual o OCR rodou. A
    /// sessão assume a posse (dispensa no <see cref="Dispose"/>).
    /// </param>
    /// <param name="pageWidthPt">Largura da página em pontos.</param>
    /// <param name="pageHeightPt">Altura da página em pontos.</param>
    /// <param name="sharedReferenceCount">Desenhos do XObject no documento.</param>
    /// <exception cref="ArgumentException">
    /// O bitmap não fecha na grade do OCR (tolerância de 1 px) — a mesma regra
    /// do planejador: com resolução diferente a máscara erra o alvo e o texto
    /// antigo vira fantasma. Recusar <b>aqui</b> é a armadilha 2 da spec: o
    /// bitmap tem de vir da escala guardada, e quem errar descobre na criação,
    /// não no primeiro Edit.
    /// </exception>
    public ScannedEditSession(
        OcrPage ocr,
        SearchablePageText camada,
        ScannedPagePlan plano,
        SKBitmap paginaRenderizada,
        double pageWidthPt,
        double pageHeightPt,
        int sharedReferenceCount = 1)
    {
        ArgumentNullException.ThrowIfNull(ocr);
        ArgumentNullException.ThrowIfNull(camada);
        ArgumentNullException.ThrowIfNull(plano);
        ArgumentNullException.ThrowIfNull(paginaRenderizada);

        if (pageWidthPt <= 0 || pageHeightPt <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageWidthPt),
                $"Pagina com tamanho invalido ({pageWidthPt}x{pageHeightPt} pt).");
        }

        var largura = Math.Abs(paginaRenderizada.Width - ocr.BitmapWidth);
        var altura = Math.Abs(paginaRenderizada.Height - ocr.BitmapHeight);
        if (largura > ScannedEditPlanner.TolerancePx || altura > ScannedEditPlanner.TolerancePx)
        {
            throw new ArgumentException(
                $"O bitmap tem {paginaRenderizada.Width}x{paginaRenderizada.Height} px e o OCR rodou em " +
                $"{ocr.BitmapWidth}x{ocr.BitmapHeight}. A sessao exige o bitmap da MESMA resolucao do OCR " +
                "(armadilha 2 da S20c): renderize na escala do plano raster guardado, nao de conta nova.",
                nameof(paginaRenderizada));
        }

        Ocr = ocr;
        Camada = camada;
        Plano = plano;
        PageWidthPt = pageWidthPt;
        PageHeightPt = pageHeightPt;
        SharedReferenceCount = sharedReferenceCount;
        _paginaOriginal = paginaRenderizada;
        _bitmapCorrente = Copiar(paginaRenderizada);
    }

    /// <summary>Copia um bitmap com o mesmo mecanismo do
    /// <see cref="SkiaBitmapBridge"/> (canvas + DrawBitmap). O SKBitmap não
    /// expõe <c>Clone()</c>; o bitblt do canvas é a cópia da casa — e a única
    /// usada nos testes que provam "entrada nunca alterada".</summary>
    private static SKBitmap Copiar(SKBitmap origem)
    {
        var copia = new SKBitmap(origem.Width, origem.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(copia);
        canvas.DrawBitmap(origem, 0f, 0f, SKSamplingOptions.Default);
        return copia;
    }

    /// <summary>
    /// Compõe o preview de uma edição <b>sem mudar o estado da sessão</b> (o DoD
    /// pede o preview a 400% antes de aplicar). Uma segunda chamada descarta a
    /// prévia anterior — nenhum bitmap sobrevive ao replace (armadilha 4).
    /// </summary>
    /// <returns>
    /// Os três previews a 400% (<see cref="ScannedTextRenderer.PreviewZoom"/>)
    /// e o relatório. <b>Sem posse</b> (ver <see cref="ScannedEditPreview"/>):
    /// os bitmaps valem até o próximo <see cref="Prever"/>,
    /// <see cref="Aplicar"/>, <see cref="Desfazer"/> ou <see cref="Dispose"/>.
    /// </returns>
    public ScannedEditPreview Prever(
        ScannedEditRegion regiao,
        string novoTexto,
        ScannedEditOptions? opcoes = null)
    {
        lock (_gate)
        {

            ArgumentNullException.ThrowIfNull(regiao);
            RecusarSeDisposta();

            DescartarCandidato();

            // O Edit não altera a entrada: o candidato nasce de um bitmap novo e o
            // corrente segue intocado — é o que permite descartar a prévia sem
            // recompor nada. A instalação passa pelo AdotarCandidato (ponto ÚNICO,
            // com o bump da época) — um Prever sincrono tem de ser visto pela
            // adoção de um PreverAsync em voo tanto quanto um Aplicar.
            var resultado = ScannedRegionEditor.Edit(
                _bitmapCorrente, CurrentRegion(regiao, _decisoes), novoTexto, opcoes ?? ScannedEditOptions.Default);
            AdotarCandidato(regiao, novoTexto, opcoes, resultado);
            return new ScannedEditPreview(
                resultado.PreviewBefore,
                resultado.PreviewAfter,
                resultado.PreviewComparison,
                resultado.Report);
        }
    }

    /// <summary>
    /// S20e — a variante assíncrona do <see cref="Prever"/>: o Edit pesado
    /// (máscara morfológica + inpaint de página inteira) roda FORA da thread
    /// que chama, com cancelamento cooperativo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que o worker não toca na sessão.</b> O <see cref="Prever"/> é
    /// mutador de estado (descarta o candidato anterior e instala o novo). Se
    /// o worker executasse esse trecho, dois PreverAsync concorrentes — ou um
    /// PreverAsync contra Aplicar/Desfazer/Dispose na UI — escreveriam campos
    /// da sessão em paralelo. Aqui o worker só roda o <see cref="ScannedRegionEditor.Edit"/> sobre uma <b>cópia</b> do bitmap corrente
    /// (a sessão não muda até a adoção, protegida pelo gate da sessão).
    /// </para>
    /// <para>
    /// <b>Corridas, recusadas com motivo.</b> Se o estado andou enquanto o
    /// worker rodava (Aplicar/Desfazer/Recompor/Dispor/Prever sincrono), o
    /// bitmap de origem já não é o corrente — adotar o resultado seria instalar
    /// um preview de um passado da página. A chamada recusa com exceção legível
    /// e o painel recomeça o ciclo do estado novo.
    /// </para>
    /// </remarks>
    /// <param name="regiao">Região editada (a mesma do <see cref="Prever"/>).</param>
    /// <param name="novoTexto">Texto novo.</param>
    /// <param name="opcoes">Ajustes manuais parseados (os mesmos do Prever).</param>
    /// <param name="ct">Cancelamento cooperativo do Edit pesado.</param>
    /// <exception cref="InvalidOperationException">O estado da sessão andou
    /// enquanto o Edit rodava — recomece o ciclo do estado novo.</exception>
    public async Task<ScannedEditPreview> PreverAsync(
        ScannedEditRegion regiao,
        string novoTexto,
        ScannedEditOptions? opcoes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(regiao);
        SKBitmap copia;
        ScannedEditRegion current;
        int epocaDeOrigem;
        Action? costura;
        Action? antesAdocao;
        lock (_gate)
        {
            RecusarSeDisposta();
            DescartarCandidato();
            copia = Copiar(_bitmapCorrente);
            current = CurrentRegion(regiao, _decisoes);
            epocaDeOrigem = _epoca;
            costura = PosCopiaParaTeste;
            PosCopiaParaTeste = null;
            antesAdocao = AntesAdocaoParaTeste;
            AntesAdocaoParaTeste = null;
        }
        ScannedRegionEdit resultado;
        try
        {
            costura?.Invoke();
            resultado = await Task.Run(
                () => ScannedRegionEditor.Edit(copia, current, novoTexto, opcoes ?? ScannedEditOptions.Default, ct),
                ct).ConfigureAwait(false);
        }
        finally
        {
            // O Edit nunca altera a entrada (devolve bitmaps novos): a cópia do
            // worker morre aqui — no sucesso, no cancelamento e na exceção.
            copia.Dispose();
        }

        try { antesAdocao?.Invoke(); }
        catch { resultado.Dispose(); throw; }
        lock (_gate)
        {
            if (_epoca != epocaDeOrigem || _disposta || ct.IsCancellationRequested)
            {
                resultado.Dispose();
                ct.ThrowIfCancellationRequested();
                RecusarSeDisposta();
                throw new InvalidOperationException(
                    "O estado da sessao mudou enquanto o preview era composto (aplicar/desfazer/novo preview). Recomponha a pre-visualizacao.");
            }

            AdotarCandidato(regiao, novoTexto, opcoes, resultado);
            return new ScannedEditPreview(
                resultado.PreviewBefore,
                resultado.PreviewAfter,
                resultado.PreviewComparison,
                resultado.Report);
        }
    }

    /// <summary>S20e: instala o resultado de um Edit como candidato corrente —
    /// o único ponto que muta o estado na adoção (ambos os caminhos seguram o gate da sessão).</summary>
    private void AdotarCandidato(
        ScannedEditRegion regiao,
        string novoTexto,
        ScannedEditOptions? opcoes,
        ScannedRegionEdit resultado)
    {
        _candidato = new ScannedEditDecision(regiao, novoTexto, opcoes ?? ScannedEditOptions.Default);
        _imagemCandidata = resultado.Image;
        _linhaCandidata = resultado.UpdatedText;
        _previewAntes = resultado.PreviewBefore;
        _previewDepois = resultado.PreviewAfter;
        _previewComparacao = resultado.PreviewComparison;
        _epoca++;
    }

    /// <summary>
    /// Promove a prévia corrente a decisão pendente: o bitmap aprovado vira o
    /// estado corrente e a linha do Edit entra com a decisão. Nada é re-executado
    /// — o que o usuário viu a 400% é o que fica pendente.
    /// </summary>
    /// <exception cref="InvalidOperationException">Sem prévia pendente.</exception>
    public void Aplicar()
    {
        lock (_gate)
        {

            RecusarSeDisposta();
            if (_candidato is null || _imagemCandidata is null || _linhaCandidata is null)
            {
                throw new InvalidOperationException(
                    "Nenhuma previa pendente: chame Prever antes de Aplicar.");
            }

            // Movimento de posse em três passos: (1) tira tudo do candidato para
            // variáveis locais (um novo Prever não derruba o que está sendo
            // promovido), (2) registra a decisão, (3) troca o estado — os bitmaps
            // antigos do corrente são descartados, os do candidato assumem.
            var escolha = _candidato;
            var imagem = _imagemCandidata;
            var linha = _linhaCandidata;
            var antes = _previewAntes;
            var depois = _previewDepois;
            var comparacao = _previewComparacao;

            _candidato = null;
            _imagemCandidata = null;
            _linhaCandidata = null;
            _previewAntes = null;
            _previewDepois = null;
            _previewComparacao = null;

            _decisoes.Add(new Decisao(escolha, linha));

            _bitmapCorrente.Dispose();
            _bitmapCorrente = imagem;
            // R1 da revisao da S20c: o par promovido e ESTADO corrente, e o Prever
            // seguinte o troca SEM passar pelo descarte do candidato (nulo apos o
            // Aplicar). Sobrescrever sem Dispose vazava os 3 previews de cada
            // decisao aplicada (armadilha 4) — o contrato do registro promete o
            // descarte no proximo Prever, e e exatamente o que este par faz.
            _previewAntes?.Dispose();
            _previewDepois?.Dispose();
            _previewComparacao?.Dispose();
            _previewAntes = antes;
            _previewDepois = depois;
            _previewComparacao = comparacao;
            _epoca++;
        }
    }

    /// <summary>
    /// Desfaz a última decisão e recompõe o estado a partir do original
    /// (determinístico: o mesmo Edit devolve o mesmo bitmap e a mesma linha).
    /// Falso quando não há o que desfazer.
    /// </summary>
    public bool Desfazer()
    {
        lock (_gate)
        {

            RecusarSeDisposta();
            if (_decisoes.Count == 0)
            {
                return false;
            }

            _decisoes.RemoveAt(_decisoes.Count - 1);
            RecomporEstado();
            _epoca++;
            return true;
        }
    }

    /// <summary>
    /// Recompõe o estado corrente do zero: original + decisões na ordem. Os
    /// previews do estado anterior são descartados no caminho — só o estado
    /// final sobrevive (armadilha 4). As linhas são regeneradas junto e
    /// substituem as guardadas: recompor que divergisse das linhas gravadas
    /// colocaria na camada um texto que não é o que a imagem mostra.
    /// </summary>
    private void RecomporEstado()
    {
        DescartarCandidato();

        _bitmapCorrente.Dispose();
        _previewAntes?.Dispose();
        _previewDepois?.Dispose();
        _previewComparacao?.Dispose();
        _previewAntes = null;
        _previewDepois = null;
        _previewComparacao = null;

        var atual = Copiar(_paginaOriginal);
        var reconstruidas = new List<Decisao>(_decisoes.Count);
        foreach (var decisao in _decisoes)
        {
            // Edit devolve bitmap NOVO (nunca altera a entrada): o anterior é
            // descartado assim que o próximo passo consome o novo.
            var escolha = decisao.Escolha;
            var resultado = ScannedRegionEditor.Edit(atual, CurrentRegion(escolha.Region, reconstruidas), escolha.NewText, escolha.Options);
            atual.Dispose();
            atual = resultado.Image;
            resultado.PreviewBefore.Dispose();
            resultado.PreviewAfter.Dispose();
            resultado.PreviewComparison.Dispose();
            reconstruidas.Add(new Decisao(escolha, resultado.UpdatedText));
        }

        _decisoes.Clear();
        _decisoes.AddRange(reconstruidas);
        _bitmapCorrente = atual;
    }

    /// <summary>Descarta a prévia pendente, se houver.</summary>
    private void DescartarCandidatoInterno()
    {
        _imagemCandidata?.Dispose();
        _previewAntes?.Dispose();
        _previewDepois?.Dispose();
        _previewComparacao?.Dispose();
        _imagemCandidata = null;
        _linhaCandidata = null;
        _previewAntes = null;
        _previewDepois = null;
        _previewComparacao = null;
        _candidato = null;
    }

    /// <summary>
    /// Monta o patch de gravação da página: <b>um</b> patch com a imagem final
    /// (o tip da cadeia) e a camada completa com todas as trocas — nunca um
    /// patch por região (armadilha 3: cada patch levaria um stream inteiro do
    /// scan, ~24 MB por região, e o gravador escreve um corpo por entrada sem
    /// dedupe). Nulo quando não há decisão — o save segue so-de-camada, como na
    /// S20b, byte a byte.
    /// </summary>
    /// <param name="allowShared">
    /// Confirmação para gravar com XObject compartilhado (armadilha 7): a tela
    /// pergunta quando <see cref="SharedReferenceCount"/> &gt; 1.
    /// </param>
    public ScannedEditPatch? MontarPatch(bool allowShared = false)
    {
        lock (_gate)
        {

            RecusarSeDisposta();
            if (_decisoes.Count == 0)
            {
                return null;
            }

            var imagem = _decisoes[0].Escolha.Region.Image;
            return ScannedEditWriter.BuildPagePatchTip(
                Ocr,
                imagem,
                _bitmapCorrente,
                [.. _decisoes.Select(d => d.LinhaNova)],
                PageWidthPt,
                PageHeightPt,
                updateLayer: true,
                SharedReferenceCount,
                allowShared);
        }
    }

    /// <summary>Uso após o Dispose é recusa GERENCIADA, nunca um access
    /// violation do Skia sobre bitmap disposto — medido: passar um SKBitmap
    /// disposto ao Edit derruba o host de teste (0xC0000005, a família do
    /// mutante B03 da S18).</summary>
    private void RecusarSeDisposta()
    {
        ObjectDisposedException.ThrowIf(_disposta, this);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {

            if (_disposta)
            {
                return;
            }

            _disposta = true;
            _epoca++;
            DescartarCandidato();
            _previewAntes?.Dispose();
            _previewDepois?.Dispose();
            _previewComparacao?.Dispose();
            _bitmapCorrente.Dispose();
            _paginaOriginal.Dispose();
        }
    }
}
