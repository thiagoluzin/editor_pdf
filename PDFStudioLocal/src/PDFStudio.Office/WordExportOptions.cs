using PDFStudio.Layout;

namespace PDFStudio.Office;

/// <summary>Opcoes da escrita do DOCX.</summary>
public sealed record WordExportOptions
{
    /// <summary>Modo de exportacao.</summary>
    public ExportMode Mode { get; init; } = ExportMode.Editable;

    /// <summary>Titulo do documento gravado nas propriedades do DOCX.</summary>
    public string? Title { get; init; }

    /// <summary>
    /// Grava o relatorio de confianca ao lado do DOCX
    /// (<c>nome.docx.relatorio.txt</c>).
    /// </summary>
    /// <remarks>
    /// Ligado por padrao: o DoD pede o relatorio ao final, e um relatorio que so
    /// existe na memoria some quando a janela fecha. O arquivo fica <b>ao lado</b>
    /// do DOCX, com nome derivado, para nao colidir com nada.
    /// </remarks>
    public bool WriteReport { get; init; } = true;

    /// <summary>Opcoes padrao.</summary>
    public static WordExportOptions Default { get; } = new();
}

/// <summary>Resultado da exportacao.</summary>
/// <param name="OutputPath">Caminho do DOCX gravado.</param>
/// <param name="ReportPath">Caminho do relatorio, quando gravado.</param>
/// <param name="Report">Relatorio de confianca, ja com o que so o exportador sabe.</param>
public sealed record WordExportResult(string OutputPath, string? ReportPath, LayoutReport Report);
