namespace PDFStudio.DocumentModel;

/// <summary>
/// Fatos de um bloco de texto que decidem se ele pode ser editado nativamente.
/// </summary>
/// <remarks>
/// Existe para separar <b>a regra</b> dos <b>fatos</b>: quem monta o input e o
/// analisador (que tem a fonte, o encoding e o modo de render), quem decide e o
/// <see cref="IEditCapabilityEvaluator"/>. Assim a S11 consulta exatamente a
/// mesma funcao que a S09 mostra na tela, em vez de reimplementar a regra e
/// divergir.
/// </remarks>
/// <param name="FontResolved">A fonte do operador foi resolvida em <c>/Resources</c>.</param>
/// <param name="IsType3">Fonte <c>Type3</c> (glifos por procedimento).</param>
/// <param name="IsCid">Fonte CID (<c>Type0</c>).</param>
/// <param name="HasToUnicode">A fonte declara <c>/ToUnicode</c>.</param>
/// <param name="HasLetters">O extrator associou letras a este operador.</param>
/// <param name="HasText">O texto decodificado nao esta vazio.</param>
/// <param name="HadUndecodableCharacters">Houve caracteres de controle no texto cru.</param>
/// <param name="RenderMode">Modo de renderizacao (<c>Tr</c>) do operador.</param>
/// <param name="FontResourceName">Nome do recurso (<c>F1</c>), sem a barra.</param>
/// <param name="BaseFont">Nome base da fonte, quando resolvida.</param>
/// <param name="Encoding">Encoding efetivo declarado.</param>
/// <param name="Location">Localizacao legivel do operador (stream e intervalo).</param>
/// <param name="PageIndex">Pagina do objeto, para o diagnostico.</param>
public readonly record struct EditCapabilityInput(
    bool FontResolved,
    bool IsType3,
    bool IsCid,
    bool HasToUnicode,
    bool HasLetters,
    bool HasText,
    bool HadUndecodableCharacters,
    int RenderMode,
    string FontResourceName,
    string? BaseFont,
    string Encoding,
    string Location,
    int PageIndex)
{
    public bool HasRecoveredText { get; init; }
}

/// <summary>
/// Resultado da avaliacao de editabilidade: o nivel previsto, a confianca, o
/// motivo legivel e o diagnostico a publicar.
/// </summary>
/// <param name="Capability">Nivel de edicao previsto.</param>
/// <param name="Confidence">Confianca de 0 a 1 (0 sempre acompanha <paramref name="ReasonCode"/>).</param>
/// <param name="ReasonCode">Codigo estavel do motivo (ex.: <c>fonte-type3</c>).</param>
/// <param name="Reason">Motivo em texto legivel, para o painel e o tooltip.</param>
/// <param name="Diagnostic">Diagnostico a publicar, ou <c>null</c> quando nao ha o que relatar.</param>
public sealed record EditCapabilityVerdict(
    EditCapability Capability,
    double Confidence,
    string? ReasonCode,
    string Reason,
    AnalysisDiagnostic? Diagnostic)
{
    /// <summary>
    /// Verdadeiro quando a edicao <b>nativa</b> nao vai funcionar e a UI precisa
    /// sinalizar o objeto (hachura cinza + motivo).
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 13 da S09.</b> O enum nao tem valor <c>NONE</c>: "nao
    /// editavel" e <see cref="EditCapability.Unknown"/> (nao deu para ler) ou
    /// <see cref="EditCapability.Vector"/> (nao ha texto, so desenho). Inventar um
    /// membro novo faria a S11 discordar da S09.
    /// </remarks>
    public bool IsNonEditable => Capability is EditCapability.Unknown or EditCapability.Vector;
}

/// <summary>
/// Regra unica de editabilidade de um bloco de texto.
/// </summary>
/// <remarks>
/// <b>Uma so, para S09 e S11.</b> Se o inspetor calcular por conta propria, ele
/// vai dizer "editavel" onde a S11 recusa, e o usuario perde a confianca na UI.
/// </remarks>
public interface IEditCapabilityEvaluator
{
    EditCapabilityVerdict Evaluate(EditCapabilityInput input);
}
