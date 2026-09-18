using System.Globalization;

namespace PDFStudio.Tables;

/// <summary>Opcoes da transformacao de <see cref="PDFStudio.Layout.LayoutTable"/> em planilha.</summary>
public sealed record TableConvertOptions
{
    /// <summary>Cultura para inferir numeros/datas. Padrao: pt-BR.</summary>
    public CultureInfo? Culture { get; init; }

    /// <summary>Detectar a primeira linha como cabecalho. Padrao: true.</summary>
    public bool DetectHeader { get; init; } = true;

    /// <summary>Detectar mesclagens verticais (celulas vazias sob uma preenchida). Padrao: true.</summary>
    public bool DetectMerges { get; init; } = true;

    /// <summary>Opcoes padrao.</summary>
    public static TableConvertOptions Default { get; } = new();
}
