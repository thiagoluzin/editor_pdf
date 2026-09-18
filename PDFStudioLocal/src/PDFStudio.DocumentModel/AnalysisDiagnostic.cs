namespace PDFStudio.DocumentModel;

/// <summary>Gravidade de um diagnostico de analise.</summary>
public enum DiagnosticSeverity
{
    /// <summary>Informacao util (ex.: objeto marcado como nao editavel).</summary>
    Info = 0,

    /// <summary>Algo inesperado que foi isolado e nao impediu a analise.</summary>
    Warning = 1,

    /// <summary>A pagina/documento nao pode ser analisado por completo.</summary>
    Error = 2,
}

/// <summary>
/// Diagnostico produzido durante a analise.
/// </summary>
/// <remarks>
/// Existe porque a regra da S07 e "nunca lancar excecao por causa de um objeto
/// estranho: isolar, logar, marcar <c>Confidence = 0</c> e continuar". O log do
/// Serilog vai para arquivo (o usuario nao le), entao o mesmo evento precisa
/// viajar no modelo para chegar ao inspetor da S09.
/// <see cref="Code"/> e um codigo estavel (para teste), <see cref="Message"/> e
/// o texto legivel.
/// </remarks>
/// <param name="Severity">Gravidade.</param>
/// <param name="Code">Codigo estavel, em minusculas com hifens.</param>
/// <param name="Message">Descricao legivel, em pt-BR.</param>
/// <param name="PageIndex">Pagina envolvida, quando aplicavel.</param>
/// <param name="Context">Detalhe tecnico (nome do recurso, offset, mensagem da excecao).</param>
public sealed record AnalysisDiagnostic(
    DiagnosticSeverity Severity,
    string Code,
    string Message,
    int? PageIndex = null,
    string? Context = null)
{
    public override string ToString() =>
        $"[{Severity}] {Code}{(PageIndex is null ? string.Empty : $" p{PageIndex}")}: {Message}" +
        (Context is null ? string.Empty : $" ({Context})");
}

/// <summary>Codigos de diagnostico usados pela analise (contrato estavel para testes).</summary>
public static class AnalysisCodes
{
    /// <summary>O PDF esta criptografado e nao foi possivel abrir sem senha.</summary>
    public const string EncryptedDocument = "documento-criptografado";

    /// <summary>Falha ao abrir o documento (arquivo ausente, danificado, ...).</summary>
    public const string DocumentOpenFailed = "falha-abrir-documento";

    /// <summary>Um objeto/pagina falhou e foi isolado.</summary>
    public const string ObjectFailed = "objeto-isolado";

    /// <summary>Content stream ilegivel (filtro nao suportado, stream truncado).</summary>
    public const string StreamNotDecodable = "stream-nao-decodificavel";

    /// <summary>Fonte <c>Type3</c>: glifos por procedimento, sem texto editavel.</summary>
    public const string Type3Font = "fonte-type3";

    /// <summary>Fonte CID (<c>Type0</c>) sem <c>/ToUnicode</c>: bytes nao decodificaveis.</summary>
    public const string CidWithoutToUnicode = "cid-sem-tounicode";

    /// <summary>Bytes de texto nao decodificaveis (caracteres de controle).</summary>
    public const string UndecodableText = "texto-nao-decodificavel";

    /// <summary>Operador de texto sem texto (so espacamento, por exemplo).</summary>
    public const string EmptyText = "texto-vazio";

    /// <summary>O recurso de fonte citado pelo operador nao existe em <c>/Resources</c>.</summary>
    public const string FontNotResolved = "fonte-nao-resolvida";

    /// <summary>Operador de texto sem letras correspondentes no extrator.</summary>
    public const string TextWithoutLetters = "texto-sem-letras";

    /// <summary>Estado de texto e letras divergem (ordem de processamento quebrada).</summary>
    public const string TextStateMismatch = "estado-texto-divergente";

    /// <summary>Texto invisivel (<c>Tr 3</c>/<c>Tr 7</c>).</summary>
    public const string InvisibleText = "texto-invisivel";

    /// <summary>Recursao em Form XObject interrompida (ciclo ou profundidade).</summary>
    public const string FormRecursionStopped = "recursao-xobject-interrompida";

    /// <summary>
    /// A cor de preenchimento nao pode ser expressa em RGB: o PdfPig devolveu um
    /// <c>PatternColor</c> (<c>/Pattern</c> + <c>scn</c>), cujo
    /// <c>ToRGBValues()</c> <b>lanca excecao</b>.
    /// </summary>
    /// <remarks>
    /// Armadilha nº 10 da S09. O overlay e o painel mostram o operador original
    /// e marcam "cor nao resolvida" em vez de inventar um RGB.
    /// </remarks>
    public const string UnresolvedColor = "cor-nao-resolvida";
}
