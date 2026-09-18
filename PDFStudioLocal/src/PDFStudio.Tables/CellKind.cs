namespace PDFStudio.Tables;

/// <summary>Tipo inferido de uma celula para a planilha de saida.</summary>
public enum CellKind
{
    /// <summary>Texto puro — vai como string, nunca como numero.</summary>
    Text,

    /// <summary>Numero (inteiro ou decimal), respeitando pt-BR (<c>1.250,00</c> = 1250,00).</summary>
    Number,

    /// <summary>Valor monetario (prefixo <c>R$</c>), gravado como numero com formato de moeda.</summary>
    Currency,

    /// <summary>Percentual (sufixo <c>%</c>), gravado como fracao (<c>45%</c> = 0,45) com formato de percentual.</summary>
    Percentage,

    /// <summary>Data no formato pt-BR (<c>dd/MM/yyyy</c>), gravada como data serial do Excel.</summary>
    Date,
}
