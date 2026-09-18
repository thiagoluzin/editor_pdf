namespace PDFStudio.DocumentModel;

/// <summary>
/// Estado de embutimento do arquivo de fonte, do ponto de vista de quem precisa
/// decidir se a edicao nativa vai funcionar.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 11 da S09:</b> "fonte embutida" <b>nao</b> e um booleano. O
/// inspetor precisa distinguir quatro situacoes normais — mais uma em que a
/// pergunta nao se aplica — porque cada uma explica um comportamento diferente
/// na hora de reescrever texto:
/// </para>
/// <list type="bullet">
/// <item><see cref="Embedded"/> — o arquivo da fonte inteira esta no PDF. Editar
/// e reescrever o operador usa a mesma fonte, sem depender da maquina.</item>
/// <item><see cref="EmbeddedSubset"/> — so os glifos usados estao no PDF
/// (<c>ABCDEE+ArialMT</c>). Editar trocando caracteres pode cair em glifo
/// <b>ausente</b> do subset: o texto novo sai com "notdef" mesmo a fonte estando
/// "embutida".</item>
/// <item><see cref="Missing"/> — o PDF <b>diz</b> que existe um
/// <c>/FontDescriptor</c> mas nao ha <c>/FontFile*</c>, e a fonte tambem nao e
/// uma das Standard 14. E um PDF gerado errado: o resultado depende da fonte que
/// o leitor tiver instalada.</item>
/// <item><see cref="Standard14"/> — Helvetica/Times/Courier/Symbol/ZapfDingbats
/// sem arquivo. <b>Nao</b> e defeito: a spec obriga o leitor a conhecer as
/// metricas. Por isso nao pode ser confundido com <see cref="Missing"/>.</item>
/// <item><see cref="NotApplicable"/> — <c>Type3</c>: os glifos sao procedimentos
/// de desenho dentro do proprio PDF, nao existe arquivo de fonte para embutir.</item>
/// </list>
/// </remarks>
public enum FontEmbeddingState
{
    /// <summary>Nao foi possivel decidir (dicionario de fonte ausente ou ilegivel).</summary>
    Unknown = 0,

    /// <summary>Arquivo da fonte inteira presente no PDF.</summary>
    Embedded,

    /// <summary>Arquivo presente, mas so com os glifos usados (prefixo de subset).</summary>
    EmbeddedSubset,

    /// <summary>Sem arquivo de fonte e sem ser Standard 14: referenciada mas ausente.</summary>
    Missing,

    /// <summary>Uma das 14 fontes padrao, sem arquivo — o caso normal.</summary>
    Standard14,

    /// <summary><c>Type3</c>: os glifos sao desenho, nao ha arquivo de fonte.</summary>
    NotApplicable,
}

/// <summary>
/// Texto legivel de <see cref="FontEmbeddingState"/>, para o inspetor (S09).
/// </summary>
/// <remarks>
/// Fica aqui, e nao na UI, pelo mesmo motivo de
/// <c>NativeEditCapabilityEvaluator.DescribeCapability</c>: e a <b>mesma</b>
/// frase que o painel mostra e que o teste verifica, e o projeto de teste de
/// unidade nao referencia WPF. Texto de apresentacao duplicado no XAML sairia do
/// ar em silencio quando a regra mudasse.
/// </remarks>
public static class FontEmbeddingStateText
{
    public static string Describe(FontEmbeddingState state) => state switch
    {
        FontEmbeddingState.Embedded => "Embutida",
        FontEmbeddingState.EmbeddedSubset => "Embutida (subset)",
        FontEmbeddingState.Missing => "Ausente (referenciada, sem /FontFile)",
        FontEmbeddingState.Standard14 => "Standard 14 (nao embutida)",
        FontEmbeddingState.NotApplicable => "Nao se aplica (Type3)",
        _ => "Desconhecido",
    };
}
