using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Uma linha do painel de diagnostico (F8): pagina, classe, confianca e motivo.
/// </summary>
public sealed class PageDiagnosticRow : ObservableObject
{
    private bool _isCurrent;

    public PageDiagnosticRow(PageClassification classification)
    {
        ArgumentNullException.ThrowIfNull(classification);

        PageNumber = classification.PageIndex + 1;
        KindLabel = classification.Kind.ToString().ToUpperInvariant();
        // Porcentagens formatadas sem cultura de proposito. A cultura invariante do
        // .NET escreve "92 %" (espaco antes do sinal), o que ficava estranho ao lado
        // do zoom da barra de status ("107%") e do texto do DoD ("confiança 91%").
        // Medido com probe de cultura: invariant -> "92 %", pt-BR -> "92%".
        ConfidenceLabel = $"{classification.Confidence * 100:0}%";
        Reason = classification.Reason;
        RequiresOcr = classification.RequiresOcr;
        HasOcrLayer = classification.HasOcrLayer;
        Detail =
            $"{classification.TextBlockCount} texto(s) visível(is) · " +
            $"{classification.InvisibleTextBlockCount} invisível(is) · " +
            $"{classification.ImageCount} imagem(ns) · {classification.VectorCount} path(s) · " +
            $"cobertura de imagem {classification.ImageCoverageRatio * 100:0.#}%";
    }

    /// <summary>Numero da pagina, base 1 (o que o usuario ve).</summary>
    public int PageNumber { get; }

    /// <summary>Classe em maiusculas — o mesmo vocabulario do plano.</summary>
    public string KindLabel { get; }

    /// <summary>Confianca medida, em porcentagem.</summary>
    public string ConfidenceLabel { get; }

    /// <summary>Motivo legivel, vindo do classificador.</summary>
    public string Reason { get; }

    /// <summary>Linha de medidas, para o inspetor.</summary>
    public string Detail { get; }

    public bool RequiresOcr { get; }

    public bool HasOcrLayer { get; }

    /// <summary>Destaque da pagina que esta na tela.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set => SetProperty(ref _isCurrent, value);
    }

    public override string ToString() => $"p{PageNumber} {KindLabel} — {Reason}";
}

/// <summary>
/// Painel de diagnostico por pagina (atalho F8).
/// </summary>
/// <remarks>
/// O DoD da S08 pede o diagnostico <b>visivel na UI sem abrir janela extra</b> —
/// por isso e um painel da propria janela, e nao um dialogo.
/// </remarks>
public sealed class PageDiagnosticsViewModel : ObservableObject
{
    private int _currentPageIndex = -1;
    private string _summary = "Nenhum documento aberto";

    public ObservableCollection<PageDiagnosticRow> Rows { get; } = [];

    /// <summary>Resumo de uma linha, para o cabecalho do painel.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Pagina atual (base zero), destacada na lista.</summary>
    public int CurrentPageIndex
    {
        get => _currentPageIndex;
        set
        {
            if (SetProperty(ref _currentPageIndex, value))
            {
                foreach (var row in Rows)
                {
                    row.IsCurrent = row.PageNumber == value + 1;
                }
            }
        }
    }

    /// <summary>Preenche o painel com a classificacao do documento aberto.</summary>
    public void Load(IReadOnlyList<PageClassification> classifications)
    {
        ArgumentNullException.ThrowIfNull(classifications);

        Rows.Clear();
        foreach (var classification in classifications)
        {
            Rows.Add(new PageDiagnosticRow(classification));
        }

        if (classifications.Count == 0)
        {
            Summary = "Nenhuma página classificada";
            return;
        }

        var ocr = classifications.Count(c => c.RequiresOcr);
        var unknown = classifications.Count(c => c.Kind == PageKind.Unknown);

        var summary = $"{classifications.Count} página(s)";

        summary += ocr == 0
            ? " · nenhuma precisa de OCR"
            : $" · {ocr} precisa(m) de OCR";

        if (unknown > 0)
        {
            summary += $" · {unknown} sem classificação";
        }

        Summary = summary;
        CurrentPageIndex = _currentPageIndex;
    }

    /// <summary>Limpa o painel (documento fechado).</summary>
    public void Clear()
    {
        Rows.Clear();
        Summary = "Nenhum documento aberto";
        _currentPageIndex = -1;
    }
}
