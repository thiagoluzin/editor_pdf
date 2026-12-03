using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// O estado editável de uma página escaneada: o par
/// (<see cref="OcrPage"/>, camada) que a revisão da S20b achou separado (R2),
/// o plano, a escala e as decisões pendentes (S20c).
/// </summary>
/// <param name="Ocr">Resultado do OCR da página.</param>
/// <param name="Plano">Plano da página (suporte e motivo).</param>
/// <param name="Camada">Camada pesquisável do OCR.</param>
/// <param name="PageWidthPt">Largura da página em pontos.</param>
/// <param name="PageHeightPt">Altura da página em pontos.</param>
/// <param name="SharedReferenceCount">Desenhos do XObject no documento.</param>
/// <param name="Decisoes">Edições confirmadas no painel, na ordem.</param>
/// <remarks>
/// <b>Nenhum bitmap mora aqui.</b> O estado inteiro é pequeno (linhas de OCR,
/// decisões) — o bitmap da página (~33 MB) só existe na sessão transitória
/// que o painel ou o save criam (armadilha 4, morta estruturalmente: não há
/// estado com bitmap para esquecer aberto).
/// </remarks>
public sealed record ScannedPageEditState(
    OcrPage Ocr,
    ScannedPagePlan Plano,
    SearchablePageText Camada,
    double PageWidthPt,
    double PageHeightPt,
    int SharedReferenceCount,
    IReadOnlyList<ScannedEditDecision> Decisoes)
{
    /// <summary>Fator do raster do OCR (pixels por ponto) — a escala em que a
    /// página tem de ser renderizada para a edição bater na grade.</summary>
    public double Escala => Ocr.BitmapWidth / PageWidthPt;
}

/// <summary>
/// O armazém unificado das páginas escaneadas editáveis (S20c, tarefa 1):
/// <b>a única fonte</b> que o Salvar consulta para camada OCR e patches de
/// imagem.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que o armazém é a fonte única do save.</b> A camada que o viewer
/// guarda desde a S20b continua existindo — é a MESMA instância
/// (<see cref="SearchablePageText"/>) registrada aqui, e serve para habilitar
/// o Salvar (<c>HasUnsavedEdits</c>). O que não existe é uma <i>segunda
/// montagem</i>: o patch so-de-camada e o patch de imagem+camada saem
/// exclusivamente daqui.
/// </para>
/// <para>
/// <b>Re-OCR substitui e descarta.</b> Reconhecer a página de novo registra um
/// estado novo e limpa as decisões dela: as decisões antigas referem-se ao
/// par anterior (o texto reconhecido pode ter mudado) e reaplicá-las sobre o
/// OCR novo seria editar por cima de uma verdade que não é mais a mesma.
/// </para>
/// <para>
/// <b>Chave é <see cref="OcrPage.PageIndex"/>.</b> Pendências de uma página
/// nunca vazam na outra (armadilha 6) — o dicionário é a chaveagem.
/// </para>
/// </remarks>
public sealed class ScannedEditStore
{
    private readonly Dictionary<int, ScannedPageEditState> _porPagina = [];

    /// <summary>Índices com estado registrado (páginas que rodaram OCR).</summary>
    public IEnumerable<int> Paginas => _porPagina.Keys;

    /// <summary>Verdadeiro quando alguma página tem decisões pendentes.</summary>
    public bool TemDecisoes => _porPagina.Values.Any(e => e.Decisoes.Count > 0);

    /// <summary>Páginas com decisões pendentes (é sobre elas que o save grava imagem).</summary>
    public IEnumerable<int> PaginasComDecisoes =>
        _porPagina.Where(kv => kv.Value.Decisoes.Count > 0).Select(kv => kv.Key);

    /// <summary>
    /// Registra (ou substitui) o estado editável de uma página. Decisões
    /// anteriores da página são descartadas — ver as remarks da classe.
    /// </summary>
    public void Registrar(
        OcrPage ocr,
        ScannedPagePlan plano,
        SearchablePageText camada,
        double pageWidthPt,
        double pageHeightPt,
        int sharedReferenceCount)
    {
        ArgumentNullException.ThrowIfNull(ocr);
        ArgumentNullException.ThrowIfNull(plano);
        ArgumentNullException.ThrowIfNull(camada);

        _porPagina[ocr.PageIndex] = new ScannedPageEditState(
            ocr, plano, camada, pageWidthPt, pageHeightPt, sharedReferenceCount, []);
    }

    /// <summary>O estado da página, ou <c>null</c> se ela nunca rodou OCR.</summary>
    public ScannedPageEditState? Estado(int pageIndex) =>
        _porPagina.TryGetValue(pageIndex, out var estado) ? estado : null;

    /// <summary>
    /// Acrescenta uma decisão à página. Recusa página sem OCR registrado.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A página não tem estado — um painel aberto sobre ela é o caso
    /// "ainda não sei" da spec (armadilha 9), não um dicionário para criar.
    /// </exception>
    public void AdicionarDecisao(int pageIndex, ScannedEditDecision decisao)
    {
        ArgumentNullException.ThrowIfNull(decisao);
        var estado = Estado(pageIndex)
            ?? throw new InvalidOperationException(
                $"A pagina {pageIndex} nao tem OCR registrado; nao ha onde acrescentar a decisao.");
        _porPagina[pageIndex] = estado with { Decisoes = [.. estado.Decisoes, decisao] };
    }

    /// <summary>
    /// Desfaz a última decisão da página. Falso quando não há o que desfazer.
    /// </summary>
    public bool RemoverUltimaDecisao(int pageIndex)
    {
        var estado = Estado(pageIndex);
        if (estado is null || estado.Decisoes.Count == 0)
        {
            return false;
        }

        _porPagina[pageIndex] = estado with
        {
            Decisoes = estado.Decisoes.Take(estado.Decisoes.Count - 1).ToArray(),
        };
        return true;
    }

    /// <summary>
    /// As camadas de TODAS as páginas registradas — o insumo do save
    /// so-de-camada da S20b, agora vindo do dono único.
    /// </summary>
    public IReadOnlyList<SearchablePageText> Camadas() =>
        [.. _porPagina.Values.Select(e => e.Camada)];

    /// <summary>
    /// Monta os patches de gravação (um por página com decisões): recria uma
    /// <see cref="ScannedEditSession"/> transitória por página — renderiza na
    /// escala do armazém, reaplica as decisões (uma execução do
    /// <see cref="ScannedRegionEditor.Edit"/> por decisão) e monta o patch pelo
    /// tip da cadeia. Nenhuma sessão sobrevive ao retorno (armadilha 4).
    /// </summary>
    /// <param name="renderPage">
    /// <c>(pageIndex, escala) → bitmap</c> — o mesmo delegado do OCR (em
    /// produção, o render do documento aberto). A sessão assuma a posse do
    /// bitmap devolvido.
    /// </param>
    /// <param name="allowShared">Confirmação para XObject compartilhado (armadilha 7).</param>
    public IReadOnlyList<ScannedEditPatch> MontarPatches(
        Func<int, double, SKBitmap> renderPage,
        bool allowShared = false)
    {
        ArgumentNullException.ThrowIfNull(renderPage);

        var patches = new List<ScannedEditPatch>();
        foreach (var (pageIndex, estado) in _porPagina)
        {
            if (estado.Decisoes.Count == 0)
            {
                continue;
            }

            using var sessao = new ScannedEditSession(
                estado.Ocr,
                estado.Camada,
                estado.Plano,
                renderPage(pageIndex, estado.Escala),
                estado.PageWidthPt,
                estado.PageHeightPt,
                estado.SharedReferenceCount);

            foreach (var decisao in estado.Decisoes)
            {
                // Prever executa o Edit e Aplicar promove SEM re-executar —
                // uma execução por decisão, e o patch sai do bitmap aprovado.
                sessao.Prever(decisao.Region, decisao.NewText, decisao.Options);
                sessao.Aplicar();
            }

            patches.Add(sessao.MontarPatch(allowShared)! with { DisplayToPage = estado.Camada.DisplayToPage });
        }

        return patches;
    }

    /// <summary>Descarta tudo (documento fechado/reaberto — salvar cristaliza).</summary>
    public void LimparTudo() => _porPagina.Clear();

    public IReadOnlyList<ScannedPageEditState> Snapshot() => [.. _porPagina.Values];

    public void Restore(IReadOnlyList<ScannedPageEditState> states)
    {
        _porPagina.Clear();
        foreach (var state in states) _porPagina.Add(state.Ocr.PageIndex, state);
    }

    /// <summary>Descarta o estado de uma página (o re-OCR substitui pelo
    /// Registrar; este método existe para os ganchos de invalidação).</summary>
    public void Remover(int pageIndex) => _porPagina.Remove(pageIndex);
}
